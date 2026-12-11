using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MySqlConnector;

namespace BattleArenaServer
{
    /// <summary>판 결과 중 한 사람 몫 (match_results 한 줄)</summary>
    public class MatchEntry
    {
        public int    PlayerId  { get; set; }   // ★ DB 의 players.id (접속 번호 PlayerId 가 아님)
        public string Nickname  { get; set; } = "";
        public int    CardsLeft { get; set; }
        public int    Ranking   { get; set; }   // 공동 1등이면 모두 1
        public int    BellOk    { get; set; }   // 벨 정답 횟수 — MongoDB 판 기록에만 넣습니다
        public int    BellFail  { get; set; }

        /// <summary>저장한 뒤의 우승 횟수 — SaveAsync 가 채웁니다</summary>
        public int    Wins      { get; set; }
    }

    /// <summary>판 하나 (matches 한 줄 + match_results 인원수만큼)</summary>
    public class MatchRecord
    {
        public DateTime         EndedAt { get; set; }
        public List<MatchEntry> Entries { get; set; } = new List<MatchEntry>();
    }

    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  판 결과 저장
    ///
    ///    ① INSERT INTO matches ...          새 판 번호를 받는다
    ///    ② INSERT INTO match_results ...    인원수만큼
    ///    ③ UPDATE players SET wins + 1      1등인 사람 모두 (공동 1등 포함)
    ///
    ///  ②나 ③에서 실패하면 ①만 남은 "반쪽 판" 이 생기고 판 수와 우승 횟수가 어긋납니다.
    ///  그래서 셋을 트랜잭션 하나로 묶습니다. 전부 되거나, 전부 안 되거나.
    ///  (맞는지는 sql/check.sql 로 확인합니다)
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class MatchRepository
    {
        /// <summary>판 하나를 저장하고 새 판 번호(matches.id)를 돌려줍니다</summary>
        public static async Task<long> SaveAsync(MatchRecord match)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using MySqlTransaction tx = await conn.BeginTransactionAsync();

            try
            {
                // ① 판
                await using var insertMatch = new MySqlCommand(
                    "INSERT INTO matches (player_count, ended_at) VALUES (@n, @end)", conn, tx);
                insertMatch.Parameters.AddWithValue("@n",   match.Entries.Count);
                insertMatch.Parameters.AddWithValue("@end", match.EndedAt);
                await insertMatch.ExecuteNonQueryAsync();

                long matchId = insertMatch.LastInsertedId;

                foreach (MatchEntry e in match.Entries)
                {
                    // ② 결과 한 줄
                    await using var insertResult = new MySqlCommand(
                        "INSERT INTO match_results (match_id, player_id, cards_left, ranking) " +
                        "VALUES (@m, @p, @c, @r)", conn, tx);
                    insertResult.Parameters.AddWithValue("@m", matchId);
                    insertResult.Parameters.AddWithValue("@p", e.PlayerId);
                    insertResult.Parameters.AddWithValue("@c", e.CardsLeft);
                    insertResult.Parameters.AddWithValue("@r", e.Ranking);
                    await insertResult.ExecuteNonQueryAsync();

                    // ③ 우승
                    if (e.Ranking == 1)
                    {
                        await using var addWin = new MySqlCommand(
                            "UPDATE players SET wins = wins + 1 WHERE id = @p", conn, tx);
                        addWin.Parameters.AddWithValue("@p", e.PlayerId);
                        await addWin.ExecuteNonQueryAsync();
                    }

                    // 화면에 보여줄 우승 횟수는 DB 값을 그대로 씁니다
                    await using var readWins = new MySqlCommand("SELECT wins FROM players WHERE id = @p", conn, tx);
                    readWins.Parameters.AddWithValue("@p", e.PlayerId);
                    e.Wins = Convert.ToInt32(await readWins.ExecuteScalarAsync());
                }

                await tx.CommitAsync();
                return matchId;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;      // 저장 큐에 실패를 알립니다
            }
        }
    }
}
