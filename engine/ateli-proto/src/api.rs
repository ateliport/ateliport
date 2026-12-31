//! 조각 사이의 이음새. 각 스레드는 이 trait을 구현하거나 `ateli-testkit`의 가짜를 쓴다.
//! 스레드 모델을 정하지 않도록 모두 동기 함수다.

use std::fmt;
use std::time::Duration;

use crate::ErrorCode;
use crate::channel::DataChannel;
use crate::input::InputAction;
use crate::message::{Codec, DisplaySpec};

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ApiError {
    pub code: Option<ErrorCode>,
    pub message: String,
}

impl ApiError {
    pub fn new(message: impl Into<String>) -> Self {
        Self {
            code: None,
            message: message.into(),
        }
    }
}

impl fmt::Display for ApiError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self.code {
            Some(code) => write!(f, "{code:?}: {}", self.message),
            None => f.write_str(&self.message),
        }
    }
}

impl std::error::Error for ApiError {}

pub type ApiResult<T> = Result<T, ApiError>;

/// 압축한 화면 한 장.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct EncodedFrame {
    pub screen: u8,
    pub codec: Codec,
    pub keyframe: bool,
    /// 본체의 단조 시계, 마이크로초. 화면 나이를 잴 때 쓴다.
    pub capture_time_us: u64,
    pub data: Vec<u8>,
}

/// Opus 묶음 하나.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AudioPacket {
    pub capture_time_us: u64,
    pub data: Vec<u8>,
}

/// 화면 하나의 캡처와 압축(화면마다 하나씩, 독립).
pub trait ScreenSource {
    /// 새 화면이 없으면 `None`(정지 화면).
    fn next_frame(&mut self) -> ApiResult<Option<EncodedFrame>>;
    fn request_keyframe(&mut self);
    fn set_bitrate_kbps(&mut self, kbps: u32);
}

/// 노트북의 풀기와 표시.
pub trait FrameSink {
    fn present(&mut self, frame: EncodedFrame) -> ApiResult<()>;
}

/// 본체의 입력 재현.
pub trait InputInjector {
    fn inject(&mut self, action: InputAction) -> ApiResult<()>;
}

/// 본체의 모니터 배치.
pub trait DisplayController {
    /// 실제로 적용된 값을 돌려준다.
    fn apply(&mut self, displays: &[DisplaySpec]) -> ApiResult<Vec<DisplaySpec>>;
    fn restore(&mut self) -> ApiResult<()>;
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum TransportEvent {
    Frame(EncodedFrame),
    Audio(AudioPacket),
    Data(DataChannel, Vec<u8>),
}

/// UDP 쪽 통로. `ateli-net`이 구현한다.
pub trait Transport {
    /// 회선이 밀리면 대기열에 쌓지 않고 버릴 수 있다.
    fn send_frame(&mut self, frame: &EncodedFrame) -> ApiResult<()>;
    fn send_audio(&mut self, packet: &AudioPacket) -> ApiResult<()>;
    fn send_data(&mut self, channel: DataChannel, data: &[u8]) -> ApiResult<()>;
    /// `timeout`까지 기다려 하나를 돌려준다.
    fn poll(&mut self, timeout: Duration) -> ApiResult<Option<TransportEvent>>;
}
