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
| RDP 사용 | 로컬 Windows의 원격 데스크톱 클라이언트 구성 요소와 RDP 접속을 허용한 원격 PC |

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

결과물은 `artifacts\RelayDesk-win-x64\RelayDesk.exe`다. 프레임워크 종속 단일 파일로 게시하므로, 실행할 PC에는 .NET 11 Desktop Runtime x64가 필요하다.

## 개인 설정과 분리해서 실행하기

기본 설정 폴더는 `%LOCALAPPDATA%\RelayDesk`다. UI를 시험하거나 장치 구성을 따로 관리하려면 별도 폴더를 지정한다. 같은 작업 공간은 한 번에 한 인스턴스가 사용한다.

```powershell
.\artifacts\RelayDesk-win-x64\RelayDesk.exe --workspace ".\artifacts\demo-workspace"
```

연결·전송 실패 원인은 해당 작업 화면에 표시한다. 앱 오류를 조사할 때는 사용한 설정 폴더의 `logs\errors.log`에서 예외 형식과 호출 스택을 확인한다.

## 변경 후 검사하기

기본 검사는 Release 빌드 후 격리된 Windows 데스크톱에서 UI와 저장소, RDP 연결 실패 후 복구를 점검한다.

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
