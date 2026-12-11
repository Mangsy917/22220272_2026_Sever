-- ══════════════════════════════════════════════════════════════
--  할리갈리 판 결과 검산
--
--  공동 1등은 모두 우승이라, 판 수와 우승 횟수 합계는 같지 않을 수 있습니다.
--  대신 "우승 횟수 = match_results 의 1등 기록 수" 가 늘 맞아야 합니다.
--
--  2 · 3 · 4번은 결과가 한 줄도 없어야 정상입니다.
-- ══════════════════════════════════════════════════════════════
USE halligalli;


-- ── 1. 전체 요약 ───────────────────────────────────────────
--   우승 합계 = 1등 기록 수,  우승 합계 >= 판 수 (공동 1등이 있으면 더 큼)
SELECT (SELECT COUNT(*)  FROM matches)                       AS 판_수,
       (SELECT SUM(wins) FROM players)                       AS 우승_합계,
       (SELECT COUNT(*)  FROM match_results WHERE ranking = 1) AS 1등_기록_수;


-- ── 2. 우승 횟수가 1등 기록과 다른 플레이어 ───────────────
SELECT p.nickname, p.wins, COUNT(r.match_id) AS 1등_기록
  FROM players p
  LEFT JOIN match_results r ON r.player_id = p.id AND r.ranking = 1
 GROUP BY p.id, p.nickname, p.wins
HAVING p.wins <> COUNT(r.match_id);


-- ── 3. 참가 인원과 결과 줄 수가 다른 판 (반쪽만 저장된 판) ──
SELECT m.id, m.player_count, COUNT(r.player_id) AS 결과_줄_수
  FROM matches m
  LEFT JOIN match_results r ON r.match_id = m.id
 GROUP BY m.id, m.player_count
HAVING m.player_count <> COUNT(r.player_id);


-- ── 4. 1등이 없는 판 ───────────────────────────────────────
SELECT m.id
  FROM matches m
 WHERE NOT EXISTS (SELECT 1 FROM match_results r WHERE r.match_id = m.id AND r.ranking = 1);


-- ── 5. 플레이어별 기록 (참고) ──────────────────────────────
SELECT p.nickname,
       COUNT(r.match_id)                              AS 판_수,
       p.wins                                         AS 우승,
       SUM(CASE WHEN r.ranking = 1 THEN 1 ELSE 0 END) AS 1등_기록
  FROM players p
  LEFT JOIN match_results r ON r.player_id = p.id
 GROUP BY p.id, p.nickname, p.wins
 ORDER BY p.wins DESC, p.id;
