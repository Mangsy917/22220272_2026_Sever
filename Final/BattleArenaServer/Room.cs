using System.Collections.Generic;

namespace BattleArenaServer
{
    /// <summary>
    /// 방 하나 — GameServer 의 _roomLock 안에서만 읽고 씁니다
    ///
    /// Players 는 들어온 순서입니다. 맨 앞 사람이 방장이라서,
    /// 방장이 나가면 그다음으로 들어온 사람이 저절로 방장이 됩니다.
    /// </summary>
    public class Room
    {
        public const int MIN_PLAYERS = 2;
        public const int MAX_PLAYERS = 4;

        public int  Id      { get; }
        public bool Started => Game != null;

        /// <summary>진행 중인 게임 (대기실이면 null)</summary>
        public CardGame? Game { get; set; }

        public List<ClientSession> Players { get; } = new List<ClientSession>();

        public ClientSession Host => Players[0];

        public Room(int id) { Id = id; }
    }
}
