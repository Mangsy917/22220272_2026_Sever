using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace BattleArenaServer
{
    /// <summary>
    /// 접속 중인 아이디 — 중복 로그인 확인 (Redis Set hg:online)
    ///
    ///   로그인              SISMEMBER → 있으면 거절, 없으면 SADD
    ///   로그아웃 · 접속 끊김   SREM
    ///   서버 시작           DEL
    ///
    /// Redis 가 꺼져 있으면 서버 메모리 목록으로 확인합니다.
    /// Redis 는 언제든 꺼질 수 있어서 메모리 목록은 항상 같이 적어 둡니다.
    /// </summary>
    public static class OnlineUsers
    {
        private const string KEY = "hg:online";

        // SISMEMBER 와 SADD 사이에 다른 로그인이 끼어들면 둘 다 통과하므로 한 번에 하나씩만 처리합니다
        private static readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private static readonly HashSet<string> _memory = new HashSet<string>();

        /// <summary>
        /// hg:online 을 지우고 지금 접속자로 다시 채웁니다
        ///
        ///   서버 시작        접속자가 없으니 DEL 만 하는 것과 같습니다
        ///   Redis 재연결     끊긴 동안의 로그인 · 로그아웃을 반영합니다
        /// </summary>
        public static async Task SyncAsync(string why)
        {
            await _gate.WaitAsync();
            try
            {
                IDatabase db = RedisCache.Db0;
                await db.KeyDeleteAsync(KEY);
                if (_memory.Count > 0)
                    await db.SetAddAsync(KEY, _memory.Select(n => (RedisValue)n).ToArray());

                Console.WriteLine($"[Redis] {KEY} 정리 — 접속 중 {_memory.Count}명 ({why})");
            }
            catch (Exception ex) { LogFailure(ex); }
            finally { _gate.Release(); }
        }

        /// <summary>로그인 — 이미 접속 중이면 false</summary>
        public static async Task<bool> TryEnterAsync(string nickname)
        {
            await _gate.WaitAsync();
            try
            {
                try
                {
                    if (RedisCache.IsAvailable && await RedisCache.Db0.SetContainsAsync(KEY, nickname))
                        return false;
                }
                catch (Exception ex) { LogFailure(ex); }

                if (!_memory.Add(nickname)) return false;

                try
                {
                    if (RedisCache.IsAvailable) await RedisCache.Db0.SetAddAsync(KEY, nickname);
                }
                catch (Exception ex) { LogFailure(ex); }

                return true;
            }
            finally { _gate.Release(); }
        }

        /// <summary>로그아웃 · 접속 끊김</summary>
        public static async Task LeaveAsync(string nickname)
        {
            await _gate.WaitAsync();
            try
            {
                _memory.Remove(nickname);

                // shortcut: 연결은 살아 있는데 SREM 만 시간 초과되면 아이디가 남습니다.
                //           Redis 재연결이나 서버 재시작 때 풀립니다. 자주 생기면 재시도를 넣으세요.
                if (RedisCache.IsAvailable) await RedisCache.Db0.SetRemoveAsync(KEY, nickname);
            }
            catch (Exception ex) { LogFailure(ex); }
            finally { _gate.Release(); }
        }

        private static void LogFailure(Exception ex)
            => Console.WriteLine($"[Redis] {KEY} 처리 실패 — 서버 메모리로 확인합니다 : {ex.GetType().Name}");
    }
}
