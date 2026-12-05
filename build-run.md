# RelayDesk 빌드와 실행

이 PC에서는 PowerShell을 열고 아래 세 줄을 실행하면 된다. Release 빌드는 앱과 검사 프로젝트를 함께 빌드하고 필요한 NuGet 패키지도 복원한다.

```powershell
Set-Location F:\github\RelayDesk
dotnet build RelayDesk.slnx -c Release
dotnet run --project src/RelayDesk -c Release --no-build
```

첫 실행에는 빈 장치 목록이 뜬다. **첫 장치 추가**에서 연결할 Windows PC나 SSH 서버를 등록한다. 이후 명령은 모두 저장소 루트 기준이다.

## 필요한 도구

| 용도 | 준비물 |
| --- | --- |
| 소스 빌드 | Windows x64, .NET 11 SDK x64, .NET Framework 4.8 SDK의 x64 `TlbImp.exe` |
| 게시된 EXE 실행 | Windows x64, .NET 11 **Desktop Runtime** x64 |
| 일반 RDP 탭 | 로컬 Windows 원격 데스크톱 클라이언트 구성 요소, 원격 PC의 RDP 접속 권한 |
| AI RDP 전용 연결 | 로컬 RelayDesk 배포본과 PowerShell, 원격 PC의 RDP 접속 권한 및 NLA(CredSSP/NTLM) 계정 |

이 PC에서 확인한 버전은 SDK `11.0.100`, Windows Desktop Runtime `11.0.0`이다. 다른 PC에서는 다음 명령으로 SDK 목록의 `11.0`, 런타임 목록의 `Microsoft.WindowsDesktop.App 11.0`, 마지막 명령의 `True`를 확인한다.

```powershell
dotnet --list-sdks
dotnet --list-runtimes
$tlbImp = "${env:ProgramFiles(x86)}\Microsoft SDKs\Windows\v10.0A\bin\NETFX 4.8 Tools\x64\TlbImp.exe"
Test-Path -LiteralPath $tlbImp
```

빌드할 때 `TlbImp.exe`가 Windows의 `System32\mstscax.dll`에서 RDP용 COM 인터페이스를 생성한다. 도구가 없으면 .NET Framework 4.8 SDK를 설치한다. 다른 경로에 설치했다면 다음처럼 실제 경로를 넘긴다. 게시할 때도 같은 속성을 사용할 수 있다.

```powershell
$tlbImp = 'D:\SDK\NETFX 4.8 Tools\x64\TlbImp.exe'  # 설치한 위치로 변경
dotnet build RelayDesk.slnx -c Release "-p:TlbImpPath=$tlbImp"
```

## 배포용 EXE 만들기

```powershell
dotnet publish src/RelayDesk -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o artifacts/RelayDesk-win-x64
.\artifacts\RelayDesk-win-x64\RelayDesk.exe
```

결과물은 `artifacts\RelayDesk-win-x64\RelayDesk.exe`다. 프레임워크 종속 단일 파일로 게시하므로, 실행할 PC에는 .NET 11 Desktop Runtime x64가 필요하다. AI 전용 연결에 쓰는 IronRDP의 네이티브 라이브러리는 실행 파일에 포함된다.

## 개인 설정과 분리해서 실행하기

기본 설정 폴더는 `%LOCALAPPDATA%\RelayDesk`다. UI를 시험하거나 장치 구성을 따로 관리하려면 별도 폴더를 지정한다. 같은 작업 공간은 한 번에 한 인스턴스가 사용한다.

```powershell
.\artifacts\RelayDesk-win-x64\RelayDesk.exe --workspace ".\artifacts\demo-workspace"
```

연결·전송 실패 원인은 해당 작업 화면에 표시한다. 앱 오류를 조사할 때는 사용한 설정 폴더의 `logs\errors.log`에서 예외 형식과 호출 스택을 확인한다.

## 연결과 작업 중 참고

- 프로필·작업 세트·명령 기록은 설정 폴더의 `workspace.json`에 저장된다. 저장한 비밀번호와 키 암호는 Windows 자격 증명 관리자에 보관하고, SSH 개인 키는 등록한 경로에서 읽는다.
- 터미널에서 `Ctrl+Shift+C`로 선택 영역을 복사하고 `Ctrl+Shift+V`로 붙여넣는다. **폴더 연동**은 셸의 OSC 7 또는 OSC 633 경로 알림을 사용한다. OSC 633 명령 알림이 있으면 완료된 명령을 기록하며, **기록 저장** 버튼으로 직접 저장할 수도 있다.
- RDP **세션 설정**에서 자동 해상도, 빠른 복귀, 다른 탭 전환 시 연결 해제를 설정한다. RDP 탭의 **집중 보기**는 `Esc`로 종료한다. 재연결 시 추가 인증은 원격 PC 정책을 따른다.
- SFTP에서 기존 원격 파일을 덮어쓰려면 서버가 원자적 교체를 지원해야 한다. 연결 끊김으로 업로드 임시 파일이 남으면 같은 항목을 재시도할 때 정리한다.

## 변경 후 검사하기

기본 검사는 Release 빌드 후 격리된 Windows 데스크톱에서 UI, 저장소, 일반 RDP 연결 실패 후 복구, AI RDP의 화면·입력 권한을 점검한다. 실제 서버 로그인과 입력은 별도 실기 시험에 기록했다. [RDP 에이전트 검증 결과](docs_working/RelayDesk-Validation.md#rdp-에이전트-화면과-입력)

```powershell
dotnet run --project tests/RelayDesk.Checks -c Release --no-build
```

SSH PTY와 SFTP까지 검사하려면 Python과 AsyncSSH로 로컬 시험 서버를 띄운다. 아래 첫 두 줄은 가상 환경을 처음 만들 때 한 번 실행한다. 검사기가 임시 키를 생성하고 루프백 주소의 임의 포트에서 서버를 시작·종료한다.

```powershell
python -m venv artifacts/fixture-env
.\artifacts\fixture-env\Scripts\python.exe -m pip install asyncssh==2.24.2
$fixturePython = (Resolve-Path artifacts/fixture-env/Scripts/python.exe).Path
$fixture = (Resolve-Path tests/loopback_server.py).Path
dotnet run --project tests/RelayDesk.Checks -c Release --no-build -- $fixturePython $fixture
```

마지막 명령에 결과 폴더 경로를 추가하면 SSH 출력 10분, 연결 개폐 50회, Windows OpenSSH와의 1 GiB 양방향 전송 비교까지 수행한다. 시작·유휴 성능은 Release 빌드 후 `tools\Measure-Idle.ps1`로 측정한다. [기존 검증 결과](docs_working/RelayDesk-Validation.md)

## RDP 에이전트 사용

로컬 PC의 `RelayDesk.exe`와 `skill/relaydesk-rdp`로 실행한다. 원격 PC에는 RDP 접속을 허용한 Windows 계정이 필요하다. Codex에 등록하려면 [relaydesk-rdp 스킬 폴더](skill/relaydesk-rdp)를 로컬 스킬 디렉터리에 복사한다.

| 하려는 일 | 시작 | 종료 |
| --- | --- | --- |
| 열려 있는 RDP 탭 확인 | **세션 설정 → AI 화면 확인 허용**을 누른다. 스킬의 `List`로 세션을 찾는다. 캡처하는 동안 RDP 탭을 표시한다. | **AI 화면 공유 종료** 또는 `End`로 공유를 닫는다. |
| 새 원격 화면 확인 | `Open -Mode observe`로 전용 연결을 연다. | `End`로 전용 RDP 연결을 닫는다. |
| 새 원격 화면 조작 | 사용자가 요청한 장치에 `Open -Mode control`로 연결한다. | `End`로 전용 RDP 연결을 닫는다. |

```powershell
$rdp = '.\skill\relaydesk-rdp\scripts\rdp.ps1'
$app = '.\artifacts\RelayDesk-win-x64\RelayDesk.exe'
$session = & $rdp Open -App $app -HostName $rdpHost -Account $rdpAccount -PasswordEnv $passwordVariable -Mode observe
try {
    $shot = & $rdp Snapshot -Session $session.session -OutputPath "$env:TEMP\relaydesk-current.png"
    $shot | Select-Object Width, Height, Path
} finally {
    & $rdp End -Session $session.session
}
```

예제의 `$rdpHost`, `$rdpAccount`, `$passwordVariable`을 접속 환경에 맞게 지정한다. `-PasswordEnv`의 값은 비밀번호를 담고 있는 **환경변수의 이름**이다. 기본 포트는 `3389`이며 다르면 `-Port`를 지정한다. 등록된 장치로 연결할 때는 호스트·계정 대신 `-Device $deviceId`를 사용한다. 장치에 저장된 Windows 자격 증명을 쓸 때는 `-PasswordEnv`를 생략하고, 별도 작업 공간이라면 `-Workspace`에 폴더를 지정한다.

전용 연결은 **NLA(CredSSP/NTLM)** 를 사용한다. 서버 인증은 기본적으로 Windows 인증서 체인과 호스트 이름을 검증한다. 사설 인증서는 신뢰할 수 있는 경로에서 확인한 64자리 16진수 SHA-256 지문을 `-CertificateSha256`에 전달한다. 시작 오류의 로그는 `%LOCALAPPDATA%\RelayDesk\logs\errors.log`에서 확인한다.

`Click`, `Text`, `Key`는 `control` 연결에서 사용할 수 있다. 최근 `Snapshot`이 반환한 `Frame`을 60초 안에 한 번 사용한다. 클릭 좌표는 PNG 원본 픽셀 기준이며, 동작이 끝나면 새 캡처로 결과를 확인한다. **같은 원격 Windows 계정에 새로 로그인하면 원격 정책에 따라 기존 사용자의 세션이 전환될 수 있다.**

Windows PowerShell이 로컬 스크립트 실행을 차단하는 경우 `powershell -NoProfile -ExecutionPolicy RemoteSigned`로 연 셸에서 실행한다.
