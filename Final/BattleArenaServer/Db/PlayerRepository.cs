using System;
using System.Threading.Tasks;
using MySqlConnector;

namespace BattleArenaServer
{
    /// <summary>
    /// players 테이블의 한 줄
    ///
    /// ★ 테이블 한 줄 = C# 객체 하나
    ///   칸 이름 wins → 속성 이름 Wins
    /// </summary>
    public class PlayerRecord
    {
        public int    Id          { get; set; }
        public string Nickname    { get; set; } = "";
        public int    Wins        { get; set; }
    }

    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  players 테이블을 다루는 곳
    ///
    ///  "Repository(저장소)" 는 SQL 을 한곳에 모아 두는 클래스입니다.
    ///  게임 코드(ClientSession, GameLoop)에는 SQL 이 한 줄도 없고,
    ///  여기 있는 함수만 부릅니다.
    ///
    ///    ClientSession      PlayerRepository.FindByNicknameAsync("A")
    ///                                  ↓
    ///    PlayerRepository   SELECT
    ///                                  ↓
    ///    MySQL
    ///
    ///  SQL 을 고칠 일이 생기면 이 파일만 보면 됩니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class PlayerRepository
    {
        /// <summary>
        /// 교수님 시연용 스위치 (학생 자료에는 없습니다)
        ///
        /// true 면 닉네임을 SQL 에 문자열로 붙입니다. ← 일부러 만든 구멍
        /// 실행할 때 --unsafesql 을 붙이면 켜집니다.
        /// 예제 G 7번(SQL 인젝션)이 뚫리는 걸 보여줄 때 씁니다.
        /// </summary>
        public static bool UnsafeSql = false;

        // ═══════════════════════════════════════
        // 닉네임으로 찾기 — 없으면 null (등록된 아이디만 로그인할 수 있습니다)
        //
        //   SQL   SELECT id, nickname, wins
        //         FROM players WHERE nickname = @nick
        //
        //   예제 I 5번과 같은 모양입니다.
        // ═══════════════════════════════════════
        public static async Task<PlayerRecord?> FindByNicknameAsync(string nickname)
        {
            // ═══════════════════════════════════════
            // [8주차 TODO 2 · 완성] SELECT 한 줄 → PlayerRecord
            //
            //   1. 연결 열기             await using var conn = await Db.OpenAsync();
            //   2. SQL 담기              @nick 빈칸을 쓰세요 (따옴표 없이)
            //   3. 빈칸 채우기           cmd.Parameters.AddWithValue("@nick", nickname);
            //   4. ExecuteReaderAsync() → ReadAsync() 가 false 면 return null
            //   5. reader.GetInt32(0), GetString(1) ... 로 PlayerRecord 를 만들어 돌려주기
            //
            //   ★ "... WHERE nickname = '" + nickname + "'" 처럼 붙이면 안 됩니다
            //     예제 G 7번이 그 구멍을 공격합니다.
            // ═══════════════════════════════════════
            await using MySqlConnection conn = await Db.OpenAsync();

            MySqlCommand cmd;
            if (UnsafeSql)
            {
                // ✗ 시연용 구멍 : 사용자가 보낸 글자가 SQL 의 일부가 됩니다
                cmd = new MySqlCommand(
                    "SELECT id, nickname, wins " +
                    "FROM players WHERE nickname = '" + nickname + "'", conn);
            }
            else
            {
                // ✓ 파라미터 : 사용자가 보낸 글자는 끝까지 "값" 입니다
                cmd = new MySqlCommand(
                    "SELECT id, nickname, wins " +
                    "FROM players WHERE nickname = @nick", conn);
                cmd.Parameters.AddWithValue("@nick", nickname);
            }

            await using (cmd)
            {
                await using MySqlDataReader reader = await cmd.ExecuteReaderAsync();

                if (!await reader.ReadAsync())
                    return null;

                return new PlayerRecord
                {
                    Id          = reader.GetInt32(0),     // id           INT
                    Nickname    = reader.GetString(1),    // nickname     VARCHAR(20)
                    Wins        = reader.GetInt32(2),     // wins         INT
                };
            }
        }
    }
}
