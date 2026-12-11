using System.Collections.Generic;
using System.Threading.Tasks;
using MySqlConnector;

namespace BattleArenaServer
{
    /// <summary>card_types · fruits 테이블을 다루는 곳</summary>
    public static class CardRepository
    {
        /// <summary>카드 종류마다 copies 장씩 만들어 덱 한 벌을 돌려줍니다 (지금 데이터로 56장)</summary>
        public static async Task<List<Card>> LoadDeckAsync()
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT f.fruit_id, c.fruit_count, f.symbol, f.color, c.copies " +
                "FROM card_types c JOIN fruits f ON f.fruit_id = c.fruit_id", conn);
            await using MySqlDataReader reader = await cmd.ExecuteReaderAsync();

            var deck = new List<Card>();
            while (await reader.ReadAsync())
            {
                var card = new Card(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3));
                for (int copies = reader.GetInt32(4); copies > 0; copies--) deck.Add(card);
            }
            return deck;
        }
    }
}
