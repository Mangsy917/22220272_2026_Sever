using System;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;
using MongoDB.Driver;
using MySqlConnector;

namespace BattleArenaServer
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  저장 큐 — 게임과 DB 를 떼어 놓는 곳
    ///
    ///    틱 루프(GameLoop)   판이 끝나면 결과를 큐에 "넣기만" 함   ← 기다리지 않음
    ///    SaveQueue           따로 도는 작업자가 하나씩 꺼내 저장
    ///
    ///  틱 안에서 저장을 기다리면 그동안 모든 방의 벨과 뒤집기가 멈춥니다.
    ///  DB 가 꺼져 있어도 게임은 그대로 진행되고, 결과는 DB 가 켜질 때까지 큐에서 기다립니다.
    ///
    ///  한 판의 저장 순서
    ///    1. MariaDB   matches · match_results · wins  (원본, 트랜잭션)
    ///    2. 화면      우승 횟수 갱신
    ///    3. MongoDB   match_logs 문서 하나 (보조 기록. match_id = 1번의 matches.id)
    /// ═══════════════════════════════════════════════
    /// </summary>
    public class SaveQueue
    {
        /// <summary>DB 는 켜져 있는데 저장이 실패하면 몇 번까지 다시 시도할지</summary>
        private const int MAX_TRY = 3;

        /// <summary>다시 시도하기 전에 기다리는 시간</summary>
        private const int RETRY_DELAY_MS = 3000;

        private readonly Channel<MatchRecord> _channel = Channel.CreateUnbounded<MatchRecord>();

        /// <summary>저장 요청 넣기 — await 가 없습니다. 넣고 바로 돌아갑니다</summary>
        public void Enqueue(MatchRecord match) => _channel.Writer.TryWrite(match);

        /// <summary>작업자 — 서버 시작 때 한 번 띄워 두면 계속 돕니다</summary>
        public async Task RunAsync()
        {
            await foreach (MatchRecord m in _channel.Reader.ReadAllAsync())
            {
                bool saved = false;
                long matchId = 0;
                for (int attempt = 1; !saved; attempt++)
                {
                    try
                    {
                        matchId = await MatchRepository.SaveAsync(m);
                        saved = true;

                        Console.ForegroundColor = ConsoleColor.Green;
                        Console.WriteLine($"[저장] 판 번호 {matchId} — {string.Join(" · ", m.Entries.Select(e => $"{e.Ranking}등 {e.Nickname}"))}");
                        Console.ResetColor();
                    }
                    catch (Exception ex)
                    {
                        // DB 에 연결이 안 되면 켜질 때까지 계속 기다립니다. 그 밖의 실패는 MAX_TRY 번까지만
                        bool dbDown = ex is MySqlException { IsTransient: true };

                        Console.ForegroundColor = ConsoleColor.Yellow;
                        if (!dbDown || attempt == 1)
                            Console.WriteLine($"[저장] 실패 ({attempt}번째) : {ex.Message}" +
                                              (dbDown ? " — DB 가 켜질 때까지 다시 시도합니다" : ""));
                        Console.ResetColor();

                        if (!dbDown && attempt >= MAX_TRY)
                        {
                            Console.ForegroundColor = ConsoleColor.Red;
                            Console.WriteLine("[저장 실패] 이 판은 저장하지 못했습니다.");
                            Console.ResetColor();
                            break;
                        }
                        await Task.Delay(RETRY_DELAY_MS);
                    }
                }

                // 저장 밖에서 부릅니다. 여기서 난 예외가 "저장 실패" 로 잡혀 같은 판을 두 번 저장하면 안 됩니다
                if (!saved) continue;
                GameServer.Instance.UpdateWins(m);
                await SaveLogAsync(m, matchId);
            }
        }

        /// <summary>
        /// 판 기록을 MongoDB 에 — 실패해도 MariaDB 에는 이미 저장됐으니 로그만 남기고 넘어갑니다
        /// (예외를 밖으로 내보내지 않습니다. 저장 작업자가 죽으면 그 뒤 판이 하나도 저장되지 않습니다)
        /// </summary>
        private static async Task SaveLogAsync(MatchRecord m, long matchId)
        {
            if (!MongoStore.IsConfigured) return;

            try
            {
                await MongoStore.EnsureIndexAsync();
                await MatchLogRepository.InsertAsync(MatchLog.From(m, matchId));
                Console.WriteLine($"[Mongo] 판 번호 {matchId} 기록 저장");
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                Console.WriteLine($"[Mongo] 판 번호 {matchId} 기록은 이미 있어서 넘어갑니다");
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[Mongo] 판 번호 {matchId} 기록 저장 실패 (MariaDB 에는 저장됨) : {ex.GetType().Name}");
                Console.ResetColor();
            }
        }
    }
}
