using System;
using System.Collections.Generic;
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
    ///  화면  로그인 → 로비(방 목록) ⇄ 방
    ///        로비와 방은 서버가 정합니다.
    ///        ROOM_LIST 를 받으면 로비, ROOM_STATE 를 받으면 방 화면입니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class Program
    {
        private const string SERVER_IP = "127.0.0.1";
        private const int    TCP_PORT  = 7777;
        private const int    MAX_LOG   = 8;

        private enum Screen { Login, Lobby, Room }

        // 받는 쪽과 입력 쪽이 동시에 화면을 씁니다.
        // 출력 · 색 바꾸기와 아래 화면 상태는 전부 이 잠금 안에서만 다룹니다.
        private static readonly object _consoleLock = new object();

        private static Screen          _screen = Screen.Login;
        private static int             _myId;
        private static List<RoomInfo>  _rooms = new List<RoomInfo>();
        private static int             _selectedRoomId;
        private static RoomStatePacket _room = new RoomStatePacket();
        private static readonly Queue<(string text, ConsoleColor color)> _log = new();

        private static Socket _tcp = null!;
        private static volatile bool _connected;

        /// <summary>로그인 결과를 기다리는 자리 (연결이 끊기면 null 이 들어옵니다)</summary>
        private static volatile TaskCompletionSource<LoginResultPacket?> _loginResult = new();

        public static async Task Main()
        {
            Console.OutputEncoding = Encoding.UTF8;      // 한글 · ● ■ ▲ ★ 이 깨지지 않게
            Console.Title = "할리갈리";
            Print("═══════════ 할리갈리 ═══════════", ConsoleColor.Cyan);

            _tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await _tcp.ConnectAsync(IPAddress.Parse(SERVER_IP), TCP_PORT);
                _connected = true;
                _ = ReceiveLoopAsync();

                if (await LoginAsync()) await KeyLoopAsync();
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
        private static async Task KeyLoopAsync()
        {
            while (_connected)
            {
                // ReadKey 로 막아두면 연결이 끊겨도 키를 누를 때까지 모릅니다
                if (!Console.KeyAvailable)
                {
                    await Task.Delay(20);
                    continue;
                }

                // KeyChar 가 아니라 Key 로 봐야 한글 입력 상태에서도 R · Z 가 먹습니다
                ConsoleKey key = Console.ReadKey(intercept: true).Key;
                if (key == ConsoleKey.Q) return;

                Screen screen;
                int    roomId;
                lock (_consoleLock) { screen = _screen; roomId = _selectedRoomId; }

                if (screen == Screen.Lobby)
                {
                    switch (key)
                    {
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
                        case ConsoleKey.R:        await SendAsync(new ReadyPacket());     break;
                        case ConsoleKey.Z:        await SendAsync(new RoomLeavePacket()); break;
                        case ConsoleKey.Spacebar: AddLog("카드 뒤집기는 아직 만들지 않았습니다.", ConsoleColor.DarkGray); break;
                        case ConsoleKey.Enter:    AddLog("벨은 아직 만들지 않았습니다.", ConsoleColor.DarkGray); break;
                    }
                }
            }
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
                        lock (_consoleLock) _myId = login.PlayerId;
                        AddLog(login.Message, ConsoleColor.Green);
                    }
                    _loginResult.TrySetResult(login);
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
                        _room = state;
                        ShowScreen(Screen.Room);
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
            // 로비 ⇄ 방을 오갈 때만 지난 메시지를 지웁니다 (로그인 인사는 남깁니다)
            if (_screen != screen && _screen != Screen.Login) _log.Clear();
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

                Console.CursorVisible = false;
                Console.Clear();
                if (_screen == Screen.Lobby) RenderLobby();
                else                         RenderRoom();

                Print("────────────────────────────────", ConsoleColor.DarkGray);
                foreach (var (text, color) in _log) Print(text, color);
            }
        }

        private static void RenderLobby()
        {
            Print("═══════════ 할리갈리 로비 ═══════════", ConsoleColor.Cyan);
            Print("C 방 만들기 · ↑↓ 방 고르기 · Enter 들어가기 · Q 종료");
            Print("");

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

            Print($"═══════════ {_room.RoomId}번 방 ({(_room.Started ? "게임 중" : "대기 중")}) ═══════════", ConsoleColor.Cyan);
            Print($"{(_room.Started ? "" : $"R {readyKey} · ")}Space 카드 뒤집기 · Enter 벨 · Z 방 나가기 · Q 종료");
            Print("");
            Print($"  현재 인원 {_room.Players.Count}/{_room.MaxPlayers}명");

            foreach (RoomPlayer p in _room.Players)
            {
                string mark = p.IsHost ? "[방장]" : p.IsReady ? "[준비]" : "[대기]";
                ConsoleColor color = p.IsHost ? ConsoleColor.Magenta : p.IsReady ? ConsoleColor.Green : ConsoleColor.Gray;
                Print($"  {mark} {p.Nickname}{(p.PlayerId == _myId ? " (나)" : "")}", color);
            }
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
