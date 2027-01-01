# engine/에서 쓰는 라이브러리와 참고한 문서

런처와 설치 파일의 목록은 저장소 최상위 `THIRD-PARTY.md`에 있습니다.
아래 라이브러리는 아직 배포되는 파일에 들어가지 않습니다. 버전은 `Cargo.lock`이 기준입니다.

## Rust 라이브러리

| 이름 | 라이선스 |
|---|---|
| serde, serde_core, serde_derive | MIT OR Apache-2.0 |
| serde_json, itoa | MIT OR Apache-2.0 |
| memchr | Unlicense OR MIT |
| zmij | MIT |
| windows-sys, windows-link | MIT OR Apache-2.0 |
| windows, windows-core 등 windows-* | MIT OR Apache-2.0 |
| proc-macro2, quote, syn (빌드할 때만) | MIT OR Apache-2.0 |
| unicode-ident (빌드할 때만) | (MIT OR Apache-2.0) AND Unicode-3.0 |

## 저장소에 옮겨 둔 코드

| 이름 | 버전 | 라이선스 | 쓰는 곳 |
|---|---|---|---|
| [FFmpeg/nv-codec-headers](https://github.com/FFmpeg/nv-codec-headers)의 `nvEncodeAPI.h` | n12.1.14.0 (NVENC API 12.1) | MIT (파일 머리말, Copyright NVIDIA Corporation) | `ateli-encode/src/sys.rs` |

NVIDIA Video Codec SDK 패키지는 받지도 배포하지도 않습니다. `nvEncodeAPI64.dll`은 사용자의
NVIDIA 드라이버에 있는 것을 불러옵니다. API 12.1은 Windows 드라이버 531.61 이상이 필요합니다.

## 자동 시험에서만 받는 것 (저장소와 배포 파일에 없음)

| 이름 | 버전 | 라이선스 | 쓰는 곳 |
|---|---|---|---|
| [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) | 25.7.23 (드라이버만) | MIT | 빌드 PC에서 가상 모니터 확인 |
| [nefcon](https://github.com/nefarius/nefcon) | 1.14.0 | MIT | 빌드 PC에 드라이버 설치 |

## 참고한 문서

- [IANA 서비스 이름과 포트 번호 목록](https://www.iana.org/assignments/service-names-port-numbers/service-names-port-numbers.csv): TCP·UDP 47700이 미할당 구간인지 확인
- [NVENC Video Encoder API Programming Guide](https://docs.nvidia.com/video-technologies/video-codec-sdk/13.0/nvenc-video-encoder-api-prog-guide): 세션, 텍스처 등록, 저지연 설정
- [SetDisplayConfig](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setdisplayconfig): 임시 배치, 모드 색인, 접근 권한
- Virtual Display Driver의 `Community Scripts/silent-install.ps1`과 `Driver.cpp`(태그 25.7.23): 설치 순서, 설정 파일 위치, EDID 번호
