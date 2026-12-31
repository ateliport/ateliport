//! 연결 상태, 정리 순서, 노트북 단축키, 공통 시간.

use std::time::Duration;

/// 상태는 여섯 가지만. 모든 상태에 제한 시간이 있고(값은 각 담당이 정한다),
/// 지나면 정리 중을 거쳐 꺼짐으로 돌아간다.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ConnectionState {
    Off,
    Searching,
    Preparing,
    Connected,
    Recovering,
    CleaningUp,
}

impl ConnectionState {
    pub fn on_timeout(self) -> Self {
        match self {
            Self::Off | Self::CleaningUp => Self::Off,
            _ => Self::CleaningUp,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CleanupStep {
    ReleaseKeys,
    DetachUsb,
    RestoreDisplays,
    StopProcesses,
}

pub const CLEANUP_ORDER: [CleanupStep; 4] = [
    CleanupStep::ReleaseKeys,
    CleanupStep::DetachUsb,
    CleanupStep::RestoreDisplays,
    CleanupStep::StopProcesses,
];

/// 모든 단계를 순서대로 한다. 한 단계가 실패해도 다음으로 간다. 실패한 단계를 돌려준다.
pub fn clean_up<E>(mut step: impl FnMut(CleanupStep) -> Result<(), E>) -> Vec<(CleanupStep, E)> {
    CLEANUP_ORDER
        .into_iter()
        .filter_map(|s| step(s).err().map(|e| (s, e)))
        .collect()
}

/// Ctrl+Alt+Shift와 함께 누르며 본체로 보내지 않는 키(Windows 가상 키 코드).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum LocalShortcut {
    Quit,
    Minimize,
    MouseMode,
    LinkStatus,
}

impl LocalShortcut {
    pub fn from_key(code: u16) -> Option<Self> {
        match u8::try_from(code).ok()? {
            b'Q' => Some(Self::Quit),
            b'D' => Some(Self::Minimize),
            b'M' => Some(Self::MouseMode),
            b'S' => Some(Self::LinkStatus),
            _ => None,
        }
    }
}

/// 연결이 끊긴 뒤 본체 모니터 배치를 유지하는 시간.
pub const DISPLAY_GRACE: Duration = Duration::from_secs(5 * 60);
/// 가상 모니터의 첫 캡처를 기다리는 시간.
pub const DISPLAY_CONFIRM: Duration = Duration::from_secs(5);
/// 캡처가 이 안에 돌아오지 않으면 엔진을 다시 시작한다.
pub const CAPTURE_RECOVER: Duration = Duration::from_secs(5);
/// 엔진 신호가 이만큼 없으면 배치를 되돌린다.
pub const ENGINE_SILENCE: Duration = Duration::from_secs(10);
pub const STATS_EVERY: Duration = Duration::from_secs(1);
