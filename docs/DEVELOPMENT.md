# lens 개발 안내

Windows 11 x64, .NET 10 SDK, Node.js 24, Python 3.11 이상, NSIS 3와 WebView2 Evergreen Runtime을 사용합니다. SDK 기준은 [global.json](../global.json)입니다. Windows PowerShell에서 저장소 루트를 기준으로 실행합니다.

## 빌드

```powershell
npm ci --prefix web
npm run build --prefix web
dotnet restore Lens.slnx --locked-mode
dotnet build Lens.slnx --no-restore -c Release
dotnet run --project src/Lens.Desktop -c Release --no-build
```

첫 웹 빌드에서 내장 브라우저 선택기와 확장, 아이콘을 만듭니다. 웹 코드를 바꿨다면 WPF를 빌드하기 전에 웹 빌드를 다시 실행합니다. 직접 실행한 앱도 기본 Windows 프로필을 사용합니다. 설치본과 데이터를 분리하려면 아래 시험을 이용하세요.

- [Lens.Core](../src/Lens.Core)는 위젯과 선택 단서의 형식, 값 비교, 갱신 예정 시각, SQLite 트랜잭션을 담당합니다.
- [Lens.Desktop](../src/Lens.Desktop)은 WPF 창과 트레이, Win32 배치, WebView2, DPAPI 보호를 담당합니다. 위젯 창에는 마지막으로 저장한 이미지나 추출한 값만 표시합니다.
- [Lens.Native](../src/Lens.Host)는 Chrome의 길이 접두 메시지를 검증하고 사용자별로 보호된 조각을 원자적으로 전달합니다. 앱이 이미 실행 중이면 전송 대기열 확인을 요청합니다.
- [웹 선택기](../web/src)는 내장 브라우저와 확장에서 공유합니다. 앱은 [격리된 스크립트 영역](../src/Lens.Desktop/Browser/PageTools.cs)을 사용하며 페이지에 호스트 개체나 앱 메시지 채널을 제공하지 않습니다.

## 검증

```powershell
python .github/scripts/check_docs.py
dotnet format whitespace Lens.slnx --no-restore --verify-no-changes
dotnet run --project tests/Lens.Test -c Release --no-build -- artifacts/core.xml
dotnet publish tests/Lens.WindowsTest --no-restore -c Release -o artifacts/qa
.\artifacts\qa\Lens.WindowsTest.exe
.\artifacts\qa\Lens.WindowsTest.exe --profile-write
.\artifacts\qa\Lens.WindowsTest.exe --profile-read
Push-Location web
npm run check:format
npx playwright install chromium
npm test
Pop-Location
```

기본 Windows 시험은 로컬 예제와 임시 루프백 사이트를 사용합니다. 숨은 WebView2의 Canvas와 SVG를 픽셀로 확인하고, 입력이 늦는 페이지와 네트워크 오류, 원본 이동, 로그인 화면, 재시작, 중복 알림을 시험합니다. 별도 시험 데이터와 스크린샷은 `artifacts/qa` 아래에 있습니다. 브라우저 프로세스가 끝난 뒤에만 자신이 만든 시험 디렉터리를 정리합니다.

```powershell
.\artifacts\qa\Lens.WindowsTest.exe --first-run-sweep
.\artifacts\qa\Lens.WindowsTest.exe --soak 360
.\artifacts\qa\Lens.WindowsTest.exe --load 30 5
.\artifacts\qa\Lens.WindowsTest.exe --load 50 5
.\artifacts\qa\Lens.WindowsTest.exe --visible
.\artifacts\qa\Lens.WindowsTest.exe --process-recovery
.\artifacts\qa\Lens.WindowsTest.exe --sites
```

- 반복 시험은 새 프로필로 10회 실행합니다. 자동 입력 결과는 실제 사용자의 학습 시간을 측정하지 않습니다.
- 장기 시험은 예제 세 페이지에서 별도의 WPF 위젯 창 10개를 만들고 화면에 표시하지 않은 채 갱신합니다. 결과는 `samples.jsonl`에 누적됩니다. `rss`는 시험 앱 프로세스의 작업 집합이고 `sum`은 시험 프로필의 WebView2 하위 프로세스를 더한 값입니다. 합계에는 공유된 메모리가 중복될 수 있습니다. `browsers`와 `renderers`는 샘플 시점에 남아 있던 브라우저와 렌더러 프로세스 수입니다.
- 부하 시험은 예제 주소 10개에 위젯 30개 또는 50개를 배치하며 마지막 인자는 분 단위다. `load-30.jsonl`과 `load-50.jsonl`에 표본을 남긴다. `Captures`는 실제 캡처 수, `dispatcherLagMs`는 표본 사이 100ms UI 타이머의 최대 초과 시간이다. `cpuPercent`는 논리 프로세서 수로 나눈 시험 앱과 관측된 하위 프로세스의 CPU 사용률이다. 표본 사이에 종료한 프로세스는 누락될 수 있다. 시험별 `baseline`으로 실행을 구분한다.
- `--visible`은 로그인한 Windows 데스크톱에 잠시 시험 위젯 10개를 표시한다. 다른 창을 활성화하지 않고 클릭 통과를 사용한다. 실제 타이머로 두 번 확인한 뒤 시험 창을 닫는다. `--process-recovery`는 고유한 임시 폴더를 확인한 뒤 해당 시험용 WebView2 브라우저만 갱신 중 종료해 정상값 유지와 다음 읽기 복구를 검사한다.
- `--sites`만 별도 공개 페이지에 접속합니다. Python 다운로드 페이지와 IANA 예제 도메인 안내에서 제목을 고르고 W3C 표 안내에서 예제 표를 선택합니다. 원본 창을 닫은 뒤 별도 렌더러에서 다시 읽어 텍스트와 표 전체를 대조합니다. 외부 사이트가 변할 수 있어 CI의 필수 검사는 합성 페이지로 구성합니다.
- Linux에서도 .NET 빌드, 코어 시험, Chromium 시험을 실행할 수 있습니다. Linux의 확장 시험은 전용 수신기를 씁니다. 실제 Windows 수신기와 연동하는 시험은 아래 설치 단계에서 수행합니다.

### 측정 결과 확인

```powershell
python scripts/soak_report.py artifacts/qa/samples.jsonl
python scripts/soak_report.py artifacts/qa/load-30.jsonl artifacts/qa/load-50.jsonl
```

파일마다 가장 최근에 시작한 실행의 완료된 표본을 요약합니다. 동일한 시간 구간을 비교하려면 `--minutes 30`처럼 지정합니다. 성공 횟수와 별개로 시험 프로세스의 종료 코드와 실제 실행 시간도 확인하세요. 95백분위는 표본을 정렬한 뒤 해당 순위의 값을 사용합니다. `processSumPeakMiB`에는 공유 메모리가 중복될 수 있습니다. `dispatcherLagP95Ms`는 사용자 입력을 직접 측정한 값이 아닙니다.

## 패키징

커밋된 소스에서만 설치 파일을 만듭니다. `makensis`가 PATH에 없으면 `$env:MAKENSIS`에 실행 파일 경로를 지정합니다. 아래 설치 시험은 원래 QA 폴더와 등록 키가 비어 있을 때만 진행됩니다.

```powershell
$env:MAKENSIS = "${env:ProgramFiles(x86)}\NSIS\makensis.exe"
python scripts/package.py --qa
$qa = Get-ChildItem .\artifacts\qa-installer\*-setup.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
.\scripts\test-install.ps1 -Setup $qa.FullName -VerifyChrome .\artifacts\qa\Lens.WindowsTest.exe
python scripts/package.py
```

이전 커밋과의 업데이트를 확인할 때는 `test-install.ps1`에 `-PreviousSetup` 인자로 다른 커밋의 QA 설치 파일을 지정합니다. 두 파일 모두 각 빌드의 `qa-installer` 디렉터리에 있어야 합니다. 설치 경로 안에 추가한 파일과 사용자가 변경한 파일을 각각 검사합니다.

QA 패키지는 별도 설치 경로, 앱 데이터, 수신기 이름과 뮤텍스를 사용합니다. 설치 시험은 파일 해시와 현재 사용자 등록, 실제 Chrome 확장 전송, 앱의 미리보기와 저장, 원본 탭을 닫은 후 1분 주기의 자동 갱신과 변경 기록, 재설치, 제거 후 시험 파일 보존을 확인합니다. 개인용 설치에는 마지막 명령이 만든 `artifacts/<커밋 앞 10자>`의 파일을 사용합니다. [확장과 스토어 준비](../web/store/README.md)

## 릴리스

[한국어 릴리스 노트](RELEASE.md)와 [실사용 확인 항목](FIELD-TEST.md)에 확인한 범위와 남은 항목을 구분해 기록합니다. main 변경은 PR과 Merge Gate를 거칩니다. PR과 main의 일반 빌드에서는 릴리스를 게시하지 않습니다.

정식 태그 v0.1.0이 검토한 커밋과 정확히 일치할 때 `python scripts/package.py --release`로 Windows x64 설치 파일, 개발자 모드용 Chrome 확장 ZIP, SHA256SUMS를 만듭니다. GitHub Releases에 세 파일을 게시한 뒤 공개 파일을 다시 내려받아 해시를 대조합니다. 로컬에서 만든 SHA256SUMS의 해시를 사용해 전용 Windows 러너에서 공개 파일을 다시 검증하고 새 설치와 제거를 시험합니다.

```powershell
$hash = (Get-FileHash .\artifacts\v0.1.0\SHA256SUMS -Algorithm SHA256).Hash
gh workflow run ci.yml --ref v0.1.0 -f checksums_sha256=$hash
```
