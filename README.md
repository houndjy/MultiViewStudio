# MultiView Studio (Windows 3×3 Standalone Multiviewer)

Windows 전용 완전 독립(Self-Contained Single-File) 최대 3×3(9채널) 방송/모니터링 멀티뷰 프로그램입니다.

## 주요 기능

- **다중 소스 지원**
  - **웹 스트리밍**: YouTube, Twitch, SOOP, Kick, X(Twitter), Facebook (내장 독립 WebView2 + 공용 로그인 세션 쿠키 유지 + 웹 UI 크롭 모드)
  - **프라이빗 프로토콜**: OMT (Open Media Transport LAN DNS-SD 자동 탐색 + 초저지연 수신), SRT (Latency/StreamID/Passphrase), RTMP
  - **로컬 영상 파일**: 감시 폴더 기반 드롭다운 파일 선택, 탐색기 드래그 앤 드롭, 재생/일시정지, 탐색바, 반복(Loop), 배속(0.5x~2.0x)
- **레이아웃 & UI**
  - `1×1`, `2×2`, `3×3`, `1+5`, `1+7` 레이아웃 전환 및 더블클릭 전체 화면 확대
  - **Light / Dark 모드** 즉시 전환
  - 각 슬롯 헤더: 번호 버튼, 소스 배지, **클릭하여 인라인 이름 변경**, 원본 주소 표시(툴팁), 드래그 앤 드롭 슬롯 스왑
  - 클린뷰(`H`), 전체화면(`F11`), 항상 위 고정, 프리셋 JSON 저장/불러오기
- **오디오 & 모니터링**
  - 키보드 숫자키 `1`~`9` (및 넘패드) 오디오 솔로, 같은 키 재입력 시 전체 음소거, `Shift+1~9` 복수 채널 동시 청취
  - 전역 단축키 (`Alt+1~9` 오디오 전환, `Alt+0` 전체 음소거)
  - 슬롯별 실시간 스테레오 VU 미터, 볼륨 보정(0~200%), WASAPI 출력 장치 지정, 자동 음량 평준화
  - 자동 재연결, 화면 멈춤(Freeze) / 무음(Silence) 경고, 실시간 통계 오버레이
- **외부 제어 API (Stream Deck / Companion 연동)**
  - `POST http://127.0.0.1:8090/api/audio/solo/{1-9}`
  - `POST http://127.0.0.1:8090/api/audio/toggle/{1-9}`
  - `POST http://127.0.0.1:8090/api/audio/mute`
  - `POST http://127.0.0.1:8090/api/layout/{1x1|2x2|3x3|1+5|1+7}`
  - `POST http://127.0.0.1:8090/api/preset/load?name={프리셋명}`
  - `POST http://127.0.0.1:8090/api/sync`
  - `GET  http://127.0.0.1:8090/api/status`

## 완전 독립 단일 실행 파일 (Portable)

- 출력 파일: `dist\MultiViewStudio.exe`
- 별도 .NET 런타임, 코덱, WebView2 설치 없이 EXE 하나만 복사해 실행할 수 있습니다.
- 최초 1회 실행 시 내장된 WebView2 Fixed Version 런타임을 자동으로 풀어 포터블 데이터 폴더(`MultiViewStudio_Data`)에 캐시하며, 두 번째 실행부터 즉시 시작됩니다.

## 재빌드 방법

```powershell
.\.tools\dotnet\dotnet.exe publish MultiViewStudio.csproj -c Release -r win-x64 -o .\dist
```
