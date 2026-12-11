using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace BattleArenaServer
{
    /// <summary>
    /// 할리갈리 게임 서버
    ///
    ///   접속 → 로그인 → 로비(방 목록) → 방 → 전원 준비 → 방장이 게임 시작
    ///
    /// 카드 · 벨, DB 연결은 아직 없습니다.
    /// </summary>
    public class GameServer
    {
        public static GameServer Instance { get; private set; } = null!;

        private const int PORT = 7777;

        /// <summary>방 목록이 콘솔 한 화면에 들어가는 만큼만</summary>
        private const int MAX_ROOMS = 10;

        private Socket? _listenSocket;
        private int _nextPlayerId = 0;

        // ── 8주차 추가 ──
        private readonly SaveQueue _saveQueue = new SaveQueue();

        // 로그인 · 방 입장 · 준비 · 퇴장은 여러 수신 루프에서 동시에 들어옵니다.
        // "자리 있나 확인 → 입장" 사이에 끼어들지 못하게 이 잠금 안에서만 처리합니다.
        // 보내기도 잠금 안에서 해야 받는 쪽에 순서대로 도착합니다.
        private readonly object _roomLock = new object();
        private readonly List<Room> _rooms = new List<Room>();
        private int _nextRoomId = 0;

        /// <summary>벨과 뒤집기를 도착한 순서대로 처리하는 틱 루프</summary>
        public GameLoop Loop { get; } = new GameLoop();

        /// <summary>카드 한 벌 — 서버 시작 때 DB 에서 만들고, 그 뒤로는 읽기만 합니다</summary>
        private List<Card> _deck = new List<Card>();

        // 접속 중인 클라이언트 목록
        // ConcurrentDictionary : 여러 쓰레드가 동시에 접근해도 안전한 사전
        private readonly ConcurrentDictionary<int, ClientSession> _sessions = new();

        public GameServer()
        {
            Instance = this;
        }

        // ═══════════════════════════════════════
        // 서버 시작
        // ═══════════════════════════════════════
        public async Task StartAsync()
        {
            PrintBanner();

            // ── 1단계 : 소켓 만들기 ──
            _listenSocket = new Socket(
                AddressFamily.InterNetwork,  // IPv4
                SocketType.Stream,           // TCP는 Stream
                ProtocolType.Tcp);

            // ── 2단계 : 주소에 묶기 (Bind) ──
            // 0.0.0.0 = 이 컴퓨터의 모든 네트워크로 들어오는 연결을 받겠다
            IPEndPoint endPoint = new IPEndPoint(IPAddress.Any, PORT);
            _listenSocket.Bind(endPoint);

            // ── DB 연결 ──
            //   포트를 잡은 뒤에 해야 합니다. 서버를 실수로 두 번 켰을 때,
            //   포트를 못 잡고 꺼질 서버가 hg:online 을 지우면 안 됩니다.

            // 아이디 확인 · 카드 덱 (MariaDB)
            if (await Db.CheckAsync()) await LoadDeckAsync();

            // 중복 로그인 확인 (Redis) — 꺼져 있어도 서버는 뜨고, 그동안은 서버 메모리로 확인합니다
            RedisCache.Reconnected += () => _ = OnlineUsers.SyncAsync("재연결");
            if (await RedisCache.ConnectAsync())
                await OnlineUsers.SyncAsync("서버 시작");

            // ── 3단계 : 대기 시작 (Listen) ──
            // 100 = 동시에 대기시킬 수 있는 접속 요청 수
            _listenSocket.Listen(100);

            Console.WriteLine($"[TCP] 포트 {PORT}번에서 접속을 기다립니다...");

            _ = Loop.RunAsync();
            _ = _saveQueue.RunAsync();
            _ = ConsoleCommandLoopAsync();

            // ── 4단계 : 접속 받기 (Accept) 무한 반복 ──
            while (true)
            {
                // 클라이언트가 접속할 때까지 여기서 대기
                Socket clientSocket = await _listenSocket.AcceptAsync();

                // 플레이어 ID 발급
                int playerId = Interlocked.Increment(ref _nextPlayerId);

                // 세션 만들고 목록에 추가
                ClientSession session = new ClientSession(clientSocket, playerId);
                _sessions.TryAdd(playerId, session);

                Console.WriteLine($"[현재 접속자] {_sessions.Count}명");

                // 이 클라이언트 전용 처리를 시작 (기다리지 않고 바로 다음 접속 받으러 감)
                _ = session.RunAsync();
            }
        }

        /// <summary>실패해도 서버는 뜹니다. 대신 게임을 시작할 수 없습니다 (ReadyOrStart)</summary>
        private async Task LoadDeckAsync()
        {
            try
            {
                _deck = await CardRepository.LoadDeckAsync();
                Console.WriteLine($"[카드] 덱 {_deck.Count}장 — " + string.Join(" · ",
                    _deck.GroupBy(c => c.Symbol).Select(g => $"{g.Key} {g.Count()}장")));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[카드] 카드를 읽지 못했습니다 : {ex.Message}");
            }
        }

        /// <summary>
        /// 랭킹 · MongoDB 연결 — 아직 부르지 않습니다
        /// 연결할 때 StartAsync 의 Redis 연결 다음에서 await 하면 됩니다.
        /// </summary>
        private async Task ConnectDatabasesAsync()
        {
            // ── 9주차 : 랭킹이 비어 있으면 MySQL 에서 채우기 ──
            await RankingCache.EnsureFilledAsync("서버 시작");

            //   Redis 를 재시작하면 데이터가 비어 있을 수 있습니다 → 다시 붙는 순간 확인
            RedisCache.Reconnected += () => _ = RankingCache.EnsureFilledAsync("재연결");

            // ── 10주차 : MongoDB 연결 (판 로그) ──
            //   MongoDB 가 없어도 서버는 뜹니다. 판 로그만 남지 않습니다.
            try
            {
                if (await MongoStore.ConnectAsync())
                    Console.WriteLine($"[Mongo] 판 로그 {await MatchLogRepository.CountAsync()}개");
            }
            catch (NotImplementedException ex)
            {
                Console.WriteLine($"[Mongo] {ex.Message} 이 아직 비어 있습니다. MongoDB 없이 시작합니다.");
            }
        }

        // ═══════════════════════════════════════
        // [8주차] 서버 콘솔 명령
        //
        //   rank     랭킹 TOP 10 — Redis 에서 (9주차). Redis 가 없으면 MySQL
        //   rankdb   랭킹 TOP 10 — MySQL 에서 (8주차 그대로, 비교용)
        //   rebuild  Redis 랭킹을 MySQL 로 다시 채우기
        //   who    지금 접속자
        //   log 닉네임     최근 판 5개 — MongoDB (10주차)
        //   replay 판번호  그 판에 일어난 일 — MongoDB (10주차)
        // ═══════════════════════════════════════
        private async Task ConsoleCommandLoopAsync()
        {
            await Task.Yield();

            while (true)
            {
                string? line = await Task.Run(() => Console.ReadLine());
                if (line == null) return;            // 입력이 없는 환경(서비스 등)

                // ── 10주차 : 인자가 있는 명령 (log 홍길동 · replay 7) ──
                string trimmed = line.Trim();
                if (trimmed.StartsWith("log "))
                {
                    await PrintRecentLogsAsync(trimmed.Substring(4).Trim());
                    continue;
                }
                if (trimmed.StartsWith("replay "))
                {
                    if (long.TryParse(trimmed.Substring(7).Trim(), out long id)) await PrintReplayAsync(id);
                    else Console.WriteLine("  사용법 : replay 판번호   (예 : replay 7)");
                    continue;
                }

                switch (line.Trim().ToLower())
                {
                    case "rank":
                        await PrintRankingAsync();
                        break;

                    case "rankdb":
                        await PrintRankingFromDbAsync();
                        break;

                    case "rebuild":
                        await RebuildRankingAsync();
                        break;

                    case "who":
                        foreach (var s in GetSessions())
                            Console.WriteLine($"  접속번호 {s.PlayerId,3} · DB id {s.DbPlayerId,4} · {s.Nickname}");
                        break;

                    case "":
                        break;

                    default:
                        Console.WriteLine("  명령 : rank (Redis 랭킹) · rankdb (MySQL 랭킹) · rebuild (Redis 다시 채우기) · who (접속자)");
                        Console.WriteLine("         log 닉네임 (최근 판 5개 · MongoDB) · replay 판번호 (판 다시 보기 · MongoDB)");
                        break;
                }
            }
        }

        // ── 10주차 : 판 로그 (MongoDB) ──
        private static async Task PrintRecentLogsAsync(string nickname)
        {
            if (!MongoStore.IsAvailable) { Console.WriteLine("  MongoDB 가 연결되어 있지 않습니다."); return; }
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var logs = await MatchLogRepository.RecentByNicknameAsync(nickname, 5);
                Console.WriteLine($"  ── {nickname} 의 최근 판 {logs.Count}개 (MongoDB · {sw.Elapsed.TotalMilliseconds:0.0}ms) ──");
                foreach (var log in logs)
                {
                    var me = log.Players.Find(p => p.Nickname == nickname);
                    if (me == null) continue;
                    Console.WriteLine($"  판번호 {log.MatchId,4} · {log.EndedAt.ToLocalTime():MM-dd HH:mm} · {me.Ranking}위/{log.Players.Count}명 · {me.Score,3}점 · 코인 {me.Coins} · 보석 {me.Gems} · 사건 {log.Events.Count}개");
                }
                if (logs.Count == 0) Console.WriteLine("  판 기록이 없습니다.");
            }
            catch (NotImplementedException ex) { Console.WriteLine($"  {ex.Message} 이 비어 있습니다."); }
            catch (Exception ex) { Console.WriteLine($"  읽지 못했습니다 : {ex.GetType().Name}"); }
        }

        private static async Task PrintReplayAsync(long matchId)
        {
            if (!MongoStore.IsAvailable) { Console.WriteLine("  MongoDB 가 연결되어 있지 않습니다."); return; }
            try
            {
                MatchLog? log = await MatchLogRepository.FindByMatchIdAsync(matchId);
                if (log == null) { Console.WriteLine($"  판번호 {matchId} 의 로그가 없습니다."); return; }

                Console.WriteLine($"  ── 판번호 {log.MatchId} ({log.RoundNo}판) · {log.StartedAt.ToLocalTime():HH:mm:ss} ~ {log.EndedAt.ToLocalTime():HH:mm:ss} ──");
                foreach (var e in log.Events)
                {
                    string what = e.Type switch
                    {
                        "pickup" => $"{e.Who} 이(가) {(e.Item == "gem" ? "보석" : "코인")} 획득 +{e.Points} ({e.X},{e.Y})",
                        "lead"   => $"★ {e.Who} 선두! ({e.Score}점)",
                        _        => $"{e.Type} {e.Who}",
                    };
                    Console.WriteLine($"  {e.T,5:0.0}s  {what}");
                }
                Console.WriteLine("  결과 : " + string.Join(" · ", log.Players.ConvertAll(p => $"{p.Ranking}위 {p.Nickname} {p.Score}점")));
            }
            catch (NotImplementedException ex) { Console.WriteLine($"  {ex.Message} 가 비어 있습니다."); }
            catch (Exception ex) { Console.WriteLine($"  읽지 못했습니다 : {ex.GetType().Name}"); }
        }

        // ── 9주차 : rank 는 Redis 에서 ──
        private static async Task PrintRankingAsync()
        {
            if (!RedisCache.IsAvailable)
            {
                Console.WriteLine("  Redis 가 연결되어 있지 않아 MySQL 에서 읽습니다.");
                await PrintRankingFromDbAsync();
                return;
            }

            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var top = await RankingCache.TopAsync(10);
                long total = await RankingCache.CountAsync();
                sw.Stop();

                Console.WriteLine($"  ── 랭킹 TOP 10 (Redis · {total}명 중 · {sw.Elapsed.TotalMilliseconds:0.0}ms) ──");
                foreach (var e in top)
                    Console.WriteLine($"  {e.Rank,2}위  {e.Nickname,-10} {e.Score,4}점");
            }
            catch (NotImplementedException ex)
            {
                Console.WriteLine($"  {ex.Message} 가 비어 있습니다. MySQL 에서 읽습니다.");
                await PrintRankingFromDbAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Redis 에서 읽지 못했습니다 : {ex.Message}");
            }
        }

        private static async Task RebuildRankingAsync()
        {
            if (!RedisCache.IsAvailable || !Db.IsAvailable)
            {
                Console.WriteLine("  Redis 와 MySQL 이 둘 다 연결되어 있어야 합니다.");
                return;
            }
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int n = await RankingCache.RebuildAsync();
                Console.WriteLine($"  [랭킹] MySQL 에서 {n}명을 다시 채웠습니다 ({sw.ElapsedMilliseconds}ms)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  다시 채우지 못했습니다 : {ex.Message}");
            }
        }

        // ── 8주차 그대로 : MySQL 에서 ──
        private static async Task PrintRankingFromDbAsync()
        {
            if (!Db.IsAvailable)
            {
                Console.WriteLine("  DB 없이 실행 중이라 랭킹이 없습니다.");
                return;
            }

            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var top = await RankingRepository.TopAsync(10);
                sw.Stop();

                Console.WriteLine($"  ── 랭킹 TOP 10 (MySQL · {sw.Elapsed.TotalMilliseconds:0.0}ms) ──");
                for (int i = 0; i < top.Count; i++)
                    Console.WriteLine($"  {i + 1,2}위  {top[i].Nickname,-10} {top[i].BestScore,4}점  ({top[i].GamesPlayed}판)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  랭킹을 읽지 못했습니다 : {ex.Message}");
            }
        }

        // ═══════════════════════════════════════
        // 세션 관리
        // ═══════════════════════════════════════
        public void RemoveSession(int playerId)
        {
            lock (_roomLock)
            {
                if (!_sessions.TryRemove(playerId, out ClientSession? left)) return;
                Console.WriteLine($"[현재 접속자] {_sessions.Count}명");

                RemoveFromRoom(left);
            }
        }

        // ═══════════════════════════════════════
        // 로그인 → 로비
        // ═══════════════════════════════════════

        /// <summary>아이디 확인이 끝난 사람을 로비에 들입니다 (확인은 ClientSession.HandleLoginAsync)</summary>
        public void EnterLobby(ClientSession session, string greeting)
        {
            lock (_roomLock)
            {
                session.IsLoggedIn = true;
                _ = session.SendAsync(new LoginResultPacket
                {
                    Success  = true,
                    PlayerId = session.PlayerId,
                    Nickname = session.Nickname,
                    Message  = greeting,
                });
                _ = session.SendAsync(MakeRoomList());
            }
        }

        /// <summary>연결은 유지하고 로그인 전 상태로 되돌립니다 — 로비에서만 됩니다</summary>
        public bool Logout(ClientSession session)
        {
            lock (_roomLock)
            {
                if (!session.IsLoggedIn || session.Room != null) return false;

                session.IsLoggedIn = false;
                Console.WriteLine($"[로그아웃] {session.Nickname} (접속번호 {session.PlayerId})");
                _ = session.SendAsync(new LogoutResultPacket());
                return true;
            }
        }

        // ═══════════════════════════════════════
        // 방
        // ═══════════════════════════════════════
        public void CreateRoom(ClientSession session)
        {
            lock (_roomLock)
            {
                if (!session.IsLoggedIn || session.Room != null) return;

                if (_rooms.Count >= MAX_ROOMS)
                {
                    SendSystem(session, $"방을 더 만들 수 없습니다. (최대 {MAX_ROOMS}개)");
                    return;
                }

                var room = new Room(++_nextRoomId);
                _rooms.Add(room);
                EnterRoom(session, room);
            }
        }

        public void JoinRoom(ClientSession session, int roomId)
        {
            lock (_roomLock)
            {
                if (!session.IsLoggedIn || session.Room != null) return;

                Room? room = _rooms.Find(r => r.Id == roomId);
                string? reason =
                    room == null                             ? "없어진 방입니다." :
                    room.Started                             ? "이미 게임이 진행 중인 방입니다." :
                    room.Players.Count >= Room.MAX_PLAYERS   ? $"방이 가득 찼습니다. (최대 {Room.MAX_PLAYERS}명)" : null;

                if (reason != null) SendSystem(session, reason);
                else                EnterRoom(session, room!);
            }
        }

        private void EnterRoom(ClientSession session, Room room)
        {
            room.Players.Add(session);
            session.Room    = room;
            session.IsReady = false;

            Console.WriteLine($"[방 {room.Id}] {session.Nickname} 입장 ({room.Players.Count}명)");
            SendRoomChanged(room);
            SendSystem(room, $"{session.Nickname}님이 들어왔습니다.");
        }

        /// <summary>Z 키 — 게임 중에는 나갈 수 없습니다</summary>
        public void LeaveRoom(ClientSession session)
        {
            lock (_roomLock)
            {
                if (session.Room == null) return;

                if (session.Room.Started) SendSystem(session, "게임 중에는 방을 나갈 수 없습니다.");
                else                      RemoveFromRoom(session);
            }
        }

        /// <summary>방에서 빼기 — Z 로 나갔거나 연결이 끊겼을 때 (_roomLock 안에서 부릅니다)</summary>
        private void RemoveFromRoom(ClientSession session)
        {
            Room? room = session.Room;
            if (room == null) return;

            if (room.Started)
            {
                AbortGame(room, session);
                return;
            }

            bool wasHost = room.Host == session;
            room.Players.Remove(session);
            session.Room = null;
            Console.WriteLine($"[방 {room.Id}] {session.Nickname} 퇴장 ({room.Players.Count}명)");

            if (room.Players.Count == 0)
            {
                _rooms.Remove(room);
                SendRoomChanged(room);
                return;
            }

            SendRoomChanged(room);
            SendSystem(room, $"{session.Nickname}님이 나갔습니다.");
            if (wasHost) SendSystem(room, $"{room.Host.Nickname}님이 방장이 되었습니다.");
        }

        /// <summary>게임 중 한 명이라도 끊기면 게임을 끝내고 방을 없앱니다 — 남은 사람은 전부 로비로</summary>
        private void AbortGame(Room room, ClientSession left)
        {
            Console.WriteLine($"[방 {room.Id}] {left.Nickname} 접속 끊김 — 게임 강제 종료");

            var players = room.Players.ToList();
            _rooms.Remove(room);
            room.Players.Clear();
            foreach (var p in players)
            {
                p.Room    = null;
                p.IsReady = false;
            }

            SendRoomChanged(room);      // 이제 로비 사람이라 방 목록을 받습니다
            foreach (var p in players)
                if (p != left) SendSystem(p, $"{left.Nickname}님의 접속이 끊겨 게임이 종료되었습니다. 로비로 돌아왔습니다.");
        }

        /// <summary>R 키 — 방장은 게임 시작, 나머지는 준비 / 준비 취소</summary>
        public void ReadyOrStart(ClientSession session)
        {
            lock (_roomLock)
            {
                Room? room = session.Room;
                if (room == null) return;

                if (room.Started)
                {
                    SendSystem(session, "이미 게임이 시작되었습니다.");
                    return;
                }

                if (room.Host != session)
                {
                    session.IsReady = !session.IsReady;
                    SendRoomChanged(room);
                    SendSystem(room, $"{session.Nickname}님 준비 {(session.IsReady ? "완료" : "취소")}");
                    return;
                }

                if (room.Players.Count < Room.MIN_PLAYERS)
                {
                    SendSystem(session, $"{Room.MIN_PLAYERS}명 이상이어야 시작할 수 있습니다.");
                    return;
                }

                var notReady = room.Players.Where(p => p != session && !p.IsReady).Select(p => p.Nickname).ToList();
                if (notReady.Count > 0)
                {
                    SendSystem(session, $"아직 준비하지 않은 사람이 있습니다 : {string.Join(", ", notReady)}");
                    return;
                }

                if (_deck.Count == 0)
                {
                    SendSystem(session, "서버가 카드를 읽지 못해 시작할 수 없습니다. DB 를 확인하고 서버를 다시 켜 주세요.");
                    return;
                }

                var game = new CardGame(_deck, room.Players.Select(p => p.PlayerId));
                room.Game = game;

                string deal = $"한 사람에 {game.CountOf(session.PlayerId)}장" + (game.Excluded > 0 ? $", 남은 {game.Excluded}장은 제외" : "");
                Console.WriteLine($"[방 {room.Id}] 게임 시작 — {string.Join(", ", room.Players.Select(p => p.Nickname))} ({deal})");
                SendRoomChanged(room);
                SendCardCounts(room, game);
                SendSystem(room, $"게임을 시작합니다! ({deal})");
            }
        }

        // ═══════════════════════════════════════
        // 게임
        // ═══════════════════════════════════════
        /// <summary>Space 키 (틱 루프에서 부릅니다) — 자기 차례가 아니면 아무 답도 하지 않습니다</summary>
        public void Flip(ClientSession session)
        {
            lock (_roomLock)
            {
                Room? room = session.Room;
                CardGame? game = room?.Game;
                Card? card = game?.Flip(session.PlayerId);
                if (card == null) return;

                Console.WriteLine($"[방 {room!.Id}] {session.Nickname} 뒤집기 {card.Symbol} {card.Count}개 (남은 {game!.CountOf(session.PlayerId)}장)");

                var open = new CardOpenPacket
                {
                    PlayerId = session.PlayerId,
                    Nickname = session.Nickname,
                    FruitId  = card.FruitId,
                    Count    = card.Count,
                    Symbol   = card.Symbol,
                    Color    = card.Color,
                };
                foreach (var p in room.Players) _ = p.SendAsync(open);
                SendCardCounts(room, game);
                if (game.IsOver) EndGame(room, game);
            }
        }

        /// <summary>Enter 키 (틱 루프에서 부릅니다) — 차례와 상관없이 누구나. 무시할 벨이면 아무 답도 하지 않습니다</summary>
        public void Bell(ClientSession session)
        {
            lock (_roomLock)
            {
                Room? room = session.Room;
                CardGame? game = room?.Game;
                int? change = game?.Bell(session.PlayerId, Environment.TickCount64);
                if (change == null) return;

                bool success = change > 0;
                Console.WriteLine($"[방 {room!.Id}] {session.Nickname} 벨 {(success ? "정답" : "오답")} ({change:+0;-0;0}장)");

                var result = new BellResultPacket
                {
                    PlayerId   = session.PlayerId,
                    Nickname   = session.Nickname,
                    Success    = success,
                    CardChange = change.Value,
                };
                foreach (var p in room.Players) _ = p.SendAsync(result);
                SendCardCounts(room, game!);
                if (game!.IsOver) EndGame(room, game);
            }
        }

        /// <summary>등수를 알리고 대기실로 돌려보냅니다 (_roomLock 안에서 부릅니다)</summary>
        private void EndGame(Room room, CardGame game)
        {
            var result = new GameResultPacket
            {
                Players = room.Players.Select(p => new PlayerResult
                {
                    PlayerId = p.PlayerId,
                    Nickname = p.Nickname,
                    Count    = game.CountOf(p.PlayerId),
                    Rank     = game.RankOf(p.PlayerId),
                }).OrderBy(r => r.Rank).ToList(),
            };
            Console.WriteLine($"[방 {room.Id}] 게임 끝 — {string.Join(" · ", result.Players.Select(r => $"{r.Rank}등 {r.Nickname} {r.Count}장"))}");

            // 저장은 기다리지 않습니다. 이 함수는 틱 루프 안이라 기다리면 모든 방이 멈춥니다
            _saveQueue.Enqueue(new MatchRecord
            {
                EndedAt = DateTime.Now,
                Entries = room.Players.Select(p => new MatchEntry
                {
                    PlayerId  = p.DbPlayerId,
                    Nickname  = p.Nickname,
                    CardsLeft = game.CountOf(p.PlayerId),
                    Ranking   = game.RankOf(p.PlayerId),
                }).ToList(),
            });

            room.Game = null;
            foreach (var p in room.Players) p.IsReady = false;

            // 대기실로 바뀐 다음에 결과를 보내야 결과가 대기실 화면에 남습니다
            SendRoomChanged(room);
            foreach (var p in room.Players) _ = p.SendAsync(result);
        }

        /// <summary>저장이 끝난 판의 우승 횟수를 화면에 바로 반영합니다 (저장 큐가 부릅니다)</summary>
        public void UpdateWins(MatchRecord match)
        {
            lock (_roomLock)
            {
                var rooms = new HashSet<Room>();
                foreach (MatchEntry e in match.Entries)
                {
                    ClientSession? s = FindSessionByDbId(e.PlayerId);
                    if (s == null) continue;      // 그사이 나감 — 다음 로그인 때 DB 에서 읽습니다
                    s.Wins = e.Wins;
                    if (s.Room != null) rooms.Add(s.Room);
                }
                foreach (Room room in rooms) SendRoomChanged(room);
            }
        }

        // ── 보내기 (전부 _roomLock 안에서 부릅니다) ──

        /// <summary>방 안 사람에게는 방 상태를, 로비 사람에게는 방 목록을 다시 보냅니다</summary>
        private void SendRoomChanged(Room room)
        {
            var state = new RoomStatePacket
            {
                RoomId     = room.Id,
                MaxPlayers = Room.MAX_PLAYERS,
                Started    = room.Started,
                Players    = room.Players.Select(p => new RoomPlayer
                {
                    PlayerId = p.PlayerId,
                    Nickname = p.Nickname,
                    IsHost   = p == room.Host,
                    IsReady  = p.IsReady,
                    Wins     = p.Wins,
                }).ToList(),
            };
            foreach (var p in room.Players) _ = p.SendAsync(state);

            var list = MakeRoomList();
            foreach (var s in _sessions.Values)
                if (s.IsLoggedIn && s.Room == null) _ = s.SendAsync(list);
        }

        /// <summary>남은 카드 수와 지금 차례 — 차례 순서대로 담습니다</summary>
        private static void SendCardCounts(Room room, CardGame game)
        {
            var counts = new CardCountsPacket
            {
                TurnPlayerId = game.CurrentPlayerId,
                Players      = game.Order.Select(id => new PlayerCards
                {
                    PlayerId = id,
                    Nickname = room.Players.First(p => p.PlayerId == id).Nickname,
                    Count    = game.CountOf(id),
                }).ToList(),
            };
            foreach (var p in room.Players) _ = p.SendAsync(counts);
        }

        private RoomListPacket MakeRoomList() => new RoomListPacket
        {
            Rooms = _rooms.Select(r => new RoomInfo
            {
                RoomId       = r.Id,
                HostNickname = r.Host.Nickname,
                PlayerCount  = r.Players.Count,
                MaxPlayers   = Room.MAX_PLAYERS,
                Started      = r.Started,
            }).ToList(),
        };

        private static void SendSystem(ClientSession session, string text)
            => _ = session.SendAsync(new SystemMessagePacket { Text = text });

        private static void SendSystem(Room room, string text)
        {
            foreach (var p in room.Players) SendSystem(p, text);
        }

        // ═══════════════════════════════════════
        // 조회
        // ═══════════════════════════════════════

        /// <summary>[9주차] DB id 로 접속 중인 세션 찾기 (없으면 null)</summary>
        public ClientSession? FindSessionByDbId(int dbPlayerId)
            => _sessions.Values.FirstOrDefault(s => s.IsLoggedIn && s.DbPlayerId == dbPlayerId);

        /// <summary>현재 접속 중인 세션 전체</summary>
        public System.Collections.Generic.List<ClientSession> GetSessions()
        {
            return new System.Collections.Generic.List<ClientSession>(_sessions.Values);
        }

        // ═══════════════════════════════════════
        // 시작 화면
        // ═══════════════════════════════════════
        private void PrintBanner()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("╔════════════════════════════════════╗");
            Console.WriteLine("║         할리갈리 게임 서버         ║");
            Console.WriteLine("║         TCP 7777 · 방마다 2~4인    ║");
            Console.WriteLine("╚════════════════════════════════════╝");
            Console.ResetColor();

            if (PlayerRepository.UnsafeSql)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine();
                Console.WriteLine("  ★★  SQL 을 문자열로 붙이는 모드입니다 (--unsafesql)  ★★");
                Console.WriteLine("      예제 G 7번(SQL 인젝션)이 뚫립니다. 시연용입니다.");
                Console.ResetColor();
            }

            Console.WriteLine();
        }

        // ═══════════════════════════════════════
        // 진입점
        // ═══════════════════════════════════════
        public static async Task Main(string[] args)
        {
            // --unsafesql : 로그인 SQL 을 문자열로 붙임 (SQL 인젝션 시연용)
            if (args.Contains("--unsafesql"))
                PlayerRepository.UnsafeSql = true;

            GameServer server = new GameServer();

            try
            {
                await server.StartAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[서버 에러] {ex.Message}");
                Console.WriteLine("아무 키나 누르면 종료합니다.");
                Console.ReadKey();
            }
        }
    }
}
