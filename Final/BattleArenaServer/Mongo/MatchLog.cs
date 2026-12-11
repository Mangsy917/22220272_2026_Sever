using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace BattleArenaServer
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  판 기록 문서 — match_logs 에 판 하나당 문서 하나
    ///
    ///  {
    ///    "_id"      : ObjectId("…"),                 ← MongoDB 가 붙이는 번호
    ///    "match_id" : 7,                              ← MariaDB matches.id 와 같은 번호 (두 DB 를 잇는 고리)
    ///    "ended_at" : ISODate("2026-12-12T05:30:00Z"), ← UTC
    ///    "players"  : [ { "nickname": "A", "cards_left": 13, "ranking": 1, "bell_ok": 2, "bell_fail": 1 }, … ]
    ///  }
    ///
    ///  인원수(2~4)에 따라 players 길이가 달라서, 표로 나누지 않고 문서 하나에 통째로 담습니다.
    ///
    ///  [BsonIgnoreExtraElements] : 문서에 C# 에 없는 칸이 있어도 에러 없이 무시합니다
    ///                              (나중에 칸을 더하거나 손으로 넣은 문서가 있어도 읽힘)
    /// ═══════════════════════════════════════════════
    /// </summary>
    [BsonIgnoreExtraElements]
    public class MatchLog
    {
        [BsonId]                  public ObjectId        Id      { get; set; }
        [BsonElement("match_id")] public long            MatchId { get; set; }

        [BsonElement("ended_at"), BsonDateTimeOptions(Kind = DateTimeKind.Utc)]
        public DateTime EndedAt { get; set; }

        [BsonElement("players")]  public List<LogPlayer> Players { get; set; } = new List<LogPlayer>();

        /// <summary>저장 큐의 판 결과 + MariaDB 판 번호 → 문서</summary>
        public static MatchLog From(MatchRecord m, long matchId) => new MatchLog
        {
            MatchId = matchId,
            EndedAt = m.EndedAt.ToUniversalTime(),
            Players = m.Entries.Select(e => new LogPlayer
            {
                Nickname  = e.Nickname,
                CardsLeft = e.CardsLeft,
                Ranking   = e.Ranking,
                BellOk    = e.BellOk,
                BellFail  = e.BellFail,
            }).ToList(),
        };
    }

    [BsonIgnoreExtraElements]
    public class LogPlayer
    {
        [BsonElement("nickname")]   public string Nickname  { get; set; } = "";
        [BsonElement("cards_left")] public int    CardsLeft { get; set; }
        [BsonElement("ranking")]    public int    Ranking   { get; set; }
        [BsonElement("bell_ok")]    public int    BellOk    { get; set; }
        [BsonElement("bell_fail")]  public int    BellFail  { get; set; }
    }
}
