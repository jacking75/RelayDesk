# Microsoft Store 등록

RelayDesk는 MSIX 패키지로 Microsoft Store에 올린다. 업로드한 패키지는 Store가 서명하므로 코드 서명 인증서를 따로 살 필요가 없다. 패키지에 .NET 11 런타임이 포함되므로 사용자는 런타임을 설치하지 않아도 된다.

| 순서 | 할 일 | 하는 곳 |
| --- | --- | --- |
| 1 | 앱 이름 예약, 패키지 ID 세 값을 매니페스트에 넣기 | Partner Center, 저장소 |
| 2 | 패키지 빌드와 로컬 시험 | 이 PC |
| 3 | 스크린샷 만들기 | 이 PC |
| 4 | 제출 정보 입력, 패키지 업로드, 제출 | Partner Center |

Partner Center 개발자 계정이 있어야 한다. 계정이 없으면 [개발자 계정 등록](https://learn.microsoft.com/windows/apps/get-started/sign-up)에서 개인 계정을 만든다. 개인 계정 등록비는 무료다.

## 1. 앱 이름 예약과 패키지 ID

`RelayDesk`는 다른 곳에서 이미 예약해 쓸 수 없어서 **RelayDesk Remote**로 예약했다(Store ID `9NF2B6ZZTZRS`). Store와 시작 메뉴에는 이 이름이 나오고, 앱 창 제목은 그대로 RelayDesk다.

예약한 앱의 **제품 관리 → 제품 ID** 페이지 값이 [AppxManifest.xml](../packaging/msix/AppxManifest.xml)에 들어 있다. 앱 이름을 바꾸면 Partner Center에서 새 이름을 예약하고 `DisplayName` 두 곳도 같이 바꾼다.

| 제품 ID 페이지 | AppxManifest.xml | 값 |
| --- | --- | --- |
| Package/Identity/Name | `<Identity Name="…"` | `jacking75.RelayDeskRemote` |
| Package/Identity/Publisher | `<Identity Publisher="…"` | `CN=E66A7C98-9426-41DB-9B55-AC993F05E1A3` |
| Package/Properties/PublisherDisplayName | `<PublisherDisplayName>` | `jacking75` |

Store 주소는 https://apps.microsoft.com/detail/9NF2B6ZZTZRS 이다. 인증을 통과해 공개되기 전에는 열리지 않는다.

## 2. 패키지 빌드

.NET 11 SDK와 Windows SDK가 필요하다. Windows SDK는 Visual Studio 설치 관리자의 **개별 구성 요소 → Windows 11 SDK**로 설치한다. 저장소 루트에서 실행한다.

```powershell
powershell -ExecutionPolicy Bypass -File tools\Build-StorePackage.ps1
```

`artifacts\msix\RelayDesk_1.0.0.0_x64.msix`가 만들어진다. 이 파일을 Partner Center에 올린다.

패키지 버전은 [RelayDesk.csproj](../src/RelayDesk/RelayDesk.csproj)의 `<Version>`에 `.0`을 붙인 값이다. Store는 버전의 네 번째 자리를 쓰지 못하게 하고, 업데이트를 올릴 때마다 이전보다 높은 버전을 요구한다. 로고 이미지는 `packaging\msix\Assets`에 있다. 앱 아이콘을 바꿨다면 `tools\New-StoreAssets.ps1`로 다시 만든다.

### 내 PC에서 먼저 실행해 보기

Windows **설정 → 시스템 → 고급**(이전 버전은 **개발자용**)에서 **개발자 모드**를 켠 상태에서 `-Register`를 붙이면 빌드한 패키지가 이 PC에 설치된다. 시작 메뉴의 **RelayDesk**로 실행한다.

```powershell
powershell -ExecutionPolicy Bypass -File tools\Build-StorePackage.ps1 -Register
```

다 봤으면 `Get-AppxPackage jacking75.RelayDeskRemote | Remove-AppxPackage`로 제거한다. 제거하면 시험 설치본의 장치 목록과 로그도 함께 지워진다. Store에서 설치한 것과 패키지 ID가 같으므로, Store 버전을 설치하기 전에 시험 설치본을 먼저 제거한다.

## 3. 스크린샷

데스크톱 스크린샷은 **1366×768 이상** PNG가 최소 1장 필요하고, 최대 10장까지 올릴 수 있다. `docs/images`의 기존 스크린샷은 1310×575라 쓸 수 없다.

검사 도구가 데모 SSH 서버를 띄우고 RelayDesk를 1920×1080으로 열어 4장을 만든다. 장치 이름과 주소, 파일은 모두 가짜다. 앱은 보이지 않는 별도 데스크톱에서 실행되므로 캡처하는 동안 마우스와 키보드를 그대로 써도 된다. 데모 서버에는 Python과 `asyncssh` 패키지가 필요하다.

```powershell
python -m venv artifacts\store-venv
artifacts\store-venv\Scripts\pip install asyncssh
dotnet run --project tests\RelayDesk.Checks -c Release -- --store-screenshots artifacts\store-venv\Scripts\python.exe tests\store_demo_server.py artifacts\store-screenshots
```

| 파일 | 장면 |
| --- | --- |
| `1-ssh-sftp.png` | SSH 터미널과 터미널 폴더를 따라가는 파일 탐색기 |
| `2-transfers.png` | 서버 로그와 전송 목록(완료 2건, 다운로드 진행 중 1건) |
| `3-quick-search.png` | Ctrl+K 빠른 검색 |
| `4-add-device.png` | 원격 화면용 Windows PC 추가 |

원격 화면(RDP) 장면은 실제 Windows PC가 있어야 해서 자동으로 만들지 않는다. 필요하면 창을 1920×1080 정도로 키워 직접 캡처하고, 실제 서버 주소나 계정이 보이지 않게 한다.

## 4. 제출 정보

Partner Center에서 **제출 시작**을 누르고 아래 항목을 채운다.

| 항목 | 입력할 내용 |
| --- | --- |
| 가격 및 사용 가능 여부 | 무료. 출시할 시장을 고른다. |
| 속성 | 범주는 **개발자 도구**. **개인정보처리방침 URL**은 필수다. 웹 사이트는 `https://github.com/jacking75/RelayDesk`, 지원 연락처는 `https://github.com/jacking75/RelayDesk/issues`를 넣는다. |
| 연령 등급 | 설문에 답하면 등급이 정해진다. RelayDesk에는 폭력 등 유해 콘텐츠, 사용자끼리 소통하는 기능, 앱 내 구매가 없다. |
| 패키지 | 2단계의 `.msix`를 끌어다 놓는다. 대상 장치는 **데스크톱**이다. |
| 스토어 목록 | 한국어 목록에 아래 문구와 3단계 스크린샷을 넣는다. |
| 제출 옵션 | **인증 참고 사항**과 `runFullTrust` 사용 이유를 아래 영문 그대로 넣는다. |

### 개인정보처리방침 URL

[PRIVACY.md](../PRIVACY.md)가 방침 본문이다. 저장소가 공개라 `main` 브랜치에 올라간 파일 주소를 그대로 입력한다.

```text
https://github.com/jacking75/RelayDesk/blob/main/PRIVACY.md
```

제출하기 전에 로그인하지 않은 브라우저 창에서 이 주소가 열리는지 확인한다.

## 등록 문구

### 설명

```text
RelayDesk는 원격 화면(RDP), SSH 터미널, SFTP 파일 탐색기를 한 창에 모은 원격 작업 공간입니다.

빌드 서버의 로그를 터미널에서 확인하고, 바로 옆 파일 탐색기에서 결과물을 내려받은 뒤, 같은 앱에서 QA PC의 원격 화면을 열 수 있습니다. 여러 원격 접속 프로그램을 오가지 않아도 됩니다.

• 폴더 연동을 켜면 파일 탐색기가 터미널의 현재 폴더를 따라갑니다. 탐색기에서 찾은 폴더는 '여기서 터미널'로 바로 엽니다.
• 로컬 파일을 끌어다 놓아 업로드하고, 전송 목록에서 진행률을 보며 취소하거나 다시 시도합니다.
• Ctrl+K로 장치를 찾고, 자주 쓰는 탭과 폴더는 작업 세트로 저장해 한 번에 다시 엽니다.
• 비밀번호는 Windows 자격 증명 관리자에 저장하고, SSH 첫 접속에서 서버의 호스트 키 지문을 확인합니다.

RelayDesk는 사용자가 등록한 PC와 서버에만 연결하며 사용 통계나 광고가 없습니다. 원격 PC에서 원격 데스크톱 또는 SSH 서비스가 켜져 있어야 합니다.
```

### 제품 기능

```text
RDP 원격 화면, SSH 터미널, SFTP 파일 탐색기를 탭으로 한 창에서 사용
터미널의 현재 폴더를 따라가는 파일 탐색기와 '여기서 터미널'
끌어다 놓기 업로드, 다운로드, 전송 진행률·취소·재시도
Ctrl+K 빠른 검색과 작업 세트로 자주 쓰는 화면을 한 번에 열기
Windows 자격 증명 관리자에 비밀번호 저장, SSH 호스트 키 지문 확인
원격 PC 자동 잠금 방지(장치별 설정, 기본값 꺼짐)
허용한 원격 화면만 AI 에이전트가 확인하거나 조작
```

### 검색어

`RDP`, `SSH`, `SFTP`, `원격 데스크톱`, `원격 접속`, `터미널`, `파일 전송`

### 이번 버전의 새로운 기능

```text
Microsoft Store 첫 출시 버전입니다.
```

### 인증 참고 사항

```text
RelayDesk connects to the user's own Windows PCs over RDP (port 3389) and to SSH servers over SSH/SFTP (port 22). No sign-in or account with the developer is required. The user interface is in Korean.

To test: start the app, select "+ 첫 장치 추가" (add first device), enter a display name and a reachable host. Choose "원격 화면 사용" (use remote desktop) with a Windows account for RDP, or "SSH / SFTP 사용" with an SSH account for the terminal and file browser. Without a reachable server, a connection attempt shows an error message and a retry screen, which is the expected behavior.
```

### runFullTrust 사용 이유

```text
RelayDesk is a .NET Windows Forms desktop app packaged as MSIX. It needs full trust to host the Windows Remote Desktop ActiveX control (mstscax.dll), to store and read connection passwords in Windows Credential Manager, to open TCP connections to RDP and SSH hosts that the user registers, and to provide a local named pipe and the RelayDesk.exe command-line alias for its optional, user-granted AI screen access feature.
```

## 업데이트 올리기

`RelayDesk.csproj`의 `<Version>`을 올리고 2단계로 다시 빌드한다. Partner Center에서 새 제출을 만들고 **패키지**에서 이전 패키지를 새 `.msix`로 바꾼 뒤 제출한다. 설치한 사용자에게는 Store가 자동으로 업데이트를 내려 준다.

## Store 설치본에서 달라지는 점

- **데이터 위치.** 장치 목록과 로그는 `%LOCALAPPDATA%\Packages\<패키지 패밀리 이름>\LocalState`에 저장되고, 앱을 제거하면 함께 지워진다. 처음 실행할 때 이 PC의 독립 실행 EXE가 저장한 장치 목록(`%LOCALAPPDATA%\RelayDesk\workspace.json`)을 복사해 온다. 비밀번호는 두 버전이 같은 Windows 자격 증명을 쓴다.
- **명령줄 실행.** 설치하면 `RelayDesk.exe`가 PATH에 등록된다. [RDP 스킬](../skill/relaydesk-rdp/SKILL.md)의 `Open`에서 `-App`을 생략할 수 있다. `--workspace` 옵션도 그대로 쓸 수 있다.
