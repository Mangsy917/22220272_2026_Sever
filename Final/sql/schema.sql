DROP DATABASE IF EXISTS halligalli;
CREATE DATABASE halligalli CHARACTER SET utf8mb4;
USE halligalli;


-- ── 1. 과일 (기준 데이터) ───────────────────────────────────
CREATE TABLE fruits (
    fruit_id    INT          AUTO_INCREMENT PRIMARY KEY,
    fruit_name  VARCHAR(10)  NOT NULL UNIQUE,
    symbol      VARCHAR(2)   NOT NULL UNIQUE,
    color       VARCHAR(10)  NOT NULL
);


-- ── 2. 카드 종류 (기준 데이터) ──────────────────────────────
CREATE TABLE card_types (
    card_type_id  INT  AUTO_INCREMENT PRIMARY KEY,
    fruit_id      INT  NOT NULL,
    fruit_count   INT  NOT NULL,
    copies        INT  NOT NULL,
    UNIQUE KEY uq_card (fruit_id, fruit_count),          -- 같은 카드 종류 중복 방지
    CONSTRAINT ck_fruit_count CHECK (fruit_count BETWEEN 1 AND 5),
    CONSTRAINT ck_copies      CHECK (copies >= 1),
    CONSTRAINT fk_card_fruit  FOREIGN KEY (fruit_id) REFERENCES fruits(fruit_id)
);


-- ── 3. 플레이어 (README 2번 아이디 유무 · 6번 우승 기록) ────
CREATE TABLE players (
    id          INT          AUTO_INCREMENT PRIMARY KEY,
    nickname    VARCHAR(20)  NOT NULL UNIQUE,
    wins        INT          NOT NULL DEFAULT 0,
    created_at  DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP
);


-- ── 4. 판 (README 6번 결과 저장) ────────────────────────────
CREATE TABLE matches (
    id            BIGINT    AUTO_INCREMENT PRIMARY KEY,
    player_count  INT       NOT NULL,
    ended_at      DATETIME  NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT ck_player_count CHECK (player_count BETWEEN 2 AND 4)
);


-- ── 4-1. 판마다 각자의 결과 (공동 1등이면 ranking 1 이 여러 줄) ──
--   판이 끝나면 matches 1줄 + match_results 인원수만큼 + 1등 players.wins + 1 을
--   한 트랜잭션으로 저장합니다. 맞는지는 sql/check.sql 로 확인합니다.
CREATE TABLE match_results (
    match_id    BIGINT  NOT NULL,
    player_id   INT     NOT NULL,
    cards_left  INT     NOT NULL,
    ranking     INT     NOT NULL,
    PRIMARY KEY (match_id, player_id),                    -- 한 판에 한 사람은 한 줄
    CONSTRAINT fk_result_match  FOREIGN KEY (match_id) REFERENCES matches(id),
    CONSTRAINT fk_result_player FOREIGN KEY (player_id) REFERENCES players(id),
    CONSTRAINT ck_result_cards CHECK (cards_left >= 0),
    CONSTRAINT ck_result_rank  CHECK (ranking BETWEEN 1 AND 4)
);


-- ── 5. 기준 데이터 ─────────────────────────────────────────
INSERT INTO fruits (fruit_name, symbol, color) VALUES
    ('딸기',   '●', 'Red'),
    ('바나나', '■', 'Yellow'),
    ('라임',   '▲', 'Green'),
    ('자두',   '★', 'Cyan');

--   과일 하나당 : 1개 5장, 2개 3장, 3개 3장, 4개 2장, 5개 1장 = 14장
INSERT INTO card_types (fruit_id, fruit_count, copies) VALUES
    (1,1,5),(1,2,3),(1,3,3),(1,4,2),(1,5,1),    -- 딸기
    (2,1,5),(2,2,3),(2,3,3),(2,4,2),(2,5,1),    -- 바나나
    (3,1,5),(3,2,3),(3,3,3),(3,4,2),(3,5,1),    -- 라임
    (4,1,5),(4,2,3),(4,3,3),(4,4,2),(4,5,1);    -- 자두


-- ── 6. 샘플 플레이어 (wins 는 0 → 판 수 = wins 합계 검산이 맞게) ──
INSERT INTO players (nickname) VALUES ('A'), ('B'), ('C'), ('D'), ('E');


-- ── 7. 게임 서버 전용 계정 ─────────────────────────────────
DROP USER IF EXISTS 'hg_server'@'localhost';
CREATE USER 'hg_server'@'localhost' IDENTIFIED BY 'hg-server-2026';
GRANT SELECT, INSERT, UPDATE ON halligalli.* TO 'hg_server'@'localhost';


-- ── 8. 확인 ────────────────────────────────────────────────
SELECT SUM(copies) AS total_cards FROM card_types;                -- 56

SELECT f.fruit_name, f.symbol, f.color, SUM(c.copies) AS cards
  FROM card_types c JOIN fruits f USING (fruit_id)
 GROUP BY f.fruit_id, f.fruit_name, f.symbol, f.color
 ORDER BY f.fruit_id;                                              -- 과일마다 14

SHOW GRANTS FOR 'hg_server'@'localhost';
