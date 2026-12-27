# 개발 기록

## 렌더링 확인

- Windows 11 26200 + WebView2 159.0.4402.78에서 표시하지 않는 창으로 동적 Canvas와 SVG를 읽었다. 75×45 영역의 색을 세 차례 확인했고 Canvas 변경도 반영됐다.
- 로그인 지속, 실제 사이트의 재탐색, 장기 실행, 모니터 이동은 이 시험만으로 판정하지 않는다.
- 첫 Windows CI에서 WindowsDesktop이 제공하는 ProtectedData의 중복 참조를 제거했다.
