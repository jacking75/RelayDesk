# RelayDesk 개인정보처리방침

시행일: 2026년 12월 18일

RelayDesk는 사용자가 등록한 원격 PC와 서버에 RDP, SSH, SFTP로 연결하는 Windows 앱이다. 개발자는 사용자의 정보를 수집하거나 전송받지 않는다. 앱에는 광고, 사용 통계, 원격 측정(telemetry) 기능이 없다.

## 이 PC에 저장하는 정보

| 정보 | 저장 위치 |
| --- | --- |
| 장치 표시 이름, 호스트 이름 또는 IP, 포트, 계정 이름, SSH 개인 키 파일 경로, 확인한 SSH 호스트 키 지문, 작업 세트, 사용자가 저장한 명령 기록, 창 위치 | 앱 데이터 폴더의 `workspace.json` |
| 비밀번호와 개인 키 암호 | Windows 자격 증명 관리자(`RelayDesk/`로 시작하는 항목) |
| 오류 진단 로그: 시각, 작업 이름, 예외 형식, 오류 코드, 호출 스택 | 앱 데이터 폴더의 `logs\errors.log` |

진단 로그에는 서버 응답, 명령 내용, 자격 증명, 파일 내용을 기록하지 않는다. 앱 데이터 폴더는 Microsoft Store 설치본에서 `%LOCALAPPDATA%\Packages\<패키지 이름>\LocalState`, 독립 실행 EXE에서 `%LOCALAPPDATA%\RelayDesk`다.

## 네트워크 연결

RelayDesk는 사용자가 등록하고 연결을 요청한 호스트에만 연결한다. 원격 화면, 터미널 입출력, 파일 전송 데이터는 해당 호스트와 이 PC 사이에서만 오간다. 개발자나 제3자의 서버로 정보를 보내지 않는다.

## AI 화면 확인 기능

사용자가 **AI 화면 확인 허용**을 누르거나 에이전트 스크립트로 전용 연결을 열 때만, 같은 Windows 사용자로 실행 중인 이 PC의 프로그램이 로컬 명명된 파이프를 통해 원격 화면 이미지를 받고 입력을 보낼 수 있다. RelayDesk는 이 이미지를 외부 AI 서비스로 보내지 않는다. 사용자가 실행한 에이전트가 이미지를 어디로 보내는지는 그 에이전트의 정책을 따른다.

## Microsoft Store

Microsoft Store로 설치하면 Microsoft가 설치 수와 앱 충돌 보고서 같은 집계 정보를 개발자에게 제공할 수 있다. 이 정보는 [Microsoft 개인정보처리방침](https://privacy.microsoft.com/privacystatement)에 따라 처리된다.

## 정보 삭제

앱에서 장치를 삭제하면 그 장치의 저장된 자격 증명도 삭제된다. Microsoft Store 설치본을 제거하면 앱 데이터 폴더가 함께 삭제된다. 남은 자격 증명은 Windows 자격 증명 관리자에서 `RelayDesk/`로 시작하는 항목을 지워서 삭제할 수 있다.

## 문의

개인정보 관련 문의: https://github.com/jacking75/RelayDesk/issues

---

# RelayDesk Privacy Policy

Effective date: December 18, 2026

RelayDesk is a Windows app that connects to PCs and servers the user registers, over RDP, SSH and SFTP. The developer does not collect or receive any user information. The app contains no advertising, usage analytics or telemetry.

**Stored on this PC.** Device display names, host names or IP addresses, ports, account names, SSH private key file paths, confirmed SSH host key fingerprints, work sets, saved command history and window position are kept in `workspace.json` in the app data folder. Passwords and key passphrases are kept in Windows Credential Manager under entries starting with `RelayDesk/`. A diagnostic log (`logs\errors.log`) records only time, operation, exception type, error code and stack trace. It never records server responses, commands, credentials or file contents. The app data folder is `%LOCALAPPDATA%\Packages\<package name>\LocalState` for the Microsoft Store version and `%LOCALAPPDATA%\RelayDesk` for the standalone EXE.

**Network.** RelayDesk connects only to hosts the user registers and asks to connect to. Remote screens, terminal input and output, and file transfers travel only between those hosts and this PC. Nothing is sent to the developer or to any third party.

**AI screen access.** Only after the user selects **AI 화면 확인 허용** (allow AI screen access), or opens a dedicated connection with the agent script, can a program running on this PC as the same Windows user receive remote screen images and send input through a local named pipe. RelayDesk does not send these images to any AI service. Where the user's own agent sends them is governed by that agent's policy.

**Microsoft Store.** For Store installs, Microsoft may provide the developer with aggregate data such as install counts and crash reports, handled under the [Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement).

**Deletion.** Removing a device in the app deletes its saved credentials. Uninstalling the Store version deletes the app data folder. Any remaining credentials can be removed in Windows Credential Manager by deleting entries that start with `RelayDesk/`.

**Contact.** Privacy questions: https://github.com/jacking75/RelayDesk/issues
