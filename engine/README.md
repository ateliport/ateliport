# Ateliport 새 엔진 (Rust)

아직 만드는 중이며 배포되는 설치 파일에는 들어가지 않습니다.

| crate | 내용 |
|---|---|
| `ateli-proto` | 공통 규격: 제어 메시지, 입력, 데이터 통로, 파일 기록, 오류 번호, 조각 사이의 trait |
| `ateli-testkit` | 가짜 본체, 가짜 노트북, 가짜 화면·입력·모니터·통로. 암호화 없이 loopback에서만 동작 |

```powershell
cargo test --workspace
```

직접 붙여 보기: `cargo run -p ateli-testkit --bin fake-host`가 적는 주소를
`cargo run -p ateli-testkit --bin fake-laptop -- <주소>`에 넘깁니다.

## 규칙
- 규격은 `ateli-proto` 코드가 기준입니다. 바꾸려면 여기를 먼저 고치고 영향을 받는 작업에 알립니다.
- Sunshine, Moonlight, usbipd-win의 소스는 열지 않고 공식 문서만 봅니다.
- 참고한 문서와 라이브러리는 [THIRD_PARTY.md](THIRD_PARTY.md)에 적습니다.

## ateli-display

지금은 확인용 코드만 있습니다. `ateli-vdd-check list`는 화면 목록만 보여 주고,
`probe`는 가상 모니터를 껐다 켠 뒤 원래 배치로 되돌립니다(실제 모니터는 끄지 않음).

## ateli-capture, ateli-encode

지금은 확인용 코드만 있습니다. `ateli-nvenc-check`는 화면을 캡처해 NVIDIA에서 AV1로 압축해 보고,
두 화면 동시 압축 지연과 저속 설정의 전송량을 잽니다. 화면 배치와 드라이버는 바꾸지 않습니다.
결과는 실행 파일 옆 `ateli-nvenc-out`에 남습니다. 인수는 `all`(기본), `info`, `capture`,
`parallel`, `lowrate`, `selftest`입니다.
