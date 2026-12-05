# RelayDesk

Windows에서 장치별 RDP 화면, SSH 터미널, SFTP 파일을 여는 .NET 11 WinForms 앱이다. 첫 실행은 빈 장치 목록으로 시작한다.

## 실행

Windows x64와 .NET 11 **Desktop Runtime**이 필요하다. 게시한 실행 파일은 `artifacts/RelayDesk-win-x64/RelayDesk.exe`에 있다.

소스 빌드에는 .NET 11 SDK와 .NET Framework 4.8 SDK의 x64 `TlbImp.exe`가 필요하다. 빌드가 설치된 Windows의 `mstscax.dll`에서 COM 인터페이스를 생성한다. SDK 도구를 다른 위치에 설치했다면 `-p:TlbImpPath=절대경로`로 지정할 수 있다.

```powershell
dotnet build RelayDesk.slnx -c Release
dotnet run --project src/RelayDesk -c Release
dotnet publish src/RelayDesk -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts/RelayDesk-win-x64
```

## 사용

- **장치 추가**에서 `Windows` 또는 `SSH` 연결 프로필을 고른다. Windows는 RDP 3389, SSH는 22가 기본값이다. 사용할 서비스와 계정을 지정한다. 장치 우클릭 메뉴에서 편집하거나 삭제할 수 있다.
- **원격 화면**을 열면 Windows의 네이티브 RDP 컨트롤이 인증을 진행한다. 세션 설정에서 자동 해상도, 빠른 복귀, 비활성 탭 연결 해제를 선택한다. 집중 보기에서 Esc 또는 오른쪽 위 종료 버튼으로 돌아온다. 빠른 복귀는 재연결과 재인증을 시작하며 추가 인증은 호스트 정책을 따른다.
- **SSH 터미널** 화면에 직접 입력한다. 마우스 휠로 출력 기록을 탐색하고, 선택 후 Ctrl+Shift+C로 복사한다. Ctrl+Shift+V로 붙여넣는다. 아래 명령 편집란에서 명령을 수정하거나 즐겨찾기에 저장할 수 있다. 셸이 OSC 633의 명령 시작·실행·종료 정보를 보내면 완료된 명령을 기록한다. 기본 셸에 통합 기능이 없으면 명시적 저장을 사용한다.
- **파일**에서 폴더를 열고 파일을 올리거나 내려받는다. 파일 끌어놓기도 지원한다. 셸이 OSC 7 또는 OSC 633으로 작업 경로를 알릴 때 폴더 연동이 적용된다. ‘여기서 터미널’은 장치에 지정한 셸 종류를 사용한다. Windows 기본 셸에서는 해당 폴더로 이동한 PowerShell을 연다.
- **전송**에서 진행률을 확인하고 항목을 선택해 취소하거나 재시도한다. 업로드 덮어쓰기는 서버의 원자적 교체 지원이 필요하다. 연결이 끊겨 원격 임시 파일이 남으면 같은 항목의 재시도가 이를 정리한다.
- **Ctrl+K**로 장치·탭·작업을 찾는다. 현재 세트를 저장하면 각 장치의 탭, 폴더, 폴더 연동 상태를 장치 ID로 복원한다.

프로필·작업 세트·명령 기록은 `%LOCALAPPDATA%\RelayDesk\workspace.json`에 저장한다. 비밀번호와 키 암호는 Windows 자격 증명 관리자에 보관한다. SSH 개인 키 파일은 등록한 경로에서 읽는다. 다른 설정 폴더로 실행하려면 `RelayDesk.exe --workspace "D:\RelayDeskProfile"`을 사용한다.

연결·전송 오류는 해당 작업에 표시한다. 화면 처리를 계속할 수 없는 오류는 메시지창에 원인과 로그 위치를 표시한다. 진단 로그는 설정 폴더의 `logs\errors.log`에 있으며 예외 형식, 오류 코드, 호출 스택을 기록한다.

## 검증

로컬 시험 결과, 원시 측정값, 실기 검증 대상을 정리했다. [검증 결과](docs_working/RelayDesk-Validation.md) · [설계 명세](docs_working/RelayDesk-Design.md) · [대화형 목업](docs_working/RelayDesk-Windows.html)

기본 UI·저장소·RDP 연결 실패 복구 검사는 아래 명령으로 실행한다. 시험 대화상자는 격리된 Windows 데스크톱에서 열린다.

```powershell
dotnet run --project tests/RelayDesk.Checks -c Release
```

루프백 PTY·SFTP 통합 시험은 Python과 AsyncSSH 2.24.2를 추가로 사용한다. 시험 서버는 임시 키와 폴더를 생성하고 127.0.0.1의 임의 포트에서 실행한다.

```powershell
python -m venv artifacts/fixture-env
artifacts/fixture-env/Scripts/python -m pip install asyncssh==2.24.2
$fixturePython = (Resolve-Path artifacts/fixture-env/Scripts/python.exe).Path
$fixture = (Resolve-Path tests/loopback_server.py).Path
dotnet run --project tests/RelayDesk.Checks -c Release -- $fixturePython $fixture
```

같은 명령의 마지막 인수로 결과 폴더를 넘기면 SSH 출력 10분, 연결 개폐 50회, Windows OpenSSH와의 1 GiB 업로드·다운로드 비교를 방향별로 3회 수행한다. 다운로드 도중 취소와 재시도, 매회 SHA-256도 검사한다. 시작·유휴 측정은 Release 빌드 후 `tools/Measure-Idle.ps1`로 실행한다.
