//! UDP의 데이터 통로에 싣는 이진 메시지. 영상과 소리는 WebRTC의 매체 통로를 쓴다.
//! 각 메시지의 첫 바이트가 종류다.

use std::time::Instant;

use crate::WireError;
use crate::input::{InputState, SILENCE_RELEASE};
use crate::wire::Reader;

/// 우선순위 순서. 회선이 나쁘면 화면부터 줄이고 입력은 끝까지 보낸다.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum DataChannel {
    /// 키, 마우스, 패드, 진동. 순서 보장 없음, 재전송 없음.
    Input,
    /// 커서 모양과 위치. 순서 보장.
    Cursor,
}

impl DataChannel {
    pub fn ordered_and_reliable(self) -> bool {
        matches!(self, Self::Cursor)
    }
}

/// 전송 우선순위(작을수록 먼저). 파일은 별도 TCP 연결이라 4.
pub const PRIORITY_INPUT: u8 = 1;
pub const PRIORITY_AUDIO: u8 = 2;
pub const PRIORITY_SCREEN_AND_CURSOR: u8 = 3;
pub const PRIORITY_FILE: u8 = 4;

pub const MAX_CURSOR_SIDE: u16 = 256;

/// 게임패드의 현재 상태. 단추 비트는 XInput의 `wButtons`와 같고, 번호는 1부터.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Gamepad {
    pub pad: u8,
    pub seq: u64,
    pub buttons: u16,
    pub left_x: i16,
    pub left_y: i16,
    pub right_x: i16,
    pub right_y: i16,
    pub left_trigger: u8,
    pub right_trigger: u8,
}

/// 패드 하나의 최신 상태. 번호가 더 큰 것만 받고, 1초 무신호면 중립.
#[derive(Debug, Default)]
pub struct GamepadReceiver {
    state: Gamepad,
    last_packet: Option<Instant>,
}

impl GamepadReceiver {
    pub fn apply(&mut self, new: Gamepad, now: Instant) -> Option<Gamepad> {
        if new.seq <= self.state.seq {
            return None;
        }
        (self.state, self.last_packet) = (new, Some(now));
        Some(new)
    }

    pub fn check_silence(&mut self, now: Instant) -> Option<Gamepad> {
        let silent = self
            .last_packet
            .is_some_and(|t| now.saturating_duration_since(t) >= SILENCE_RELEASE);
        if !silent {
            return None;
        }
        self.last_packet = None;
        self.state = Gamepad {
            pad: self.state.pad,
            seq: self.state.seq,
            ..Gamepad::default()
        };
        Some(self.state)
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum InputPacket {
    State(InputState),
    Gamepad(Gamepad),
    /// 본체에서 노트북으로.
    Rumble {
        pad: u8,
        low: u8,
        high: u8,
    },
}

impl InputPacket {
    pub fn encode(&self) -> Vec<u8> {
        let mut out = Vec::new();
        match self {
            Self::State(state) => {
                out.push(1);
                state.encode_into(&mut out);
            }
            Self::Gamepad(g) => {
                out.extend_from_slice(&[2, g.pad]);
                out.extend_from_slice(&g.seq.to_be_bytes());
                out.extend_from_slice(&g.buttons.to_be_bytes());
                for axis in [g.left_x, g.left_y, g.right_x, g.right_y] {
                    out.extend_from_slice(&axis.to_be_bytes());
                }
                out.extend_from_slice(&[g.left_trigger, g.right_trigger]);
            }
            Self::Rumble { pad, low, high } => out.extend_from_slice(&[3, *pad, *low, *high]),
        }
        out
    }

    pub fn decode(data: &[u8]) -> Result<Self, WireError> {
        let mut r = Reader::new(data);
        let packet = match r.u8()? {
            1 => Self::State(InputState::decode_from(&mut r)?),
            2 => Self::Gamepad(Gamepad {
                pad: r.u8()?,
                seq: r.u64()?,
                buttons: r.u16()?,
                left_x: r.i16()?,
                left_y: r.i16()?,
                right_x: r.i16()?,
                right_y: r.i16()?,
                left_trigger: r.u8()?,
                right_trigger: r.u8()?,
            }),
            3 => Self::Rumble {
                pad: r.u8()?,
                low: r.u8()?,
                high: r.u8()?,
            },
            kind => return Err(WireError::UnknownKind(kind)),
        };
        r.end()?;
        Ok(packet)
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CursorPacket {
    Position {
        screen: u8,
        x: u16,
        y: u16,
        visible: bool,
        shape: u32,
    },
    /// RGBA, 가로 × 세로 × 4 바이트.
    Shape {
        shape: u32,
        width: u16,
        height: u16,
        hot_x: u16,
        hot_y: u16,
        rgba: Vec<u8>,
    },
}

impl CursorPacket {
    pub fn encode(&self) -> Vec<u8> {
        let mut out = Vec::new();
        match self {
            Self::Position {
                screen,
                x,
                y,
                visible,
                shape,
            } => {
                out.extend_from_slice(&[1, *screen]);
                out.extend_from_slice(&x.to_be_bytes());
                out.extend_from_slice(&y.to_be_bytes());
                out.push(u8::from(*visible));
                out.extend_from_slice(&shape.to_be_bytes());
            }
            Self::Shape {
                shape,
                width,
                height,
                hot_x,
                hot_y,
                rgba,
            } => {
                out.push(2);
                out.extend_from_slice(&shape.to_be_bytes());
                for n in [width, height, hot_x, hot_y] {
                    out.extend_from_slice(&n.to_be_bytes());
                }
                out.extend_from_slice(rgba);
            }
        }
        out
    }

    pub fn decode(data: &[u8]) -> Result<Self, WireError> {
        let mut r = Reader::new(data);
        let packet = match r.u8()? {
            1 => Self::Position {
                screen: r.u8()?,
                x: r.u16()?,
                y: r.u16()?,
                visible: r.u8()? != 0,
                shape: r.u32()?,
            },
            2 => {
                let shape = r.u32()?;
                let (width, height) = (r.u16()?, r.u16()?);
                let (hot_x, hot_y) = (r.u16()?, r.u16()?);
                if width > MAX_CURSOR_SIDE || height > MAX_CURSOR_SIDE {
                    return Err(WireError::TooLong);
                }
                let rgba = r
                    .bytes(usize::from(width) * usize::from(height) * 4)?
                    .to_vec();
                Self::Shape {
                    shape,
                    width,
                    height,
                    hot_x,
                    hot_y,
                    rgba,
                }
            }
            kind => return Err(WireError::UnknownKind(kind)),
        };
        r.end()?;
        Ok(packet)
    }
}
