using System;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace BattleArenaServer
{
    /// <summary>
    /// MongoDB 연결 — 판 기록(match_logs) 전용
    ///
    /// 판 결과의 원본은 MariaDB 이고, 여기는 보조 기록입니다.
    /// 그래서 MongoDB 가 꺼져 있어도 서버는 뜨고, 게임과 MariaDB 저장은 그대로 됩니다.
    /// MongoClient 는 꺼졌던 서버가 켜지면 알아서 다시 붙습니다.
    /// </summary>
    public static class MongoStore
    {
        public const string DB_NAME   = "halligalli";
        public const string LOGS_NAME = "match_logs";

        private static IMongoDatabase? _db;
        private static bool _indexReady;

        /// <summary>dbsettings.json 에 주소가 있어서 연결을 시도하는가 (지금 켜져 있는지는 아님)</summary>
        public static bool IsConfigured => _db != null;

        public static IMongoCollection<MatchLog> Logs => _db!.GetCollection<MatchLog>(LOGS_NAME);

        /// <summary>서버 시작 때 — 실패해도 클라이언트는 남겨 두어, 나중에 켜지면 그때부터 기록합니다</summary>
        public static async Task ConnectAsync()
        {
            if (Db.MongoConfig.Length == 0)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("[Mongo] dbsettings.json 에 \"Mongo\" 항목이 없습니다. 판 기록 없이 시작합니다.");
                Console.ResetColor();
                return;
            }

            // serverSelectionTimeoutMS(주소에 적음) 동안 못 찾으면 TimeoutException
            _db = new MongoClient(Db.MongoConfig).GetDatabase(DB_NAME);
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await _db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));
                await EnsureIndexAsync();

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[Mongo] 연결 성공 — {DB_NAME}.{LOGS_NAME} 판 기록 {await MatchLogRepository.CountAsync()}개 ({sw.ElapsedMilliseconds}ms)");
                Console.ResetColor();
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[Mongo] 연결 실패 — {ex.GetType().Name}. (Windows : 서비스 MongoDB 확인)");
                Console.WriteLine("        게임과 MariaDB 저장은 그대로 됩니다. MongoDB 가 켜지면 그 뒤 판부터 기록합니다.");
                Console.ResetColor();
            }
        }

        /// <summary>match_id 유일 인덱스 — 서버 시작 때 꺼져 있었으면 첫 저장 때 만듭니다</summary>
        public static async Task EnsureIndexAsync()
        {
            if (_indexReady) return;
            await MatchLogRepository.CreateIndexesAsync();
            _indexReady = true;
        }
    }
}
