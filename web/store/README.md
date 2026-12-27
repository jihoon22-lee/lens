# Chrome 웹 스토어 제출 자료

‘lens · 웹 조각 보내기’의 단일 목적은 현재 웹페이지에서 사용자가 선택한 부분을 같은 PC의 Windows용 lens 앱으로 보내는 것입니다. 확장만으로 위젯을 표시하지 않습니다.

## 제출용 소개

자주 보는 웹페이지에서 필요한 부분만 골라 바탕화면에 놓으세요. 숫자 하나를 클릭하거나 표를 고르고, 그래프는 원하는 만큼 드래그해 담을 수 있습니다. 선택한 조각을 Windows용 lens에서 미리 보고 위젯으로 추가하세요.

Windows 11 x64용 lens 데스크톱 앱 설치가 필요합니다. 앱에서 다시 열 수 있는 페이지는 원본 탭을 닫아도 갱신됩니다. Chrome 로그인 정보는 전송되지 않습니다. 자동으로 확인할 수 없는 페이지는 Chrome에서 조각을 다시 보내 수동으로 갱신할 수 있습니다.

## 권한과 개인정보

- `activeTab`은 사용자가 버튼을 누른 탭의 주소와 보이는 화면을 일시적으로 읽는 데 씁니다. 전체 화면 이미지는 메모리에서 자릅니다. [Chrome 설명](https://developer.chrome.com/docs/extensions/develop/concepts/activeTab)
- `scripting`은 그 탭의 최상위 문서에 선택 도구를 표시하고, 전송 직전에 문서와 선택 영역이 그대로인지 확인하는 데 씁니다.
- `nativeMessaging`은 선택 영역 이미지와 원본 주소, 추출한 값, 다시 찾을 단서를 등록된 로컬 수신기로 보냅니다. [Chrome 설명](https://developer.chrome.com/docs/extensions/develop/concepts/native-messaging)
- 콘텐츠와 웹 주소를 사용합니다. 자동 분석 서비스, 제삼자 데이터 판매, 광고 식별자, 외부 실행 코드가 없습니다. 공개 안내 주소는 [개인정보 처리 안내](https://jihoon22-lee.github.io/lens/privacy.html)입니다.

## 파일과 절차

- 개발자 모드용 `lens-<빌드>-chrome.zip`에는 고정된 개발용 공개 키가 들어 있습니다. 웹 스토어 초안용 `lens-<빌드>-webstore.zip`에는 이 키를 넣지 않습니다. 두 파일의 루트에는 `manifest.json`이 있습니다. 스토어용 ZIP을 직접 압축 해제하면 로컬 연결에 필요한 ID가 달라질 수 있습니다.
- [숫자 선택](value.png)과 [표 선택](table.png)은 실제 확장과 예제 페이지에서 만든 1280×800 스크린샷입니다. [홍보 타일](promo.png)은 440×280입니다. 128×128 아이콘은 확장 안의 `icon128.png`입니다. [스토어 이미지 기준](https://developer.chrome.com/docs/webstore/images)을 확인합니다.
- 갱신할 때는 `web` 디렉터리에서 `npm run build`와 `npx playwright install --no-shell chromium`을 마친 후 `node store/assets.mjs`를 실행합니다. 임시 Chrome 프로필과 로컬 예제 데이터만 사용합니다.
- 배포 담당자가 별도로 스토어 초안을 만든 뒤 [스토어에서 할당한 ID와 공개 키](https://developer.chrome.com/docs/extensions/reference/manifest/key)를 확인합니다. 첫 제출 전에 개발용 공개 키를 실제 키와 맞추고, 호스트와 확장 시험의 허용 ID를 갱신하고, 앱과 확장을 다시 빌드해 전송 시험을 통과시킵니다. 허용 출처에 와일드카드를 사용하지 않습니다.
- 지원·개인정보 링크를 열어 보고 [스토어 등록 정보](https://developer.chrome.com/docs/webstore/cws-dashboard-listing)를 확인합니다. 빌드나 CI에서는 초안을 업로드하거나 게시하지 않습니다.
