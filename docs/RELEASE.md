# lens v0.4.0 릴리스 노트

## 자체 치유 · 지능형 추이 분석 · Ambient Context Hub · 공유 레시피

v0.4.0은 순수 `.NET 10 WPF + C# + TypeScript(web/)` 아키텍처와 신규 NuGet 의존성 0개 원칙을 유지하면서, 기존 v0.1~v0.3 데이터베이스(SQLite v1→v5)를 무손실로 승계하는 대규모 기능 업그레이드입니다.

### PR 1 — 읽기 전용 보안 강화 · 자체 치유 앵커 · XHR 자동 승격 · RSSHub (`#182`)
- **백그라운드 변경 요청 전면 차단**: `RenderSurface`의 HTTP `405` 비-GET 차단 필터를 `Document`에서 `All`로 확장해 Service Worker·Fetch·Beacon 변이를 원천 차단합니다.
- **SQLite v2→v3 (`healing_proposals`) & 자체 치유 시맨틱 앵커**: `Anchor.Semantic` 지문과 유일성 검증 기반 후보 추출(`fingerprint()`, `extractCandidates()`, 인접 형제 텍스트 비수집)을 추가했습니다. 연속 2회 이상 표적 탐색 실패 시 규칙 및 옵트인 루프백 로컬 AI(Ollama / Foundry Local, `IPAddress.IsLoopback` 강제)가 후보를 제안하며, **사용자의 1클릭 승인 전까지 기존 값과 앵커를 절대 변경하지 않습니다**.
- **XHR/Fetch 자동 승격**: 대화형 `BrowserWindow`의 `GET` JSON 응답(민감 헤더/쿼리 즉시 제외, ≤512KB)을 역매칭하고 무인증 `FeedFetcher`로 재검증해 브라우저 0개 초경량 JSON 위젯으로 1클릭 전환을 제안합니다.
- **RSSHub 레시피 & 조건부 `ETag`/`304` GET**: 내장 RSSHub 템플릿 6종(정규식 파라미터 검증, 경로 순회 차단)과 인메모리 `If-None-Match`/`If-Modified-Since` `304` 빠른 경로를 추가했습니다.

### PR 2 — 이상 탐지 · 예측 · 순수 AST 수식 위젯 · 시맨틱 알림 (`#183`)
- **SQLite v3→v4 (`widget_deps`, `push_tokens`)**: 수식 의존 그래프와 Push 토큰 해시 저장소를 추가했습니다.
- **90일 시계열 이상 탐지 & 임계치 도달 예측(`AnomalyEngine`)**: 비균일 시간 감쇠 EWMA 밴드, 요일·시간대 계절성 Robust MAD Z-Score, 선형 OLS 추세 도달 예측(ETA, $R^2 \ge 0.65$)을 `TrendWindow`에 시각화하고 `AlertType.Anomaly`를 지원합니다.
- **순수 AST 파생/수식 위젯(`Formula`)**: 스크립트 엔진 없이 사칙연산·비교·`w()`·`delta()`·`min`/`max`/`avg`/`sum`/`abs`/`round`/`clamp`를 평가하며, Kahn 위상 정렬로 순환 참조를 거부하고 90일 추이·이상 탐지·알림을 자동 상속합니다.
- **로컬 시맨틱 알림 & 1줄 한국어 요약**: 랜덤 12바이트 hex `nonce` `<untrusted_data>` 격리, 도구 권한 0개, 엄격 JSON 스키마(`matched`, `summary`, `confidence`), URL·마크다운 링크 정제(≤140자)로 실제 변화(`changed == true`) 시에만 동작합니다.

### PR 3 — Ambient Context Hub & `ici` 픽셀 정밀 비교 (`#184`)
- **읽기 전용 옵트인 MCP (`Lens.Native.exe --mcp`)**: `Widget.ExposeToMcp` 기본값 **`false`**, SID DACL + DPAPI `mcp.token` 인증 Named Pipe 브리지로 `lens://widgets`, `latest`, `trend`, `changes`, 구독 및 읽기 전용 도구 2종(`lens_query_widgets`, `lens_get_summary`)을 제공합니다.
- **다중 알림 채널(`NotificationDispatcher`)**: `ntfy`, Discord/Slack/Telegram Webhook, GenericWebhook, Apprise 호환 URL 파서(`ntfy://`, `discord://`, `slack://`, `tgram://`, `gotify://`)를 비동기 워커와 SSRF 차단으로 지원하며 기본값으로 본문 값 전송을 생략합니다.
- **로컬 Push 센서 API(`PushIngressServer`)**: SID-DACL Named Pipe 및 선택적 루프백 HTTP `POST /v1/push`에 위젯별 256비트 CSPRNG 토큰(SHA-256 해시 저장), 64KB 상한, 6회/분 레이트 리밋, 신호 대기 초과 감지를 제공합니다.
- **`lens` → `ici` 픽셀 정밀 비교**: 변경 기록의 영역 비교 카드에서 표준 ICI2 CLI(`<prev.png> <curr.png> --inspect --intent=compare --diff --auto-align --tol=8`)로 `ici.exe`를 즉시 실행합니다.

### PR 4 — W3C WebMCP · 90일 시각 타임랩스 · 주의도 정렬 · `.lensrecipe.json`
- **SQLite v4→v5 (`timelapse_frames`) & 90일 시각 스크러버**: 영역(`area`) 위젯의 시각 변화 프레임을 해시 중복 제거·최소 1시간 간격·90일 보존·180장/25MB 균일 솎아내기로 보관하고 `TrendWindow`에서 재생(1x/2x/4x)·이전 프레임과 `ici` 비교를 지원합니다.
- **W3C WebMCP 읽기 전용 어댑터(`WebMcpPolicy`, `WebMcpBridge`)**: `annotations.readOnlyHint === true` 명시 및 변경·결제·예약 동사 블랙리스트(영문·한글)와 배경 HTTP `405` 차단을 이중 적용해 구조화된 읽기 전용 데이터를 수집합니다.
- **주의도 기반 그룹 보드 정렬(`AttentionRank`)**: `GroupBoardWindow`에서 로그인 만료 → 자체 치유 제안 → 오류 → 최근 알림 → 이상 탐지 → 정상 → 일시정지 → 비활성 시간 순으로 10초 디바운스 정렬을 토글합니다(메뉴 열림 중 점프 방지).
- **정제된 `.lensrecipe.json` (`lens.recipe` v1)**: `idk` 및 커뮤니티와 호환되는 표준 엔벨로프를 지원하며 내보내기 시 민감 쿼리·사설망 주소·Push 위젯·MCP/알림 채널을 강제 제거하고 가져오기 시 안전한 기본값(`ExposeToMcp=false`, `ChannelIds=null`, `Semantic.Enabled=false`)을 강제합니다.

## 설치와 업데이트

Windows 11 x64와 Microsoft Edge WebView2 Evergreen Runtime이 필요합니다. 설치 파일은 코드 서명이 없으므로 [SHA256SUMS](https://github.com/jihoon22-lee/lens/releases/download/v0.4.0/SHA256SUMS)를 대조하세요.

- [Windows x64 설치 파일](https://github.com/jihoon22-lee/lens/releases/download/v0.4.0/lens-v0.4.0-win-x64-setup.exe)
- [Chrome · Edge 확장 ZIP](https://github.com/jihoon22-lee/lens/releases/download/v0.4.0/lens-v0.4.0-chrome.zip)

[설치와 제거](https://github.com/jihoon22-lee/lens/blob/v0.4.0/docs/INSTALL.md) · [사용 설명서](https://github.com/jihoon22-lee/lens/blob/v0.4.0/docs/GUIDE.md) · [개인정보 안내](https://jihoon22-lee.github.io/lens/privacy.html)
