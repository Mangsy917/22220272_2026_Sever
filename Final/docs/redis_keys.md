# Redis 키 설계

| 키 | 자료구조 | 내용 | 사용 시점 |
| --- | --- | --- | --- |
| hg:online | Set | 접속 중인 아이디 | 로그인 SISMEMBER → SADD, 접속 끊김 SREM, 서버 시작 DEL |
| hg:rank:wins (선택) | Sorted Set | 아이디 → 우승 횟수 | 판 끝 ZINCRBY (원본은 MySQL players.wins) |