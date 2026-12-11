using System.Threading.Tasks;
using MongoDB.Driver;

namespace BattleArenaServer
{
    /// <summary>
    /// match_logs 컬렉션을 다루는 곳
    ///
    /// 칸 이름은 문자열로 쓰지 않고 C# 속성(x => x.MatchId)으로 씁니다.
    /// 문자열은 칸 이름을 틀려도 컴파일이 되고, 조용히 아무것도 못 찾습니다.
    /// </summary>
    public static class MatchLogRepository
    {
        /// <summary>판 기록 하나 저장 — 같은 match_id 가 이미 있으면 MongoWriteException (DuplicateKey)</summary>
        public static Task InsertAsync(MatchLog log) => MongoStore.Logs.InsertOneAsync(log);

        public static Task<long> CountAsync() => MongoStore.Logs.CountDocumentsAsync(FilterDefinition<MatchLog>.Empty);

        /// <summary>match_id 가 두 번 들어가지 않게 — 이미 있으면 그대로 둡니다</summary>
        public static Task CreateIndexesAsync() => MongoStore.Logs.Indexes.CreateOneAsync(
            new CreateIndexModel<MatchLog>(Builders<MatchLog>.IndexKeys.Ascending(x => x.MatchId),
                                           new CreateIndexOptions { Unique = true, Name = "uq_match_id" }));
    }
}
