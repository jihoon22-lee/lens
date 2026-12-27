# lens

**Keep an eye on anything.**

웹페이지에서 원하는 부분을 골라 Windows 11 바탕화면에 놓습니다. 원본 모양과 간결한 보기를 전환하고, 관심 있는 변화만 알림으로 받습니다.

아직 개발 중입니다. 정식 설치 파일은 실사용 검증 후 공개합니다.

## 개발

.NET 10 SDK, Windows 11 x64, WebView2 Runtime이 필요합니다. Windows에서 다음 순서로 백그라운드 렌더링을 검사합니다.

```powershell
dotnet publish tests/Lens.WindowsTest -c Release -o artifacts/qa
.\artifacts\qa\Lens.WindowsTest.exe
```

테스트는 배포 경로와 분리된 프로필과 합성 페이지를 사용합니다. [개발 기록](workthrough/implementation.md)에서 실행 결과와 남은 항목을 확인하세요.
