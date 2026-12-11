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
        /// <summary>벨 쿨타임 — 한 번 판정받은 사람은 이 시간 동안 다시 칠 수 없습니다 (연타 방지)</summary>
        public const int BELL_COOLDOWN_MS = 1000;

        /// <summary>정답이 나온 뒤 이 시간 안에 온 벨은 같은 카드를 보고 늦게 친 것으로 보고 무시합니다</summary>
        public const int LATE_BELL_MS = 500;

        private readonly Dictionary<int, Queue<Card>> _hands  = new Dictionary<int, Queue<Card>>();
        private readonly Dictionary<int, List<Card>>  _opened = new Dictionary<int, List<Card>>();      // 맨 뒤가 맨 위 카드
        private readonly Dictionary<int, long> _bellReadyAt   = new Dictionary<int, long>();            // 이 시각부터 벨을 칠 수 있음
        private readonly Dictionary<int, int>  _bellOk        = new Dictionary<int, int>();             // 판 기록(MongoDB)에 남깁니다
        private readonly Dictionary<int, int>  _bellFail      = new Dictionary<int, int>();
        private long _ignoreBellUntil;
        private int _turn;

        /// <summary>차례 순서 (PlayerId) — 시작할 때 섞어서 정하고, 그 뒤로는 이 순서로 돕니다</summary>
        public int[] Order { get; }

        /// <summary>인원수로 나누어떨어지지 않아 이번 판에서 뺀 카드 수</summary>
        public int Excluded { get; }

        public int CurrentPlayerId => Order[_turn];
        public int CountOf(int playerId) => _hands[playerId].Count;

        /// <summary>한 명이라도 손에 든 카드가 없으면 끝 — 뒤집어서든 오답 벌칙으로든</summary>
        public bool IsOver => _hands.Values.Any(hand => hand.Count == 0);

        public int BellOk(int playerId)   => _bellOk[playerId];
        public int BellFail(int playerId) => _bellFail[playerId];

        /// <summary>등수 — 나보다 카드가 많은 사람 수 + 1. 장수가 같으면 공동 등수 (1등, 1등, 3등)</summary>
        public int RankOf(int playerId) => 1 + _hands.Values.Count(hand => hand.Count > CountOf(playerId));

        public CardGame(IEnumerable<Card> deck, IEnumerable<int> playerIds)
        {
            Order = playerIds.ToArray();
            Random.Shared.Shuffle(Order);

            Card[] cards = deck.ToArray();      // 원본 덱은 모든 방이 같이 쓰므로 복사본을 섞습니다
            Random.Shared.Shuffle(cards);

            int each = cards.Length / Order.Length;
            for (int i = 0; i < Order.Length; i++)
            {
                _hands[Order[i]]       = new Queue<Card>(cards.Skip(i * each).Take(each));
                _opened[Order[i]]      = new List<Card>();
                _bellReadyAt[Order[i]] = 0;
                _bellOk[Order[i]]      = 0;
                _bellFail[Order[i]]    = 0;
            }
            Excluded = cards.Length - each * Order.Length;
        }

        /// <summary>맨 위 한 장을 뒤집고 차례를 넘깁니다. 자기 차례가 아니거나 카드가 없으면 null</summary>
        public Card? Flip(int playerId)
        {
            if (playerId != CurrentPlayerId || !_hands[playerId].TryDequeue(out Card? card)) return null;

            _opened[playerId].Add(card);
            _turn = (_turn + 1) % Order.Length;
            return card;
        }

        /// <summary>
        /// 벨 판정 — now 는 지금 시각(ms)
        ///
        /// 돌려주는 값은 친 사람의 카드 변화입니다.
        ///   양수      정답. 공개된 카드를 전부 가져감
        ///   음수      오답. 다른 사람에게 한 장씩 줌
        ///   null      무시 (공개된 카드가 없음 · 늦게 친 벨 · 쿨타임)
        /// </summary>
        public int? Bell(int playerId, long now)
        {
            if (_opened.Values.All(pile => pile.Count == 0)) return null;
            if (now < _ignoreBellUntil || now < _bellReadyAt[playerId]) return null;
            _bellReadyAt[playerId] = now + BELL_COOLDOWN_MS;

            Queue<Card> hand = _hands[playerId];
            int change = 0;

            bool correct = _opened.Values.Where(pile => pile.Count > 0).Select(pile => pile[^1])
                                  .GroupBy(card => card.FruitId).Any(g => g.Sum(card => card.Count) == 5);
            if (correct)
            {
                foreach (List<Card> pile in _opened.Values)
                {
                    foreach (Card card in pile) hand.Enqueue(card);
                    change += pile.Count;
                    pile.Clear();
                }
                _ignoreBellUntil = now + LATE_BELL_MS;
                _bellOk[playerId]++;
            }
            else
            {
                _bellFail[playerId]++;

                // 카드가 모자라면 다음 차례인 사람부터 있는 만큼만 줍니다
                int me = Array.IndexOf(Order, playerId);
                for (int i = 1; i < Order.Length && hand.TryDequeue(out Card? card); i++)
                {
                    _hands[Order[(me + i) % Order.Length]].Enqueue(card);
                    change--;
                }
            }

            return change;
        }
    }
}
