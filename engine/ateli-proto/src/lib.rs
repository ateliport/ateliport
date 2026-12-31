//! Ateliport 공통 규격. 이 코드가 기준이며, 바꾸려면 0번 스레드에서 고친다.
//! 시간과 크기는 제안값이고 측정한 값이 아니다.

pub mod api;
pub mod channel;
pub mod error;
pub mod file;
pub mod frame;
pub mod input;
pub mod message;
pub mod session;
mod wire;

pub use error::ErrorCode;
pub use message::{Envelope, Message, Version};
pub use wire::WireError;

/// 이 빌드의 규격 버전. 주 숫자가 같으면 서로 연결한다.
pub const PROTOCOL_VERSION: Version = Version { major: 1, minor: 0 };

/// 제어와 파일 연결(TLS)이 함께 쓰는 TCP 포트.
/// IANA 미할당 구간(47625-47805)이고 Sunshine(47984-48010), usbipd(3240),
/// Windows 동적 포트(49152-)와 겹치지 않는다.
pub const TCP_PORT: u16 = 47700;
/// 영상, 소리, 입력(DTLS)이 쓰는 UDP 포트.
pub const UDP_PORT: u16 = 47700;
/// 방화벽이 허용하는 유일한 원격 주소 대역(Tailscale).
pub const FIREWALL_REMOTE_RANGES: [&str; 2] = ["100.64.0.0/10", "fd7a:115c:a1e0::/48"];
