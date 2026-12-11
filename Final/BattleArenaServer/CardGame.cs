using System;
using System.Collections.Generic;
using System.Linq;

namespace BattleArenaServer
{
    /// <summary>카드 한 장 — 값은 전부 DB(card_types · fruits)에서 옵니다</summary>
    public record Card(int FruitId, int Count, string Symbol, string Color);

    /// <summary>
    /// 게임 한 판의 카드와 차례 — GameServer 의 _roomLock 안에서만 읽고 씁니다
    ///
    /// 손에 든 카드는 이 안에만 있습니다.
    /// 클라이언트에게는 뒤집은 카드와 남은 장수만 보냅니다.
    /// </summary>
    public class CardGame
    {
        private readonly Dictionary<int, Queue<Card>> _hands = new Dictionary<int, Queue<Card>>();
        private int _turn;

        /// <summary>차례 순서 (PlayerId) — 시작할 때 섞어서 정하고, 그 뒤로는 이 순서로 돕니다</summary>
        public int[] Order { get; }

        /// <summary>인원수로 나누어떨어지지 않아 이번 판에서 뺀 카드 수</summary>
        public int Excluded { get; }

        public int CurrentPlayerId => Order[_turn];
        public int CountOf(int playerId) => _hands[playerId].Count;

        public CardGame(IEnumerable<Card> deck, IEnumerable<int> playerIds)
        {
            Order = playerIds.ToArray();
            Random.Shared.Shuffle(Order);

            Card[] cards = deck.ToArray();      // 원본 덱은 모든 방이 같이 쓰므로 복사본을 섞습니다
            Random.Shared.Shuffle(cards);

            int each = cards.Length / Order.Length;
            for (int i = 0; i < Order.Length; i++)
                _hands[Order[i]] = new Queue<Card>(cards.Skip(i * each).Take(each));
            Excluded = cards.Length - each * Order.Length;
        }

        /// <summary>맨 위 한 장을 뒤집고 차례를 넘깁니다. 자기 차례가 아니거나 카드가 없으면 null</summary>
        public Card? Flip(int playerId)
        {
            if (playerId != CurrentPlayerId || !_hands[playerId].TryDequeue(out Card? card)) return null;

            _turn = (_turn + 1) % Order.Length;
            return card;
        }
    }
}
