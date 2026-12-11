using System.Collections.Generic;

namespace BattleArenaServer
{
    // ★ 이 파일은 TestClient 프로젝트에도 링크되어 같이 컴파일됩니다.
    //   패킷을 고치면 서버와 클라이언트에 동시에 반영됩니다.

    /// <summary>TCP 패킷 종류 ([길이 4바이트][JSON] 의 Type 칸)</summary>
    public static class PacketType
    {
        // ── 할리갈리 : 클라이언트 → 서버 ──
        public const int LOGIN = 1;
        public const int READY = 3;
        public const int FLIP  = 4;   // 카드 뒤집기
        public const int BELL  = 5;
        public const int ROOM_CREATE = 6;
        public const int ROOM_JOIN   = 7;
        public const int ROOM_LEAVE  = 8;
        public const int LOGOUT      = 9;

        // ── 할리갈리 : 서버 → 클라이언트 ──
        public const int LOGIN_RESULT   = 50;
        public const int SYSTEM_MESSAGE = 51;
        public const int CARD_OPEN      = 52;
        public const int BELL_RESULT    = 53;
        public const int CARD_COUNTS    = 54;
        public const int GAME_RESULT    = 55;
        public const int ROOM_LIST      = 56;
        public const int ROOM_STATE     = 57;
        public const int LOGOUT_RESULT  = 58;

        // ── 배틀아레나 : SaveQueue 를 할리갈리로 바꿀 때 같이 지웁니다 ──
        public const int CHAT_ECHO = 12;
    }

    // ═══════════════════════════════════════
    // 할리갈리 : 클라이언트 → 서버
    //
    //   준비 · 뒤집기 · 벨은 "눌렀다" 만 보냅니다.
    //   누가 보냈는지는 서버가 연결(ClientSession)로 압니다.
    // ═══════════════════════════════════════

    public class LoginPacket
    {
        public int    Type     { get; set; } = PacketType.LOGIN;
        public string Nickname { get; set; } = "";
    }

    public class LogoutPacket
    {
        public int Type { get; set; } = PacketType.LOGOUT;
    }

    public class RoomCreatePacket
    {
        public int Type { get; set; } = PacketType.ROOM_CREATE;
    }

    public class RoomJoinPacket
    {
        public int Type   { get; set; } = PacketType.ROOM_JOIN;
        public int RoomId { get; set; }
    }

    public class RoomLeavePacket
    {
        public int Type { get; set; } = PacketType.ROOM_LEAVE;
    }

    /// <summary>R 키 — 방장이 보내면 게임 시작, 나머지가 보내면 준비 / 준비 취소 (구분은 서버가 합니다)</summary>
    public class ReadyPacket
    {
        public int Type { get; set; } = PacketType.READY;
    }

    public class FlipPacket
    {
        public int Type { get; set; } = PacketType.FLIP;
    }

    public class BellPacket
    {
        public int Type { get; set; } = PacketType.BELL;
    }

    // ═══════════════════════════════════════
    // 할리갈리 : 서버 → 클라이언트
    // ═══════════════════════════════════════

    /// <summary>로그인 결과 — 실패하면 Message 에 이유가 담깁니다. 연결은 그대로라 다시 로그인할 수 있습니다</summary>
    public class LoginResultPacket
    {
        public int    Type     { get; set; } = PacketType.LOGIN_RESULT;
        public bool   Success  { get; set; }
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";   // 서버가 확정한 닉네임
        public string Message  { get; set; } = "";
    }

    /// <summary>
    /// 로그아웃 완료 — 연결은 그대로이고, 이 뒤로는 방 목록이 오지 않습니다
    /// 이 패킷을 받으면 클라이언트는 로그인 화면입니다.
    /// </summary>
    public class LogoutResultPacket
    {
        public int Type { get; set; } = PacketType.LOGOUT_RESULT;
    }

    /// <summary>방 목록의 한 줄</summary>
    public class RoomInfo
    {
        public int    RoomId       { get; set; }
        public string HostNickname { get; set; } = "";
        public int    PlayerCount  { get; set; }
        public int    MaxPlayers   { get; set; }
        public bool   Started      { get; set; }
    }

    /// <summary>
    /// 방 목록 — 로비에 있는 사람에게만, 방이 바뀔 때마다 보냅니다
    /// 이 패킷을 받으면 클라이언트는 로비 화면입니다.
    /// </summary>
    public class RoomListPacket
    {
        public int            Type  { get; set; } = PacketType.ROOM_LIST;
        public List<RoomInfo> Rooms { get; set; } = new List<RoomInfo>();
    }

    /// <summary>방 안의 한 사람</summary>
    public class RoomPlayer
    {
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";
        public bool   IsHost   { get; set; }
        public bool   IsReady  { get; set; }
        public int    Wins     { get; set; }      // 지금까지 우승한 횟수
    }

    /// <summary>
    /// 방 상태 — 방 안에 있는 사람에게만, 입장 · 퇴장 · 준비 · 시작 때마다 보냅니다
    /// 이 패킷을 받으면 클라이언트는 방 화면입니다.
    /// </summary>
    public class RoomStatePacket
    {
        public int              Type       { get; set; } = PacketType.ROOM_STATE;
        public int              RoomId     { get; set; }
        public int              MaxPlayers { get; set; }
        public bool             Started    { get; set; }
        public List<RoomPlayer> Players    { get; set; } = new List<RoomPlayer>();   // 들어온 순서
    }

    /// <summary>화면에 그대로 보여줄 안내 (입장 · 준비 · 게임 시작 · 턴 알림 등)</summary>
    public class SystemMessagePacket
    {
        public int    Type { get; set; } = PacketType.SYSTEM_MESSAGE;
        public string Text { get; set; } = "";
    }

    /// <summary>
    /// 카드 공개
    ///
    /// 벨 판정은 서버가 FruitId 로 합니다.
    /// Symbol · Color 는 DB fruits 테이블 값이고, 클라이언트는 받은 대로 보여주기만 합니다.
    /// </summary>
    public class CardOpenPacket
    {
        public int    Type     { get; set; } = PacketType.CARD_OPEN;
        public int    PlayerId { get; set; }          // 뒤집은 사람
        public string Nickname { get; set; } = "";
        public int    FruitId  { get; set; }
        public int    Count    { get; set; }          // 과일 개수 1~5
        public string Symbol   { get; set; } = "";    // "●"
        public string Color    { get; set; } = "";    // "Red" (ConsoleColor 이름)
    }

    /// <summary>벨 결과 — 정답 · 오답 모두 이 패킷 하나로 보냅니다. 정답이면 공개된 카드가 전부 치워집니다</summary>
    public class BellResultPacket
    {
        public int    Type       { get; set; } = PacketType.BELL_RESULT;
        public int    PlayerId   { get; set; }        // 벨을 친 사람
        public string Nickname   { get; set; } = "";
        public bool   Success    { get; set; }
        public int    CardChange { get; set; }        // 그 사람의 카드 변화 (정답 +n, 오답 -n)
    }

    /// <summary>한 사람의 남은 카드 수</summary>
    public class PlayerCards
    {
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";
        public int    Count    { get; set; }
    }

    /// <summary>모든 사람의 남은 카드 수와 지금 차례 — 게임 시작 · 뒤집기 · 벨 판정 때마다 보냅니다</summary>
    public class CardCountsPacket
    {
        public int               Type         { get; set; } = PacketType.CARD_COUNTS;
        public int               TurnPlayerId { get; set; }          // 지금 차례인 사람
        public List<PlayerCards> Players      { get; set; } = new List<PlayerCards>();   // 차례 순서
    }

    /// <summary>한 사람의 최종 결과</summary>
    public class PlayerResult
    {
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";
        public int    Count    { get; set; }      // 끝났을 때 손에 든 카드 수
        public int    Rank     { get; set; }      // 장수가 같으면 공동 등수
    }

    /// <summary>게임 결과 — 대기실로 돌아가는 ROOM_STATE 바로 뒤에 보냅니다</summary>
    public class GameResultPacket
    {
        public int                Type    { get; set; } = PacketType.GAME_RESULT;
        public List<PlayerResult> Players { get; set; } = new List<PlayerResult>();   // 등수 순서
    }

    // ═══════════════════════════════════════
    // 배틀아레나 — 지금은 실행되지 않습니다
    //   SaveQueue 가 아직 참조해서 남겨 둡니다.
    //   그 파일을 할리갈리로 바꿀 때 같이 지웁니다.
    // ═══════════════════════════════════════

    public class ChatEchoPacket
    {
        public int    Type     { get; set; } = PacketType.CHAT_ECHO;
        public string Nickname { get; set; } = "";
        public string Message  { get; set; } = "";
    }
}
