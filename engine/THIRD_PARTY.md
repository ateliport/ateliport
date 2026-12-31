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
| proc-macro2, quote, syn (빌드할 때만) | MIT OR Apache-2.0 |
| unicode-ident (빌드할 때만) | (MIT OR Apache-2.0) AND Unicode-3.0 |

## 참고한 문서

- [IANA 서비스 이름과 포트 번호 목록](https://www.iana.org/assignments/service-names-port-numbers/service-names-port-numbers.csv): TCP·UDP 47700이 미할당 구간인지 확인
