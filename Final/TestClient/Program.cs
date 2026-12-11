using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using BattleArenaServer;
using Newtonsoft.Json;

namespace TestClient
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  할리갈리 콘솔 클라이언트
    ///
    ///  받기  ReceiveLoopAsync 가 비동기로 따로 돕니다
    ///  입력  Main 이 키를 읽어서 서버로 보냅니다
    ///
    ///  화면  로그인 ⇄ 로비(방 목록) ⇄ 대기실 ⇄ 게임
    ///        어느 화면인지는 서버가 보낸 패킷으로 정해집니다.
    ///          LOGOUT_RESULT  로그인
    ///          ROOM_LIST      로비
    ///          ROOM_STATE     Started 가 false 면 대기실, true 면 게임
    ///        조작 키와 안내줄도 화면마다 다릅니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class Program
    {
        private const string SERVER_IP = "127.0.0.1";
        private const int    TCP_PORT  = 7777;
        private const int    MAX_LOG   = 8;

        private enum Screen { Login, Lobby, Room, Game }

        // 받는 쪽과 입력 쪽이 동시에 화면을 씁니다.
        // 출력 · 색 바꾸기와 아래 화면 상태는 전부 이 잠금 안에서만 다룹니다.
        private static readonly object _consoleLock = new object();

        private static Screen          _screen = Screen.Login;
        private static int             _myId;
        private static List<RoomInfo>  _rooms = new List<RoomInfo>();
        private static int             _selectedRoomId;
        private static RoomStatePacket _room = new RoomStatePacket();
        private static CardCountsPacket _cards = new CardCountsPacket();                    // 남은 카드 수 · 차례
        private static readonly Dictionary<int, CardOpenPacket> _opened = new();            // 사람마다 맨 위에 공개된 카드
        private static readonly Queue<(string text, ConsoleColor color)> _log = new();

        // ── 게임 화면 배치 (칸 단위) — 위쪽은 안내와 서버 문장, BOARD_Y 부터는 카드만 ──
        private const int MIN_W   = 80;
        private const int MIN_H   = 30;
        private const int LOG_Y   = 9;
        private const int LOG_ROWS = 3;
        private const int BOARD_Y = 13;
        private const int CARD_W  = 17;
        private const int CARD_H  = 7;

        /// <summary>카드 자리 — Dx 는 화면 가운데에서 떨어진 칸, Arrow 는 가운데에서 이 자리를 가리키는 화살표 (한 줄씩)</summary>
        private record Seat(int Dx, int Y, params string[] Arrow);
        private static readonly Seat BOTTOM = new(  0, BOARD_Y + 10, "┃", "▼");
        private static readonly Seat LEFT   = new(-30, BOARD_Y + 5,  "◀━━━━");
        private static readonly Seat TOP    = new(  0, BOARD_Y,      "▲", "┃");
        private static readonly Seat RIGHT  = new( 30, BOARD_Y + 5,  "━━━━▶");

        // 나(아래)부터 차례 순서대로 앉히는 자리. 아래 → 왼쪽 → 위 → 오른쪽이라 차례가 늘 시계방향으로 돕니다
        private static readonly Dictionary<int, Seat[]> SEATS = new()
        {
            [2] = new[] { BOTTOM, TOP },
            [3] = new[] { BOTTOM, LEFT, RIGHT },
            [4] = new[] { BOTTOM, LEFT, TOP, RIGHT },
        };

        // 트럼프 카드처럼 개수마다 정해진 자리 (가로 0~2, 세로 0~2)
        private static readonly (int col, int row)[][] PIPS =
        {
            new (int, int)[] { },
            new[] { (1, 1) },
            new[] { (1, 0), (1, 2) },
            new[] { (1, 0), (1, 1), (1, 2) },
            new[] { (0, 0), (2, 0), (0, 2), (2, 2) },
            new[] { (0, 0), (2, 0), (1, 1), (0, 2), (2, 2) },
        };

        private static int _width, _height;      // 마지막으로 그렸을 때의 창 크기

        private static Socket _tcp = null!;
        private static volatile bool _connected;

        /// <summary>로그인 결과를 기다리는 자리 (연결이 끊기면 null 이 들어옵니다)</summary>
        private static volatile TaskCompletionSource<LoginResultPacket?> _loginResult = new();

        public static async Task Main()
        {
            Console.OutputEncoding = Encoding.UTF8;      // 한글 · ● ■ ▲ ★ 이 깨지지 않게
            Console.Title = "할리갈리";

            _tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await _tcp.ConnectAsync(IPAddress.Parse(SERVER_IP), TCP_PORT);
                _connected = true;
                _ = ReceiveLoopAsync();

                while (await LoginAsync() && await KeyLoopAsync()) { }      // 로그아웃하면 다시 로그인으로
                Console.CursorVisible = true;
                if (_connected) { _tcp.Close(); return; }      // Q 로 종료
            }
            catch (SocketException ex)
            {
                Print($"서버에 접속하지 못했습니다 : {ex.Message}", ConsoleColor.Red);
            }

            _tcp.Close();
            Print("아무 키나 누르면 창을 닫습니다.");
            Console.ReadKey(intercept: true);
        }

        /// <summary>성공할 때까지 아이디를 다시 묻습니다. 연결이 끊기면 false</summary>
        private static async Task<bool> LoginAsync()
        {
            Console.CursorVisible = true;
            Print("═══════════ 할리갈리 로그인 ═══════════", ConsoleColor.Cyan);

            while (_connected)
            {
                Print("");
                Print("아이디를 입력하세요 :");
                string nick = Console.ReadLine() ?? "";

                _loginResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await SendAsync(new LoginPacket { Nickname = nick });
                if (!_connected) return false;

                LoginResultPacket? result = await _loginResult.Task;
                if (result == null) return false;
                if (result.Success) return true;

                Print($"로그인 실패 : {result.Message}", ConsoleColor.Red);
            }
            return false;
        }

        // ═══════════════════════════════════════
        // 키 입력 (메인)
        // ═══════════════════════════════════════
        /// <summary>로그아웃하면 true, 종료(Q)하거나 연결이 끊기면 false</summary>
        private static async Task<bool> KeyLoopAsync()
        {
            while (_connected)
            {
                lock (_consoleLock) { if (_screen == Screen.Login) return true; }

                // ReadKey 로 막아두면 연결이 끊겨도 키를 누를 때까지 모릅니다
                if (!Console.KeyAvailable)
                {
                    if (Console.WindowWidth != _width || Console.WindowHeight != _height) Render();      // 창 크기가 바뀜
                    await Task.Delay(20);
                    continue;
                }

                // KeyChar 가 아니라 Key 로 봐야 한글 입력 상태에서도 R · Z 가 먹습니다
                ConsoleKey key = Console.ReadKey(intercept: true).Key;
                Screen screen;
                int    roomId;
                lock (_consoleLock) { screen = _screen; roomId = _selectedRoomId; }

                // 게임 중에는 실수로 나가지 않게 Q 도 막습니다 (한 명만 나가도 모두의 게임이 끝납니다)
                if (key == ConsoleKey.Q && screen != Screen.Game) return false;

                if (screen == Screen.Lobby)
                {
                    switch (key)
                    {
                        case ConsoleKey.L:         await SendAsync(new LogoutPacket()); break;
                        case ConsoleKey.C:         await SendAsync(new RoomCreatePacket()); break;
                        case ConsoleKey.UpArrow:   MoveSelection(-1); break;
                        case ConsoleKey.DownArrow: MoveSelection(+1); break;
                        case ConsoleKey.Enter:
                            if (roomId != 0) await SendAsync(new RoomJoinPacket { RoomId = roomId });
                            break;
                    }
                }
                else if (screen == Screen.Room)
                {
                    switch (key)
                    {
                        case ConsoleKey.R: await SendAsync(new ReadyPacket());     break;
                        case ConsoleKey.Z: await SendAsync(new RoomLeavePacket()); break;
                    }
                }
                else if (screen == Screen.Game)
                {
                    switch (key)
                    {
                        case ConsoleKey.Spacebar: await SendAsync(new FlipPacket()); break;      // 내 차례인지는 서버가 봅니다
                        case ConsoleKey.Enter:    await SendAsync(new BellPacket()); break;      // 정답인지도 서버가 봅니다
                    }
                }
            }
            return false;
        }

        private static void MoveSelection(int step)
        {
            lock (_consoleLock)
            {
                if (_rooms.Count == 0) return;
                int i = _rooms.FindIndex(r => r.RoomId == _selectedRoomId) + step;
                _selectedRoomId = _rooms[Math.Clamp(i, 0, _rooms.Count - 1)].RoomId;
                Render();
            }
        }

        private static async Task SendAsync(object packet)
        {
            try { await PacketHelper.SendAsync(_tcp, packet); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { _connected = false; }
        }

        // ═══════════════════════════════════════
        // 받기 (따로 도는 비동기 루프)
        // ═══════════════════════════════════════
        private static async Task ReceiveLoopAsync()
        {
            try
            {
                while (true)
                {
                    string? json = await PacketHelper.ReceiveAsync(_tcp);
                    if (json == null) break;
                    HandlePacket(json);
                }
                Print("서버와 연결이 끊겼습니다.", ConsoleColor.Red);
            }
            catch (ObjectDisposedException) { }                                     // Q 로 종료
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted) { }
            catch (Exception ex)
            {
                Print($"서버와 연결이 끊겼습니다 : {ex.Message}", ConsoleColor.Red);
            }
            _connected = false;
            _loginResult.TrySetResult(null);
        }

        private static void HandlePacket(string json)
        {
            dynamic? packet = JsonConvert.DeserializeObject(json);
            if (packet == null) return;

            switch ((int)packet.Type)
            {
                case PacketType.LOGIN_RESULT:
                    var login = JsonConvert.DeserializeObject<LoginResultPacket>(json)!;
                    if (login.Success)
                    {
                        lock (_consoleLock)
                        {
                            _myId  = login.PlayerId;
                            _rooms = new List<RoomInfo>();
                            ShowScreen(Screen.Lobby);
                        }
                        AddLog(login.Message, ConsoleColor.Green);
                    }
                    _loginResult.TrySetResult(login);
                    break;

                case PacketType.LOGOUT_RESULT:
                    lock (_consoleLock)
                    {
                        _log.Clear();
                        Console.Clear();
                        _screen = Screen.Login;      // KeyLoopAsync 가 보고 로그인으로 돌아갑니다
                    }
                    break;

                case PacketType.ROOM_LIST:
                    var list = JsonConvert.DeserializeObject<RoomListPacket>(json)!;
                    lock (_consoleLock)
                    {
                        _rooms = list.Rooms;
                        // 고르던 방이 없어졌으면 맨 위 방으로
                        if (!_rooms.Exists(r => r.RoomId == _selectedRoomId))
                            _selectedRoomId = _rooms.Count > 0 ? _rooms[0].RoomId : 0;
                        ShowScreen(Screen.Lobby);
                    }
                    break;

                case PacketType.ROOM_STATE:
                    var state = JsonConvert.DeserializeObject<RoomStatePacket>(json)!;
                    lock (_consoleLock)
                    {
                        if (state.Started && !_room.Started)      // 새 판 — 지난 판의 카드는 남기지 않습니다
                        {
                            _cards = new CardCountsPacket();
                            _opened.Clear();
                        }
                        _room = state;      // 게임 중에도 옵니다 (판 저장이 끝나 우승 횟수가 바뀌었을 때)
                        ShowScreen(state.Started ? Screen.Game : Screen.Room);
                    }
                    break;

                case PacketType.CARD_OPEN:
                    var open = JsonConvert.DeserializeObject<CardOpenPacket>(json)!;
                    lock (_consoleLock) { _opened[open.PlayerId] = open; }      // 바로 뒤에 오는 CARD_COUNTS 가 그립니다
                    break;

                case PacketType.BELL_RESULT:
                    var bell = JsonConvert.DeserializeObject<BellResultPacket>(json)!;
                    lock (_consoleLock)
                    {
                        if (bell.Success) _opened.Clear();
                        AddLog(bell.Success ? $"[벨] {bell.Nickname}님 정답! 공개된 카드 {bell.CardChange}장을 가져갔습니다."
                                            : $"[벨] {bell.Nickname}님 오답! 다른 사람에게 카드 {-bell.CardChange}장을 나눠 줬습니다.",
                               bell.Success ? ConsoleColor.Green : ConsoleColor.Red);
                    }
                    break;

                case PacketType.CARD_COUNTS:
                    var cards = JsonConvert.DeserializeObject<CardCountsPacket>(json)!;
                    lock (_consoleLock)
                    {
                        _cards = cards;
                        Render();
                    }
                    break;

                case PacketType.GAME_RESULT:
                    var result = JsonConvert.DeserializeObject<GameResultPacket>(json)!;
                    lock (_consoleLock)
                    {
                        // 카드가 0장인 사람은 늘 한 명이고, 그래서 늘 꼴찌입니다
                        AddLog($"[결과] {result.Players[^1].Nickname}님의 카드가 0장이 되어 게임이 끝났습니다!", ConsoleColor.Yellow);
                        foreach (PlayerResult r in result.Players)
                        {
                            bool tie = result.Players.Count(x => x.Rank == r.Rank) > 1;
                            AddLog($"[결과] {(tie ? "공동 " : "")}{r.Rank}등  {r.Nickname}{(r.PlayerId == _myId ? " (나)" : "")}  {r.Count}장",
                                   r.Rank == 1 ? ConsoleColor.Green : ConsoleColor.Gray);
                        }
                    }
                    break;

                case PacketType.SYSTEM_MESSAGE:
                    var system = JsonConvert.DeserializeObject<SystemMessagePacket>(json)!;
                    AddLog($"[시스템] {system.Text}", ConsoleColor.Yellow);
                    break;
            }
        }

        // ═══════════════════════════════════════
        // 화면 — 상태가 바뀔 때마다 통째로 다시 그립니다
        // ═══════════════════════════════════════
        private static void ShowScreen(Screen screen)
        {
            if (_screen != screen) _log.Clear();      // 지난 화면의 메시지는 남기지 않습니다
            _screen = screen;
            Render();
        }

        private static void AddLog(string text, ConsoleColor color)
        {
            lock (_consoleLock)
            {
                _log.Enqueue((text, color));
                if (_log.Count > MAX_LOG) _log.Dequeue();
                Render();
            }
        }

        private static void Render()
        {
            lock (_consoleLock)
            {
                if (_screen == Screen.Login) return;

                _width  = Console.WindowWidth;
                _height = Console.WindowHeight;
                Console.CursorVisible = false;
                Console.Clear();
                if (_screen == Screen.Game) { RenderGame(); return; }      // 서버 문장까지 직접 배치합니다

                if (_screen == Screen.Lobby) RenderLobby();
                else                         RenderRoom();

                Print("────────────────────────────────", ConsoleColor.DarkGray);
                foreach (var (text, color) in _log) Print(text, color);
            }
        }

        private static void RenderLobby()
        {
            Print("═══════════ 할리갈리 로비 ═══════════", ConsoleColor.Cyan);
            PrintKeys("로비 조작", "↑↓ 방 선택 · Enter 들어가기 · C 방 만들기 · L 로그아웃 · Q 종료");

            if (_rooms.Count == 0) Print("  열린 방이 없습니다. C 를 눌러 방을 만드세요.", ConsoleColor.DarkGray);
            foreach (RoomInfo r in _rooms)
            {
                bool selected = r.RoomId == _selectedRoomId;
                Print($"{(selected ? " >" : "  ")} {r.RoomId}번 방  {r.PlayerCount}/{r.MaxPlayers}명  " +
                      $"{(r.Started ? "게임 중" : "대기 중")}  방장 {r.HostNickname}",
                      selected ? ConsoleColor.White : ConsoleColor.Gray);
            }
        }

        private static void RenderRoom()
        {
            RoomPlayer? me = _room.Players.Find(p => p.PlayerId == _myId);
            string readyKey = me?.IsHost == true ? "게임 시작" : me?.IsReady == true ? "준비 취소" : "준비";

            Print($"═══════════ {_room.RoomId}번 방 대기실 ═══════════", ConsoleColor.Cyan);
            PrintKeys("대기실 조작", $"R {readyKey} · Z 방 나가기 · Q 종료");
            Print($"  현재 인원 {_room.Players.Count}/{_room.MaxPlayers}명");

            foreach (RoomPlayer p in _room.Players)
            {
                string mark = p.IsHost ? "[방장]" : p.IsReady ? "[준비]" : "[대기]";
                ConsoleColor color = p.IsHost ? ConsoleColor.Magenta : p.IsReady ? ConsoleColor.Green : ConsoleColor.Gray;
                Print($"  {mark} {p.Nickname}{(p.PlayerId == _myId ? " (나)" : "")}  ({p.Wins}회 승리)", color);
            }
        }

        private static void RenderGame()
        {
            if (_width < MIN_W || _height < MIN_H)
            {
                Print($"창이 작아서 게임 화면을 그릴 수 없습니다. 창을 키워 주세요. (지금 {_width}x{_height}, 최소 {MIN_W}x{MIN_H})", ConsoleColor.Red);
                return;
            }

            // ── 위쪽 : 안내 · 차례 순서 · 서버 문장 ──
            At(0, 0, $"═══════════ {_room.RoomId}번 방 게임 중 ═══════════", ConsoleColor.Cyan);
            At(0, 1, "[게임 조작] Space 카드 뒤집기 (내 차례일 때) · Enter 벨 (언제든지)", ConsoleColor.White);
            At(0, 2, "  게임 중에는 나갈 수 없습니다. 한 명이라도 끊기면 모두 로비로 돌아갑니다.", ConsoleColor.DarkGray);

            int y = LOG_Y;
            foreach (var (text, color) in _log.TakeLast(LOG_ROWS)) At(0, y++, text, color);
            At(0, LOG_Y - 1,   new string('─', MIN_W - 1), ConsoleColor.DarkGray);
            At(0, BOARD_Y - 1, new string('─', MIN_W - 1), ConsoleColor.DarkGray);

            List<PlayerCards> players = _cards.Players;      // 차례 순서
            PlayerCards? turn = players.Find(p => p.PlayerId == _cards.TurnPlayerId);
            if (turn == null) return;      // 아직 CARD_COUNTS 가 오기 전

            bool mine = turn.PlayerId == _myId;
            At(0, 3, $"  지금 차례 : {NameOf(turn)}", mine ? ConsoleColor.Yellow : ConsoleColor.White);

            y = 4;
            foreach (PlayerCards p in players)
            {
                int wins = _room.Players.Find(r => r.PlayerId == p.PlayerId)?.Wins ?? 0;
                At(0, y++, $"{(p == turn ? " >" : "  ")} {NameOf(p)}  남은 카드 {p.Count,2}장  ({wins}회 승리)",
                   p == turn ? ConsoleColor.White : ConsoleColor.Gray);
            }

            // ── 아래쪽 : 카드와 차례 화살표만 ──
            int center = _width / 2;
            int me     = players.FindIndex(p => p.PlayerId == _myId);
            for (int i = 0; i < players.Count; i++)
            {
                PlayerCards p = players[(me + i) % players.Count];
                Seat seat = SEATS[players.Count][i];
                DrawCard(center + seat.Dx - CARD_W / 2, seat.Y, p, p == turn);
                if (p != turn) continue;

                string label = mine ? "내 차례" : $"{Fit(p.Nickname, CARD_W)} 차례";
                ConsoleColor color = mine ? ConsoleColor.Yellow : ConsoleColor.White;
                At(center - WidthOf(label) / 2, BOARD_Y + CARD_H, label, color);
                for (int k = 0; k < seat.Arrow.Length; k++)
                    At(center - seat.Arrow[k].Length / 2, BOARD_Y + CARD_H + 1 + k, seat.Arrow[k], color);
            }
        }

        private static void DrawCard(int x, int y, PlayerCards p, bool isTurn)
        {
            ConsoleColor line = isTurn ? ConsoleColor.White : ConsoleColor.DarkGray;
            string bar = new string('─', CARD_W - 2);
            At(x, y, $"┌{bar}┐", line);
            for (int i = 1; i < CARD_H - 1; i++)
            {
                At(x,              y + i, "│", line);
                At(x + CARD_W - 1, y + i, "│", line);
            }
            At(x, y + CARD_H - 1, $"└{bar}┘", line);
            At(x + 2, y, $" {Fit(NameOf(p), CARD_W - 6)} ", line);

            // 기호와 색은 서버가 DB 에서 읽어 보낸 값 그대로입니다
            if (!_opened.TryGetValue(p.PlayerId, out CardOpenPacket? card)) return;
            ConsoleColor color = Enum.TryParse(card.Color, out ConsoleColor c) ? c : ConsoleColor.White;
            foreach (var (col, row) in PIPS[card.Count])
                At(x + 4 + col * 4, y + 1 + row * 2, card.Symbol, color);
        }

        private static string NameOf(PlayerCards p) => p.Nickname + (p.PlayerId == _myId ? " (나)" : "");

        /// <summary>콘솔에서 차지하는 칸 수 — 한글은 두 칸</summary>
        private static int WidthOf(string text) => text.Sum(c => c >= 0x2E80 ? 2 : 1);

        private static string Fit(string text, int width)
        {
            while (WidthOf(text) > width) text = text[..^1];
            return text;
        }

        /// <summary>정해진 자리에 쓰기</summary>
        private static void At(int x, int y, string text, ConsoleColor color)
        {
            // 그리는 도중에 창이 줄면 자리가 없어집니다. 바로 뒤에 KeyLoopAsync 가 새 크기로 다시 그립니다
            try { Console.SetCursorPosition(x, y); }
            catch (ArgumentOutOfRangeException) { return; }

            Console.ForegroundColor = color;
            Console.Write(text);
            Console.ResetColor();
        }

        private static void PrintKeys(string title, string keys)
        {
            Print($"[{title}] {keys}", ConsoleColor.White);
            Print("");
        }

        private static void Print(string text, ConsoleColor? color = null)
        {
            lock (_consoleLock)
            {
                if (color != null) Console.ForegroundColor = color.Value;
                Console.WriteLine(text);
                Console.ResetColor();
            }
        }
    }
}
