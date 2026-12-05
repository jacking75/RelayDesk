# <img src="docs/images/relaydesk.png" width="42" height="42" alt=""> RelayDesk

RelayDesk는 **원격 화면(RDP), 터미널(SSH), 파일 탐색기(SFTP)를 한곳에 모은 Windows 앱**이다. 빌드 서버의 로그를 확인하고 바로 옆에서 결과물을 내려받은 뒤, 같은 앱에서 QA PC의 원격 화면을 열 수 있다.

## 처음 쓰는 방법

1. **앱 실행.** Windows x64에서 `RelayDesk.exe`를 실행한다. 배포본에는 실행할 PC의 .NET 11 Desktop Runtime x64가 필요하다. 빌드 도구가 설치돼 있다면 저장소 루트에서 `dotnet run --project src/RelayDesk -c Release`로 바로 시작할 수 있다. [빌드 도구와 EXE 만드는 방법](build-run.md)
2. **장치 등록.** **＋ 첫 장치 추가**에서 표시 이름과 호스트 이름 또는 IP를 입력한다. 서버에서 사용할 서비스가 활성화돼 있어야 한다.

   | 하고 싶은 일 | 장치 등록과 연결 |
   | --- | --- |
   | Windows 화면 열기 | **Windows** 프로필에서 **원격 화면 사용**을 켠다. **Windows 계정**을 입력하고 **원격 화면 → 원격 화면 연결**을 누른다. 기본 포트는 `3389`다. |
   | 터미널 또는 파일 열기 | **SSH / SFTP 사용**을 켜고 **SSH 계정**을 입력한다. **SSH 터미널 → 연결** 또는 **파일**을 연다. 기본 포트는 `22`다. |

   원격 화면만 쓸 때는 **SSH / SFTP 사용**을 끈다. SSH 첫 접속에서는 서버의 호스트 키 지문을 확인한다.
3. **다음에도 이어서 작업.** `Ctrl+K`로 장치를 찾고, 자주 쓰는 탭과 폴더는 **현재 세트 저장**으로 묶어 둔다. 나중에 **작업 세트**에서 불러온다.

## 같은 창에서 로그와 파일 다루기

**폴더 연동**을 켜면 파일 탐색기가 셸에서 보고하는 경로를 따라간다. 탐색기에서 먼저 폴더를 찾았다면 **여기서 터미널**을 누른다.

![빌드 결과를 확인한 SSH 터미널과 같은 디렉터리의 SFTP 파일 탐색기](docs/images/ssh-workspace.png)

파일을 선택하고 **다운로드**를 누르거나, 로컬 파일을 탐색기로 끌어다 놓아 업로드한다. 왼쪽 **전송**에서 진행률을 보고 취소하거나 다시 시도할 수 있다.

![SFTP 업로드 완료 상태와 업로드한 release-notes.md 파일](docs/images/sftp-transfer.png)

## AI에게 원격 화면 확인이나 조작 맡기기

이미 열린 RDP 탭은 **세션 설정 → AI 화면 확인 허용**으로 공유한다. 클릭이나 한글 입력을 맡기면 에이전트가 로컬 RelayDesk에서 전용 RDP 연결을 열어 처리한다. 원격 PC는 일반 RDP로 접속할 수 있으면 되고, 내 PC의 키보드와 마우스로 다른 앱을 계속 쓸 수 있다. [에이전트 실행 가이드](build-run.md#rdp-에이전트-사용) · [에이전트 스킬](skill/relaydesk-rdp/SKILL.md)

[설계 명세](docs_working/RelayDesk-Design.md) · [검증 결과](docs_working/RelayDesk-Validation.md) · [대화형 목업](docs_working/RelayDesk-Windows.html) · [MIT 라이선스](LICENSE)
