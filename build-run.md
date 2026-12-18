# RelayDesk 빌드와 실행

## 내 PC에서 바로 실행

**Windows x64와 .NET 11 SDK x64**가 필요하다. 이 PC에서는 `F:\github\RelayDesk`에서 PowerShell을 열고 아래 명령을 실행한다. 필요한 패키지를 받고, 빌드하고, 앱을 여는 작업을 한 번에 한다.

```powershell
dotnet run --project src/RelayDesk -c Release
```

앱이 열리면 **＋ 첫 장치 추가**에서 연결할 PC를 등록한다. 이미 받은 `RelayDesk.exe`가 있다면 .NET 11 Desktop Runtime x64를 설치하고 EXE를 열면 된다. [첫 장치 연결 방법](README.md#처음-쓰는-방법)

## 다른 PC에 줄 EXE 만들기

앱을 배포할 때는 저장소 루트에서 아래 명령을 실행한다. Windows x64용 단일 EXE가 `artifacts\RelayDesk-win-x64\RelayDesk.exe`에 생성된다. 받는 PC에는 .NET 11 Desktop Runtime x64가 필요하다.

```powershell
dotnet publish src/RelayDesk -c Release -p:PublishProfile=Windows
```

## Microsoft Store 패키지 만들기

아래 명령은 .NET 런타임을 포함한 MSIX 패키지를 `artifacts\msix`에 만든다. Windows SDK가 필요하다. 업로드 전에 Partner Center의 패키지 ID를 매니페스트에 넣어야 한다. [Store 등록 절차](docs/microsoft-store.md)

```powershell
powershell -ExecutionPolicy Bypass -File tools\Build-StorePackage.ps1
```

## 코드 변경 후 확인하기

아래 명령은 격리된 Windows 데스크톱에서 UI, 저장, RDP 연결 실패 후 복구, AI 화면 공유 권한을 검사한다.

```powershell
dotnet run --project tests/RelayDesk.Checks -c Release
```

## RDP 에이전트 사용

- **이미 열린 화면 확인.** RDP 탭을 표시한 상태에서 **세션 설정 → AI 화면 확인 허용**을 누른다. 완료하면 **AI 화면 공유 종료**를 누른다.
- **새로 접속해 확인하거나 조작.** 에이전트에 `RelayDesk.exe` 경로와 원격 PC, 할 일을 알려 주고(Store 설치본은 `RelayDesk.exe`가 PATH에 있어 경로를 생략할 수 있다) [RDP 스킬](skill/relaydesk-rdp/SKILL.md)을 사용하게 한다. 새 연결은 NLA를 사용하며, 같은 원격 Windows 계정에 다른 사람이 접속 중이면 서버 정책에 따라 그 연결이 전환될 수 있다.

## 설정과 오류 로그

기본 설정과 로그는 `%LOCALAPPDATA%\RelayDesk`에 있다. Microsoft Store 설치본은 `%LOCALAPPDATA%\Packages\<패키지 패밀리 이름>\LocalState`를 쓴다. 별도 장치 목록으로 시험하려면 EXE를 열 때 `--workspace ".\artifacts\demo-workspace"`를 붙인다. 일반 앱 오류는 해당 작업 공간의 `logs\errors.log`에서, AI 전용 연결 오류는 기본 폴더의 같은 파일에서 확인한다.
