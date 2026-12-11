using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace BattleArenaServer
{
    /// <summary>
    /// 틱 루프 — 33ms 마다 대기열에 쌓인 벨과 뒤집기를 도착한 순서대로 처리합니다
    ///
    /// 받는 쪽(ClientSession)은 큐에 넣기만 하고, 판정은 전부 여기서 하나씩 합니다.
    /// 루프가 혼자 돌기 때문에 거의 동시에 친 벨도 먼저 도착한 사람이 확정됩니다.
    ///
    /// 뒤집기도 같은 큐를 씁니다. 뒤집기만 바로 처리하면, 벨이 먼저 도착했는데도
    /// 틱을 기다리는 사이에 카드가 바뀌어 오답이 될 수 있습니다.
    /// </summary>
    public class GameLoop
    {
        /// <summary>틱 간격 — 33ms ≈ 초당 30번</summary>
        private const int TICK_MS = 33;

        private readonly ConcurrentQueue<(ClientSession who, int type, long arrivedAt)> _inputs = new();

        /// <summary>type 은 PacketType.FLIP 또는 PacketType.BELL, arrivedAt 은 패킷을 받은 시각</summary>
        public void Enqueue(ClientSession who, int type, long arrivedAt) => _inputs.Enqueue((who, type, arrivedAt));

        public async Task RunAsync()
        {
            var batch = new List<(ClientSession who, int type, long arrivedAt)>();
            while (true)
            {
                await Task.Delay(TICK_MS);

                // 사람마다 받는 쓰레드가 달라서 큐에 들어온 순서는 도착 순서와 조금 다를 수 있습니다
                batch.Clear();
                while (_inputs.TryDequeue(out var one)) batch.Add(one);

                foreach (var input in batch.OrderBy(x => x.arrivedAt))
                {
                    try
                    {
                        if (input.type == PacketType.BELL) GameServer.Instance.Bell(input.who);
                        else                               GameServer.Instance.Flip(input.who);
                    }
                    catch (Exception ex)
                    {
                        // 여기서 예외가 새면 루프가 조용히 죽어서 모든 방의 게임이 멈춥니다
                        Console.WriteLine($"[게임] 처리 실패 : {ex}");
                    }
                }
            }
        }
    }
}
