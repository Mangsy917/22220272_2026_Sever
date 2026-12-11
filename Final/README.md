# 3조 팀원
임효영
오현석
맹성열

# 게임 개요
할리갈리
장르 : 보드게임
인원 : 2~4인
시간 : 제한 없음

# 게임 규칙
1. 랜덤 도형, 랜덤 숫자 구현
2. 1명이라도 보유 카드가 0이 되면 게임 종료
3. 종료 기준 카드를 가장 많이 보유한 사람이 승리

# 서버 작동 방식
1. 클라이언트의 서버 접속
2. 아이디 입력 => 아이디 유무 & 중복 로그인 확인
3. 입장 시 2명 이상 시 게임 시작 / 4명 접속 시 다른 접속 차단
4. 게임 진행
5. 한명이라도 보유 카드가 0이 되면 게임 종료 / 보유 카드 수로 1위 산정 후 브로드 캐스트로 1등 아이디 출력
6. 서버에 우승자 아이디 결과 저장  

# 기믹 구현 리스트
1.
2.  

# 구현 패킷 목록
TCP 7777 · 패킷 하나 = [길이 4바이트][UTF-8 JSON] · JSON 의 `Type` 칸으로 종류를 구분합니다.
정의는 `HalliGalliServer/Packets.cs` 한 곳에 있고, TestClient 도 같은 파일을 씁니다.

### 클라이언트 → 서버 (C2S)
누가 보냈는지는 서버가 연결로 알기 때문에, 대부분 "눌렀다"만 보냅니다.

| Type | 이름 | 내용 | 보내는 때 |
| --- | --- | --- | --- |
| 1 | LOGIN | Nickname | 로그인 화면에서 아이디 입력 |
| 3 | READY | (없음) | 방에서 R — 방장이면 게임 시작, 아니면 준비 / 준비 취소 |
| 4 | FLIP | (없음) | 게임 중 Space — 내 차례일 때만 카드 뒤집기 |
| 5 | BELL | (없음) | 게임 중 Enter — 언제든 칠 수 있고, 판정은 서버가 합니다 |
| 6 | ROOM_CREATE | (없음) | 로비에서 C — 방 만들기 |
| 7 | ROOM_JOIN | RoomId | 로비에서 Enter — 고른 방 들어가기 |
| 8 | ROOM_LEAVE | (없음) | 방에서 Z — 방 나가기 (게임 중에는 거절) |
| 9 | LOGOUT | (없음) | 로비에서 L — 로그아웃 (연결은 유지) |

### 서버 → 클라이언트 (S2C)

| Type | 이름 | 내용 | 보내는 때 |
| --- | --- | --- | --- |
| 50 | LOGIN_RESULT | Success, PlayerId, Message | 로그인 결과 (실패하면 Message 에 이유 · 성공하면 인사말과 우승 횟수) |
| 51 | SYSTEM_MESSAGE | Text | 입장 · 퇴장 · 준비 · 게임 시작 · 거절 이유 같은 안내 |
| 52 | CARD_OPEN | PlayerId, Count, Symbol, Color | 누군가 카드를 뒤집었을 때 — 과일 개수와 기호 · 색 (DB fruits 값) |
| 53 | BELL_RESULT | PlayerId, Nickname, Success, CardChange | 벨 판정 — 정답이면 +가져간 장수, 오답이면 -나눠 준 장수 |
| 54 | CARD_COUNTS | TurnPlayerId, Players[ PlayerId, Nickname, Count ] | 게임 시작 · 뒤집기 · 벨 판정 때마다 — 지금 차례와 각자 남은 카드 (차례 순서) |
| 55 | GAME_RESULT | Players[ PlayerId, Nickname, Count, Rank ] | 누군가 카드가 0장이 되어 게임이 끝났을 때 — 등수 순서, 장수가 같으면 공동 등수 |
| 56 | ROOM_LIST | Rooms[ RoomId, HostNickname, PlayerCount, MaxPlayers, Started ] | 로비에 있는 사람에게, 방 목록이 바뀔 때마다 |
| 57 | ROOM_STATE | RoomId, MaxPlayers, Started, Players[ PlayerId, Nickname, IsHost, IsReady, Wins ] | 방 안의 사람에게, 입장 · 퇴장 · 준비 · 시작 · 종료 때마다 (Wins = 우승 횟수) |
| 58 | LOGOUT_RESULT | (없음) | 로그아웃 완료 — 클라이언트는 로그인 화면으로 |

# 다이어그램 추가
<img width="1136" height="558" alt="GameDB" src="https://github.com/user-attachments/assets/17f7d74b-c25a-4e7f-9f9c-cac4be199109" />
