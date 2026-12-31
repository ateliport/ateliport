//! 다른 스레드가 자기 조각만 가지고 시험할 수 있게 하는 가짜들.
//! **암호화가 없고 loopback에서만 동작한다.** 실제 TLS와 DTLS(str0m)는 `ateli-net`이 만든다.

mod fakes;
mod host;
mod laptop;
mod transport;

pub use fakes::{FakeDisplays, RecordingInjector, TestScreen, TestViewer, test_pattern};
pub use host::{HostReport, run_host};
pub use laptop::{LaptopConfig, LaptopReport, run_laptop};
pub use transport::LoopbackTransport;

/// 가짜 본체가 허용해 둔 가짜 지문.
pub const ALLOWED_FINGERPRINT: &str =
    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
