# Ateliport

노트북에서 집이나 작업실의 Windows PC(본체)를 원격으로 쓰는 런처입니다. [Moonlight](https://github.com/moonlight-stream/moonlight-qt)와 [Sunshine](https://github.com/LizardByte/Sunshine)으로 화면을, [Tailscale](https://tailscale.com/)로 연결을 맡기고, 노트북에 꽂은 USB 장치를 본체로 넘겨 펜 타블렛의 필압까지 쓸 수 있게 합니다.

*A Windows launcher (Korean, with English labels) that sets up Tailscale, Sunshine and Moonlight between two PCs and lends USB devices such as pen tablets from the laptop to the desktop.*

- 받는 곳: <https://ateliport.github.io/>
- 설치와 사용법: [docs/INSTALL_KO.md](docs/INSTALL_KO.md)
- 기능별 명령, 권한, 저장 위치, 확인 수준: [docs/FEATURES.md](docs/FEATURES.md)

## 하는 일
- 필요한 프로그램의 설치와 설정을 순서대로 안내하고, 런처가 바꾼 것을 되돌립니다.
- 버튼 하나로 원격을 시작하고, 끝나면 USB 공유를 끕니다.
- 고른 USB 장치만 본체로 넘깁니다. 한 번 골라 두면 뽑았다 꽂아도 다시 연결합니다.
- 어디에서 막혔는지 연결 진단으로 보여 줍니다.

## 빌드
Windows 10/11 x64와 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)가 필요합니다(10.0.405로 확인).

```powershell
dotnet build App
```

```powershell
dotnet test Tests
```

테스트는 가짜 PC와 가짜 USB 서버로 돌고, 실제 서비스, 방화벽, 드라이버, 설정 폴더를 바꾸지 않습니다.

### 설치 파일 만들기
[Inno Setup 7](https://jrsoftware.org/isinfo.php)이 필요합니다(7.1.1로 확인). 결과는 `publish\Ateliport-Setup-<버전>.exe`이고, 버전은 `Directory.Build.props`에서 정합니다. 만들기만 하고 설치하지는 않습니다.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File installer\build.ps1
```

## 구조
- `Core/` 판단 로직. Windows를 직접 건드리지 않고 `ISystemProbe` 같은 인터페이스로만 읽습니다.
- `Adapters/` 실제 Windows에서 읽고 실행하는 코드.
- `App/` WPF 화면.
- `Tests/`, `FakeUsb/` 가짜 PC로 하는 테스트와, 테스트에서 usbip.exe·usbipd.exe 대신 도는 프로그램.
- `installer/`, `tools/` 설치 파일, 라이선스 고지와 아이콘 만들기, 개인 정보 검사.

## 확인한 환경
- Windows 11 PC 두 대(x64), 펜 타블렛 Wacom Intuos S, Sunshine 2026.516.143833.
- USB 전달은 usbipd-win 5.3.0(노트북)과 usbip-win2 0.9.8.1(본체)에 맞췄습니다. 자동 페어링은 위의 Sunshine 버전에서만 합니다.

## 알려진 제한
- USB 전달은 타블렛에 맞춰 만들었습니다. 다른 장치는 안 될 수도 있습니다. 듀얼센스는 '장치 추가'로 처음 등록한 직후에만 듀얼센스로 잡혔고, 다시 꽂거나 원격을 다시 시작하면 DualShock으로 잡힙니다. 게임 패드는 고르지 않아도 Moonlight가 보냅니다.
- 런처의 버튼으로 usbipd-win과 usbip-win2를 처음 설치하는 길은 가짜 시스템으로만 시험했습니다.
- 느린 회선(휴대폰 핫스팟)에서의 USB 전달은 확인하지 못했습니다.
- 코드 서명이 없어 설치할 때 Windows 경고가 뜹니다. ARM PC에는 설치되지 않습니다. 자동 업데이트는 없습니다.
- 본체의 Ateliport가 켜져 있는 동안에만 USB 장치를 받습니다. 본체의 모니터는 고를 수 없습니다.

## 라이선스
Ateliport의 코드는 [MIT License](LICENSE)입니다. 함께 들어가는 라이브러리와 글꼴, 따로 설치되는 프로그램의 라이선스는 [THIRD-PARTY.md](THIRD-PARTY.md)에 있습니다. usbipd-win, usbip-win2, Moonlight, Sunshine, Tailscale의 코드는 들어 있지 않고, 별도 프로그램으로 설치해 실행만 합니다. 이 프로젝트들과 제휴하거나 보증을 받은 것은 아닙니다.
