//! 제어 메시지. 모든 메시지에 `type`, `id`, `session`이 있고 답은 요청의 `id`를 돌려준다.
//! 모르는 메시지와 모르는 필드는 무시한다. 영상과 입력은 여기로 보내지 않는다.

use std::fmt;
use std::io::{self, Read, Write};
use std::str::FromStr;

use serde::{Deserialize, Serialize};

use crate::frame::{self, MAX_CONTROL};
use crate::{ErrorCode, WireError};

/// 클립보드 글자의 최대 크기(UTF-8 바이트).
pub const MAX_CLIPBOARD: usize = 48 * 1024;

/// `주.부` 버전.
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(into = "String", try_from = "String")]
pub struct Version {
    pub major: u16,
    pub minor: u16,
}

impl Version {
    pub fn compatible_with(self, other: Version) -> bool {
        self.major == other.major
    }
}

impl fmt::Display for Version {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{}.{}", self.major, self.minor)
    }
}

impl FromStr for Version {
    type Err = WireError;
    fn from_str(s: &str) -> Result<Self, WireError> {
        let bad = || WireError::BadValue("version");
        let (major, minor) = s.split_once('.').ok_or_else(bad)?;
        Ok(Version {
            major: major.parse().map_err(|_| bad())?,
            minor: minor.parse().map_err(|_| bad())?,
        })
    }
}

impl From<Version> for String {
    fn from(v: Version) -> String {
        v.to_string()
    }
}

impl TryFrom<String> for Version {
    type Error = WireError;
    fn try_from(s: String) -> Result<Self, WireError> {
        s.parse()
    }
}

/// 양쪽이 모두 지원하는 기능만 켠다.
pub fn common_features(mine: &[String], theirs: &[String]) -> Vec<String> {
    mine.iter()
        .filter(|f| theirs.contains(f))
        .cloned()
        .collect()
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ChannelRole {
    Control,
    File,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Codec {
    H264,
    Hevc,
    Av1,
    /// 시험 도구 전용(압축하지 않은 RGBA). 실제 본체와 노트북은 알리지 않는다.
    Raw,
    #[serde(other)]
    Unknown,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum Chroma {
    #[serde(rename = "420")]
    Yuv420,
    #[serde(rename = "444")]
    Yuv444,
    #[serde(other)]
    Unknown,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct CodecSupport {
    pub codec: Codec,
    pub chroma: Chroma,
}

/// 모니터 하나. `screen`은 0 또는 1. 위치는 Windows 가상 화면 좌표.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct DisplaySpec {
    pub screen: u8,
    pub width: u32,
    pub height: u32,
    pub x: i32,
    pub y: i32,
    pub refresh_hz: u32,
    pub scale_percent: u32,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum PairResult {
    Allowed,
    Denied,
    Timeout,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct UsbInterface {
    pub class: u8,
    pub subclass: u8,
    pub protocol: u8,
}

/// 장치 이름이 아니라 인터페이스를 보고 방식을 정한다.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct UsbDevice {
    pub bus_id: String,
    pub vendor_id: u16,
    pub product_id: u16,
    pub name: String,
    pub interfaces: Vec<UsbInterface>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum UsbMode {
    Block,
    SendFiles,
    Forward,
    VirtualPad,
    Experimental,
    AskOnce,
    #[serde(other)]
    Unknown,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum UsbState {
    Idle,
    Attaching,
    Attached,
    Failed,
    #[serde(other)]
    Unknown,
}

/// `path`는 보내는 폴더 기준의 상대 경로(`/` 구분). 받는 쪽이 이름을 검사한다.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct FileEntry {
    pub path: String,
    pub size: u64,
    pub modified_unix_ms: i64,
}

/// 이미 받은 조각. `ranges`는 [시작, 끝) 목록.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ReceivedChunks {
    pub file: u32,
    pub ranges: Vec<(u64, u64)>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct RejectedFile {
    pub file: u32,
    pub code: ErrorCode,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "snake_case")]
pub enum Message {
    Hello(Hello),
    HelloAck(Hello),
    PairRequest {
        name: String,
        fingerprint: String,
    },
    PairResult {
        result: PairResult,
    },
    SessionOpen {
        monitors: Vec<DisplaySpec>,
        /// 원하는 순서대로.
        codecs: Vec<CodecSupport>,
        /// "가져오기": 다른 노트북의 연결을 바꾼다(N04). 자동 연결은 false.
        take_over: bool,
        /// UDP 연결 제안. 내용은 `ateli-net`만 해석한다.
        udp_offer: String,
    },
    SessionReady {
        codec: CodecSupport,
        screens: Vec<u8>,
        udp_port: u16,
        /// UDP 연결 답. 내용은 `ateli-net`만 해석한다.
        udp_answer: String,
    },
    DisplaysSet {
        displays: Vec<DisplaySpec>,
    },
    DisplaysApplied {
        displays: Vec<DisplaySpec>,
    },
    QualityHint {
        screen: u8,
        stalled: bool,
        hidden: bool,
        precise_color: bool,
    },
    UsbOffer {
        device: UsbDevice,
    },
    UsbDecision {
        bus_id: String,
        mode: UsbMode,
    },
    UsbState {
        bus_id: String,
        state: UsbState,
        error: Option<ErrorCode>,
    },
    /// 목록이 64KB를 넘으면 나눠 보내고 마지막만 `more: false`.
    FileOffer {
        transfer_id: u64,
        files: Vec<FileEntry>,
        more: bool,
    },
    FileAccept {
        transfer_id: u64,
        free_bytes: u64,
        have: Vec<ReceivedChunks>,
        rejected: Vec<RejectedFile>,
        more: bool,
    },
    ClipboardSet {
        text: String,
        /// 처음 복사한 기기의 지문. 되돌려 보내기를 막는다.
        origin: String,
    },
    Stats {
        rtt_ms: u32,
        frame_age_ms: u32,
        fps: u32,
        kbps: u32,
        skipped: u32,
    },
    Error {
        code: ErrorCode,
        message: String,
        recoverable: bool,
    },
    Bye {
        reason: String,
    },
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Hello {
    pub version: Version,
    pub fingerprint: String,
    /// TCP 연결을 맺은 직후의 첫 메시지로 제어와 파일 연결을 구분한다.
    pub channel: ChannelRole,
    pub codecs: Vec<CodecSupport>,
    pub features: Vec<String>,
}

/// 이 버전이 아는 `type` 값.
pub const KNOWN_TYPES: &[&str] = &[
    "hello",
    "hello_ack",
    "pair_request",
    "pair_result",
    "session_open",
    "session_ready",
    "displays_set",
    "displays_applied",
    "quality_hint",
    "usb_offer",
    "usb_decision",
    "usb_state",
    "file_offer",
    "file_accept",
    "clipboard_set",
    "stats",
    "error",
    "bye",
];

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct Envelope {
    pub id: u64,
    /// 세션이 열리기 전에는 빈 문자열.
    pub session: String,
    #[serde(flatten)]
    pub body: Message,
}

#[derive(Debug, Clone, PartialEq)]
pub enum Received {
    Known(Envelope),
    /// 무시한다.
    Unknown,
}

impl Envelope {
    /// 64KB를 넘으면 보내지 않고 `TooLong`. 48KB 글자도 따옴표나 줄바꿈이 많으면
    /// JSON에서 늘어나 넘을 수 있으므로, 보내는 쪽은 이 오류를 사용자에게 알린다.
    pub fn encode(&self) -> Result<Vec<u8>, WireError> {
        if let Message::ClipboardSet { text, .. } = &self.body
            && text.len() > MAX_CLIPBOARD
        {
            return Err(WireError::TooLong);
        }
        let body = serde_json::to_vec(self).map_err(|_| WireError::BadValue("json"))?;
        if body.len() > MAX_CONTROL {
            return Err(WireError::TooLong);
        }
        Ok(body)
    }

    /// 깨진 JSON이나 빠진 필드는 오류(연결을 끊는다), 모르는 `type`은 `Unknown`.
    pub fn decode(body: &[u8]) -> Result<Received, WireError> {
        if body.len() > MAX_CONTROL {
            return Err(WireError::TooLong);
        }
        let value: serde_json::Value =
            serde_json::from_slice(body).map_err(|_| WireError::BadValue("json"))?;
        let kind = value.get("type").and_then(|t| t.as_str());
        let kind = kind.ok_or(WireError::BadValue("type"))?;
        if !value.get("id").is_some_and(|v| v.is_u64())
            || !value.get("session").is_some_and(|v| v.is_string())
        {
            return Err(WireError::BadValue("id or session"));
        }
        if !KNOWN_TYPES.contains(&kind) {
            return Ok(Received::Unknown);
        }
        let envelope: Envelope =
            serde_json::from_value(value).map_err(|_| WireError::BadValue("fields"))?;
        if let Message::ClipboardSet { text, .. } = &envelope.body
            && text.len() > MAX_CLIPBOARD
        {
            return Err(WireError::TooLong);
        }
        Ok(Received::Known(envelope))
    }

    pub fn write_to(&self, out: &mut impl Write) -> io::Result<()> {
        let body = self.encode().map_err(frame::invalid)?;
        frame::write_frame(out, &body, MAX_CONTROL)
    }
}

/// 다음으로 아는 메시지를 읽는다. 상대가 닫았으면 `Ok(None)`.
pub fn read_message(input: &mut impl Read) -> io::Result<Option<Envelope>> {
    loop {
        let Some(body) = frame::read_frame(input, MAX_CONTROL)? else {
            return Ok(None);
        };
        match Envelope::decode(&body).map_err(frame::invalid)? {
            Received::Known(envelope) => return Ok(Some(envelope)),
            Received::Unknown => {}
        }
    }
}
