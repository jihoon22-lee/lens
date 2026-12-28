# lens v0.3.1 릴리스 노트

## 성능, 안정성, 데이터 분석과 경량 피드를 한 단계 끌어올렸습니다

v0.3.1은 v0.3 시리즈의 첫 공개 배포판으로, 로컬 우선·읽기 전용·표적 확정 원칙을 유지하면서 저장소 I/O·메모리·CDP 파이프라인 효율, 노트북 전원·복구 안정성, 90일 시계열 분석·복합 알림, Open Shadow DOM·초경량 JSON/RSS 피드·그룹 보드 도크, 자동 Windows 릴리스 파이프라인 및 품질 검증 게이트를 전면 강화했습니다. v0.1.0 및 v0.2.0의 데이터베이스와 백업을 무손실로 이어받습니다.

### 성능 최적화
- **SQLite v2 이미지 블롭 분리 및 해시 중복 제거(`sample_blobs`)**: 원본 PNG를 JSON/Base64 인플레이션 없이 raw DPAPI 봉인 테이블로 분리하고, SHA-256 해시가 같으면 무변화 갱신 시 이미지 암호화와 블롭 디스크 쓰기를 완전히 생략합니다. 기존 v0.1.0·v0.2.0 인라인 DB는 투명 읽기 및 지연 승격으로 무손실 호환됩니다.
- **지연 로드 이미지 LRU 캐시**: `Workspace` 메모리에 모든 위젯의 고해상도 PNG를 상주시키지 않고, 바탕화면에 표시 중인 원본 모양 위젯에 한해 최대 16개 LRU 캐시로 지연 로드하며 숨김·간결 전환 시 즉시 해제합니다.
- **원자적 배치 트랜잭션 및 CDP 파이프라인 단축**: `Store.SaveBatch`로 그룹 이름 변경·자동 정렬·프리셋 적용·창 위치 복구를 단일 SQLite 트랜잭션으로 처리합니다. `RenderSurface`당 선택기 스크립트를 `Page.addScriptToEvaluateOnNewDocument`로 프리로드(자동 폴백 포함)하고 비밀번호 폼 검사를 `LensPick.resolve`에 통합해 배치당 CDP 왕복을 줄였습니다.

### 안정성 보강
- **전원 전환 즉시 동기화 및 절전 공백 정합성**: `PowerModes.StatusChange`를 구독해 노트북 AC↔배터리 전환 즉시 스케줄과 배지(`배터리 절약 대기`)를 갱신하며, `Schedule.AfterInterruption`에 배터리 감속 배율·절전 일시정지를 반영해 의도적 절전 구간을 가짜 관측 공백으로 오판하지 않습니다.
- **코얼레싱 자동 복구 백업(`RecoveryCoordinator`)**: 연쇄 드래그·배치 변경을 2초 디바운스로 병합해 최신 상태 1회만 비동기 백업하고, 앱 종료 시 보류 중인 최신 배치를 안전하게 기록합니다.
- **인증·SPA 오탐 제거 및 리소스 정리**: 오프스크린·투명 상위 요소 아래의 `input[type=password]` 오탐과 빈 `#`·트레일링 `/` 정규화로 인한 불필요한 실패를 해소했습니다. WinRT Toast에 `IToastDismissedHandler`를 연결해 닫힌 알림의 COM 참조를 조기 해제하고, 브라우저 확장의 캡처 실패 안내를 탭 전환·스크롤·내용 변경으로 세분화했습니다.

### 신규 기능 및 분석 확장
- **90일 DPAPI 시계열 저장소 및 추이 분석 창(`TrendWindow`)**: 일별 UTC 수치 버킷(`metric_buckets`)을 로컬 DPAPI로 암호화해 최대 90일간 보관하며, **24시간 · 7일 · 30일 · 90일** 확대 차트, 최소·최대·평균·변화율 요약과 CSV 내보내기를 제공합니다.
- **표 특정 행·열 숫자 조건, 복합 알림(AND/OR) 및 조용한 알림**: 표(`list`) 위젯의 특정 행·열 셀 숫자를 감시하고(열 제목이 사라지거나 중복되면 `SchemaChanged`로 보호), 2단계 `AND`/`OR` 복합 조건과 소리 없는 조용한 Toast(`<audio silent="true"/>`)를 설정할 수 있습니다.
- **Open Shadow DOM 선택·자동 재탐색**: Web Components(오픈 Shadow Root) 내부 요소도 동일한 표적 유일성·중복 거부 원칙으로 선택하고 재탐색합니다(탐색 깊이 6·노드 15,000 상한).
- **초경량 읽기 전용 JSON · RSS/Atom 피드 위젯**: WebView2 프로세스 0개로 공개 JSON Pointer 수치·배열 및 RSS 2.0 / Atom 1.0 피드를 갱신합니다. 읽기 전용 `GET`, 쿠키 미전송, 1MB 상한, XML DTD 금지, 루프백·사설 IP·DNS 리바인딩 SSRF 기본 차단과 함께 설정의 명시적 **로컬 · 사설망 피드 허용** 옵션을 제공합니다.
- **그룹 보드(미니 대시보드 도크) 모드**: 그룹 화면에서 **보드 창으로 모아 보기**를 켜면 해당 그룹의 위젯을 접이식 Fluent 대시보드 창 하나로 묶어 표시하고, 해제 시 원래 개별 위젯 좌표를 복원합니다.

### 품질 및 로컬 진단 강화
- **모듈 구조 개선 및 엄격한 TypeScript**: `Shell`에서 컨텍스트 메뉴(`WidgetMenuBuilder`)와 인박스 임포터(`InboxImporter`)를 분리하고, `web/tsconfig.json`에 `noUncheckedIndexedAccess`·`noUnusedLocals`·`noUnusedParameters`를 활성화했습니다.
- **프라이버시 안전 로컬 진단 및 성능 예산 게이트**: `로컬 진단`에서 DB+WAL 크기, 이미지 블롭 재사용 절감률, 무브라우저 피드 갱신 수, CDP 호출 수, 최근 갱신 평균/P95 소요 시간, 수동 `저장소 정리`를 확인하고(주소·위젯명·본문 비노출), `soak_report.py --budget`으로 실패·프로세스·UI 지연 예산을 자동 판정합니다.

## 설치와 업데이트

Windows 11 x64와 Microsoft Edge WebView2 Evergreen Runtime이 필요합니다. 설치 파일은 코드 서명이 없으므로 [SHA256SUMS](https://github.com/jihoon22-lee/lens/releases/download/v0.3.1/SHA256SUMS)를 대조하세요.

- [Windows x64 설치 파일](https://github.com/jihoon22-lee/lens/releases/download/v0.3.1/lens-v0.3.1-win-x64-setup.exe)
- [Chrome · Edge 확장 ZIP](https://github.com/jihoon22-lee/lens/releases/download/v0.3.1/lens-v0.3.1-chrome.zip)

## 검증 범위

PR #173~#177 전 단계에서 Browser Playwright 27건(엄격 TS·Open Shadow DOM·오프스크린 비밀번호 비오탐·ARIA 표·확장 전송), `Lens.Test` 코어 시나리오 47건(블롭 중복 제거·v0.1/v0.2 마이그레이션·90일 메트릭·표 셀/복합 알림·JSON/RSS/XXE/SSRF·배터리 공백 정합성), `Lens.WindowsTest`(캡처 재사용·지연 이미지 로드·AC↔배터리 전환·`RecoveryCoordinator`·로컬 피드 SSRF 차단 및 0-WebView2 갱신·`TrendWindow`·`GroupBoardWindow`·무음 Toast XML), Chrome+Edge QA 설치·교체·제거 CI Merge Gate를 모두 통과했습니다.

실제 물리 Windows 11 노트북에서의 AC↔배터리 전환, 실제 Web Components 사이트와 공개/사내 피드 장시간 운용, 30/50 위젯 실기기 소크 예산 측정과 `test-release.ps1` 공개 다운로드 검증은 태그 게시 전후 확인 대상입니다.

[설치와 제거](https://github.com/jihoon22-lee/lens/blob/v0.3.1/docs/INSTALL.md) · [사용 설명서](https://github.com/jihoon22-lee/lens/blob/v0.3.1/docs/GUIDE.md) · [개인정보 안내](https://jihoon22-lee.github.io/lens/privacy.html)
