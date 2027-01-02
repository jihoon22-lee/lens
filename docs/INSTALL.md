# 설치와 제거

Windows 11 x64와 [Microsoft Edge WebView2 Evergreen Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)을 사용합니다. 설치 파일에는 필요한 .NET 런타임이 들어 있습니다.

## Windows 앱

[v0.4.0 릴리스](https://github.com/jihoon22-lee/lens/releases/tag/v0.4.0)에서 [Windows x64 설치 파일](https://github.com/jihoon22-lee/lens/releases/download/v0.4.0/lens-v0.4.0-win-x64-setup.exe)과 [SHA256SUMS](https://github.com/jihoon22-lee/lens/releases/download/v0.4.0/SHA256SUMS)를 받으세요. 소스에서 직접 빌드하려면 [개발 안내](DEVELOPMENT.md)를 참고하세요.

1. 같은 빌드의 `lens-v0.4.0-win-x64-setup.exe`와 `SHA256SUMS`를 확인합니다. PowerShell에서 `Get-FileHash .\lens-v0.4.0-win-x64-setup.exe -Algorithm SHA256`을 실행하고 해당 파일의 해시와 비교할 수 있습니다.
2. 설치 프로그램을 실행합니다. v0.2.0 이후 설치기는 실행 중인 lens를 감지하면 안전하게 종료한 뒤 교체를 진행하도록 안내합니다. v0.1.0에서 업그레이드할 때는 트레이 메뉴에서 먼저 **lens 종료**를 누르세요.
3. 현재 Windows 계정의 `%LOCALAPPDATA%\Programs\LensWidgets`에 설치하고 시작 메뉴에 **lens · 웹 위젯**을 추가합니다. 관리자 권한을 요구하지 않습니다. 설치 파일은 코드 서명이 없으므로 출처와 체크섬을 확인한 파일만 사용하세요.
4. 앱에서 **예제 페이지에서 만들어 보기**를 눌러 숫자를 하나 선택해 보세요. 예제는 앱에 포함되어 있습니다. [첫 위젯과 단축키](GUIDE.md)

Windows 시작 시 자동 실행은 기본적으로 꺼져 있습니다. 필요할 때 **설정 → Windows 시작 시 트레이에서 실행 → 설정 저장**을 선택하세요.

## Chrome과 Edge에서 조각 보내기

내장 브라우저만으로도 위젯을 만들 수 있습니다. 일반 웹페이지를 보고 있을 때 바로 선택하려면 Chrome 120 이상 또는 Microsoft Edge에 확장을 추가하세요. 설치 시 두 브라우저의 네이티브 연결 정보가 함께 등록됩니다.

1. 앱의 **설정 → Chrome · Edge에서 보내기 → 확장 폴더 열기**를 누릅니다. 폴더 위치는 `%LOCALAPPDATA%\Programs\LensWidgets\app\extension`입니다. 따로 받은 [lens-v0.4.0-chrome.zip](https://github.com/jihoon22-lee/lens/releases/download/v0.4.0/lens-v0.4.0-chrome.zip)도 압축을 풀어 사용할 수 있습니다.
2. Chrome(`chrome://extensions`) 또는 Edge(`edge://extensions`)에서 **개발자 모드**를 켠 다음 **압축해제된 확장 프로그램을 로드합니다**를 선택해 `manifest.json`이 있는 폴더를 지정하세요. 폴더는 그대로 유지합니다.
3. 일반 웹페이지에서 확장 아이콘을 눌러 **lens · 웹 조각 보내기**를 실행합니다. 현재 화면 안에서 고른 뒤 **미리보기**를 누르세요. 앱이 열리면 내용을 확인하고 추가합니다.
4. 앱을 업데이트했으면 브라우저 확장 관리에서 lens를 새로고침하고 원래 웹페이지도 다시 엽니다.

확장 버튼에 느낌표가 표시되면 브라우저 설정이나 스토어처럼 확장을 허용하지 않는 화면인지 확인하세요. 앱으로 전송되지 않으면 **설정 → Chrome · Edge에서 보내기**에서 각 브라우저의 연결 상태를 확인하고 같은 버전의 설치본과 확장을 사용하세요.

브라우저의 로그인은 전송되지 않습니다. 필요하면 앱에서 원본을 열고 직접 로그인합니다. 사이트가 이를 허용하지 않으면 **Chrome에서 직접 보낼 때만 갱신**을 선택하세요.

## 업데이트와 제거

같은 계정으로 새 설치 파일을 실행하면 앱 파일을 교체합니다. v0.1.0, v0.2.0, v0.3.1의 위젯·기록·백업은 v0.4.0에서 자동으로 호환·승계됩니다. 중요한 배치는 먼저 **설정 → 백업 저장** 또는 **이동식 백업 (암호)**으로 보관하세요. 업데이트 중 이전 설치의 파일 목록과 체크섬을 확인하며, 설치 폴더에 사용자가 추가했거나 변경한 파일은 `preserved-숫자` 폴더에 남습니다.

Windows의 **설정 → 앱 → 설치된 앱**에서 **lens · 웹 위젯**을 제거합니다. 브라우저 확장은 각 브라우저의 확장 관리 화면에서 별도로 삭제하세요. 앱 제거 후에도 위젯과 브라우저 프로필이 `%LOCALAPPDATA%\LensWidgets`에 남습니다.
