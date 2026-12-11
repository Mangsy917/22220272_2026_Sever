using System.Threading.Tasks;

namespace BattleArenaServer
{
    /// <summary>
    /// 틱 루프 — 33ms 마다 한 번 돕니다
    ///
    /// 벨 대기열을 여기서 처리할 예정입니다.
    /// 받는 쪽(ClientSession)은 큐에 넣기만 하고, 판정은 틱 안에서 하나씩 꺼내서 합니다.
    /// 루프가 혼자 돌기 때문에 거의 동시에 친 벨도 순서가 확정됩니다.
    ///
    /// 아직 할 일이 없어서 실행하지 않습니다.
    /// 벨을 만들 때 GameServer.StartAsync 에서 _ = new GameLoop().RunAsync(); 로 켜면 됩니다.
    /// </summary>
    public class GameLoop
    {
        /// <summary>틱 간격 — 33ms ≈ 초당 30번</summary>
        private const int TICK_MS = 33;

        private long _tick;

        public async Task RunAsync()
        {
            while (true)
            {
                await Task.Delay(TICK_MS);
                _tick++;
            }
        }
    }
}
