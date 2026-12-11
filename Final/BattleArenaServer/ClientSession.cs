using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace BattleArenaServer
{
    /// <summary>
    /// 클라이언트 한 명과의 연결을 담당
    ///
    /// 클라이언트가 접속할 때마다 이 객체가 하나씩 만들어집니다.
    /// 100명이 접속하면 ClientSession 객체도 100개가 됩니다.
    /// </summary>
    public class ClientSession
    {
        public int    PlayerId { get; private set; }
        public string Nickname { get; private set; } = "Unknown";

        // ── 아래 셋은 GameServer 의 방 잠금 안에서만 바꿉니다 ──
        public bool  IsLoggedIn { get; set; }
        public Room? Room       { get; set; }      // null 이면 로비
        public bool  IsReady    { get; set; }

        // ── 8주차 추가 ──

        /// <summary>
        /// DB 의 players.id (로그인할 때 채워집니다)
        ///
        /// ★ PlayerId 와 헷갈리지 마세요
        ///
        ///   PlayerId     접속할 때마다 새로 받는 번호   1, 2, 3 ...   (서버를 끄면 사라짐)
        ///   DbPlayerId   DB 에 영원히 남는 번호         홍길동 = 1    (언제 들어와도 같음)
        ///
        /// 판 결과를 저장할 때는 DbPlayerId 를 씁니다.
        /// 0 이면 DB 없이 들어온 손님입니다. 결과가 저장되지 않습니다.
        /// </summary>
        public int DbPlayerId { get; set; }

        /// <summary>우승 횟수 — 로그인할 때 DB players.wins 에서 읽습니다</summary>
        public int Wins { get; set; }      // 로그인 뒤로는 GameServer 의 방 잠금 안에서만 바꿉니다

        /// <summary>닉네임 최대 길이 — players.nickname VARCHAR(20) 과 같아야 합니다</summary>
        public const int MAX_NICKNAME = 20;

        private readonly Socket _socket;
        private bool _isConnected = true;

        public ClientSession(Socket socket, int playerId)
        {
            _socket   = socket;
            PlayerId  = playerId;
        }

        // ═══════════════════════════════════════
        // 수신 루프 — 클라이언트가 보낸 패킷을 계속 받음
        // ═══════════════════════════════════════
        public async Task RunAsync()
        {
            Console.WriteLine($"[접속] ID:{PlayerId}  {_socket.RemoteEndPoint}");

            try
            {
                while (_isConnected)
                {
                    // 패킷 하나 받기
                    string? json = await PacketHelper.ReceiveAsync(_socket);

                    // null이면 연결이 끊긴 것
                    if (json == null) break;
                    long arrivedAt = Stopwatch.GetTimestamp();      // 로그·해석에 걸리는 시간이 벨 순서를 바꾸지 않게 바로 적습니다

                    Console.WriteLine($"[수신] ID:{PlayerId}  {json}");

                    // 패킷 처리
                    await HandlePacketAsync(json, arrivedAt);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[에러] ID:{PlayerId}  {ex.Message}");
            }
            finally
            {
                await DisconnectAsync();
            }
        }

        // ═══════════════════════════════════════
        // 패킷 처리
        // ═══════════════════════════════════════
        private async Task HandlePacketAsync(string json, long arrivedAt)
        {
            // JSON에서 Type만 먼저 꺼내기
            dynamic? packet = JsonConvert.DeserializeObject(json);
            if (packet == null) return;

            int type = (int)packet.Type;

            switch (type)
            {
                case PacketType.LOGIN:
                    await HandleLoginAsync(json);
                    break;

                case PacketType.READY:
                    GameServer.Instance.ReadyOrStart(this);
                    break;

                case PacketType.FLIP:
                case PacketType.BELL:
                    GameServer.Instance.Loop.Enqueue(this, type, arrivedAt);      // 판정은 틱 루프에서
                    break;

                case PacketType.ROOM_CREATE:
                    GameServer.Instance.CreateRoom(this);
                    break;

                case PacketType.ROOM_JOIN:
                    GameServer.Instance.JoinRoom(this, (int)packet.RoomId);
                    break;

                case PacketType.ROOM_LEAVE:
                    GameServer.Instance.LeaveRoom(this);
                    break;

                case PacketType.LOGOUT:
                    if (GameServer.Instance.Logout(this)) await ReleaseAccountAsync();
                    break;

                default:
                    Console.WriteLine($"[경고] 모르는 패킷 타입: {type}");
                    break;
            }
        }

        /// <summary>
        /// 로그인 처리
        ///
        /// ── DB players 에 등록된 아이디만 들어올 수 있습니다 ──
        ///
        ///   여기서는 await 로 DB 를 기다려도 됩니다.
        ///   이 함수는 "이 사람 전용" 수신 루프에서 돌기 때문에
        ///   기다리는 동안 멈추는 건 이 사람의 로그인뿐입니다.
        ///   다른 사람의 게임은 계속 돕니다.
        /// </summary>
        private async Task HandleLoginAsync(string json)
        {
            if (IsLoggedIn) return;      // 아이디를 바꾸려면 먼저 로그아웃해야 합니다

            LoginPacket? login = JsonConvert.DeserializeObject<LoginPacket>(json);
            if (login == null) return;

            // ── 1. 닉네임 검사 — DB 에 보내기 전에 ──
            //   VARCHAR(20) 보다 길면 MySQL 이 1406 에러로 거부합니다.
            //   DB 까지 가기 전에 서버가 먼저 막습니다.
            //   줄바꿈 같은 제어 문자는 다른 사람 콘솔 화면을 깨뜨리므로 뺍니다.
            string nick = string.Concat((login.Nickname ?? "").Where(c => !char.IsControl(c))).Trim();
            if (nick.Length == 0)
            {
                await RejectLoginAsync("아이디를 입력해 주세요.");
                return;
            }
            if (nick.Length > MAX_NICKNAME)  nick = nick.Substring(0, MAX_NICKNAME);

            // ── 2. DB 에서 찾기 ──
            PlayerRecord? player;
            try
            {
                player = await PlayerRepository.FindByNicknameAsync(nick);
            }
            catch (Exception ex)
            {
                // 확인할 수 없으면 들여보내지 않습니다. DB 가 돌아오면 다시 시도할 수 있습니다.
                Console.WriteLine($"[DB] 아이디 확인 실패 : {ex.Message}");
                await RejectLoginAsync("DB 에 연결할 수 없어 아이디를 확인하지 못했습니다.");
                return;
            }

            if (player == null)
            {
                await RejectLoginAsync($"등록되지 않은 아이디입니다 : {nick}");
                return;
            }

            // ── 같은 계정이 이미 접속해 있으면 막기 ──
            if (!await OnlineUsers.TryEnterAsync(player.Nickname))
            {
                await RejectLoginAsync($"{player.Nickname} 은(는) 이미 접속 중입니다.");
                return;
            }

            DbPlayerId = player.Id;
            Wins       = player.Wins;
            Nickname   = player.Nickname;     // ★ DB 에 있는 이름이 진짜입니다

            string greeting = $"{Nickname}님, 환영합니다. (우승 {player.Wins}회)";
            greeting += await LastMatchTextAsync(Nickname);    // MongoDB 연결 전에는 빈 문자열

            // ── 3. 로비 입장 ──
            GameServer.Instance.EnterLobby(this, greeting);
            Console.WriteLine($"[로그인] {Nickname} (접속번호 {PlayerId} · DB id {DbPlayerId})");
        }

        /// <summary>거부만 하고 연결은 유지합니다 — 클라이언트가 다른 아이디로 다시 시도합니다</summary>
        private async Task RejectLoginAsync(string reason)
        {
            Console.WriteLine($"[로그인] 거부 (접속번호 {PlayerId}) : {reason}");

            await SendAsync(new LoginResultPacket { Success = false, Message = reason });
        }

        /// <summary>이 아이디로 다시 로그인할 수 있게 풀어 줍니다</summary>
        private async Task ReleaseAccountAsync()
        {
            if (DbPlayerId == 0) return;      // 로그인한 적이 없음
            DbPlayerId = 0;
            await OnlineUsers.LeaveAsync(Nickname);
        }

        // ═══════════════════════════════════════
        // 전송
        // ═══════════════════════════════════════
        /// <summary>
        /// [10주차] 인사말 뒤에 붙일 지난 판 기록 — " · 지난 판 2위 (18점 · 보석 2개)"
        ///
        /// MongoDB 가 없거나, 판 기록이 없거나, 실패하면 빈 문자열.
        /// </summary>
        private static async Task<string> LastMatchTextAsync(string nickname)
        {
            if (!MongoStore.IsAvailable) return "";

            try
            {
                // ═══════════════════════════════════════
                // TODO 6 : 로그인 인사에 지난 판 기록
                //
                //   1. var recent = await MatchLogRepository.RecentByNicknameAsync(nickname, 1);   ← TODO 3
                //   2. 없으면 ""
                //   3. 있으면 그 판의 players 중 내 것을 찾아서
                //        LogPlayer me = recent[0].Players.Find(p => p.Nickname == nickname)!;
                //        return $" · 지난 판 {me.Ranking}위 ({me.Score}점 · 보석 {me.Gems}개)";
                // ═══════════════════════════════════════
                var recent = await MatchLogRepository.RecentByNicknameAsync(nickname, 1);
                if (recent.Count == 0) return "";

                LogPlayer? me = recent[0].Players.Find(p => p.Nickname == nickname);
                return me == null ? "" : $" · 지난 판 {me.Ranking}위 ({me.Score}점 · 보석 {me.Gems}개)";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public async Task SendAsync(object packet)
        {
            if (!_isConnected) return;

            try
            {
                await PacketHelper.SendAsync(_socket, packet);
            }
            catch
            {
                // 여기서 바로 연결을 정리하면 방 정보를 보내는 도중에 방 인원이 바뀝니다.
                // 소켓만 닫으면 RunAsync 의 수신이 끝나면서 DisconnectAsync 를 부릅니다.
                _socket.Close();
            }
        }

        // ═══════════════════════════════════════
        // 연결 종료
        // ═══════════════════════════════════════
        private async Task DisconnectAsync()
        {
            if (!_isConnected) return;
            _isConnected = false;

            Console.WriteLine($"[퇴장] {Nickname} (ID:{PlayerId})");

            try
            {
                _socket.Shutdown(SocketShutdown.Both);
                _socket.Close();
            }
            catch { }

            // 서버에서 제거 (다른 사람들에게 퇴장 알림까지)
            GameServer.Instance.RemoveSession(PlayerId);
            await ReleaseAccountAsync();
        }
    }
}
