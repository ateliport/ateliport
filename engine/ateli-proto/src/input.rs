//! 입력은 누름과 뗌이 아니라 지금 눌린 상태 전체를 보낸다.
//! 키 번호는 Windows 가상 키 코드(0-255), 마우스 단추는 256부터.
//! 번호와 누적값은 세션마다 0에서 시작하고, 받는 쪽도 세션마다 새로 만든다.

use std::time::{Duration, Instant};

use crate::WireError;
use crate::wire::Reader;

pub const MOUSE_LEFT: u16 = 256;
pub const MOUSE_RIGHT: u16 = 257;
pub const MOUSE_MIDDLE: u16 = 258;
pub const MOUSE_X1: u16 = 259;
pub const MOUSE_X2: u16 = 260;
pub const MAX_CHANGES: usize = 8;

/// 상태가 바뀐 뒤 다시 보내는 간격과 횟수.
pub const REPEAT_AFTER_CHANGE: Duration = Duration::from_millis(20);
pub const REPEATS_AFTER_CHANGE: u8 = 2;
/// 눌려 있는 동안 반복하는 간격.
pub const REPEAT_WHILE_HELD: Duration = Duration::from_millis(50);
/// 이 시간 동안 묶음이 없으면 모든 키를 뗀다(게임패드는 중립).
pub const SILENCE_RELEASE: Duration = Duration::from_millis(1000);

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Change {
    pub no: u32,
    pub code: u16,
    pub down: bool,
}

/// 한 묶음.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct InputState {
    pub seq: u64,
    pub keys: [u8; 32],
    /// 비트 0-4: 왼쪽, 오른쪽, 가운데, X1, X2.
    pub buttons: u8,
    /// 휠과 움직인 양은 누적값(넘치면 돌아간다).
    pub wheel_vertical: i32,
    pub wheel_horizontal: i32,
    pub screen: u8,
    /// 화면 안의 위치, 0-65535로 정규화.
    pub x: u16,
    pub y: u16,
    /// 가속을 적용하지 않은 움직인 양의 누적값.
    pub move_x: i32,
    pub move_y: i32,
    /// 최근 변화(오래된 것부터). 짧게 눌렀다 뗀 키를 놓치지 않으려는 것.
    pub changes: Vec<Change>,
}

fn bit(state: &InputState, code: u16) -> bool {
    match code {
        0..=255 => state.keys[usize::from(code / 8)] & (1 << (code % 8)) != 0,
        256..=260 => state.buttons & (1 << (code - 256)) != 0,
        _ => false,
    }
}

fn set_bit(state: &mut InputState, code: u16, down: bool) {
    let (byte, mask) = match code {
        0..=255 => (&mut state.keys[usize::from(code / 8)], 1u8 << (code % 8)),
        256..=260 => (&mut state.buttons, 1u8 << (code - 256)),
        _ => return,
    };
    if down {
        *byte |= mask;
    } else {
        *byte &= !mask;
    }
}

impl InputState {
    pub fn is_down(&self, code: u16) -> bool {
        bit(self, code)
    }

    pub fn anything_held(&self) -> bool {
        self.buttons != 0 || self.keys != [0; 32]
    }

    pub(crate) fn encode_into(&self, out: &mut Vec<u8>) {
        out.extend_from_slice(&self.seq.to_be_bytes());
        out.extend_from_slice(&self.keys);
        out.push(self.buttons);
        out.extend_from_slice(&self.wheel_vertical.to_be_bytes());
        out.extend_from_slice(&self.wheel_horizontal.to_be_bytes());
        out.push(self.screen);
        out.extend_from_slice(&self.x.to_be_bytes());
        out.extend_from_slice(&self.y.to_be_bytes());
        out.extend_from_slice(&self.move_x.to_be_bytes());
        out.extend_from_slice(&self.move_y.to_be_bytes());
        let skip = self.changes.len().saturating_sub(MAX_CHANGES);
        out.push((self.changes.len() - skip) as u8);
        for c in &self.changes[skip..] {
            out.extend_from_slice(&c.no.to_be_bytes());
            out.extend_from_slice(&c.code.to_be_bytes());
            out.push(u8::from(c.down));
        }
    }

    pub(crate) fn decode_from(r: &mut Reader<'_>) -> Result<Self, WireError> {
        let mut state = InputState {
            seq: r.u64()?,
            keys: r.array()?,
            buttons: r.u8()?,
            wheel_vertical: r.i32()?,
            wheel_horizontal: r.i32()?,
            screen: r.u8()?,
            x: r.u16()?,
            y: r.u16()?,
            move_x: r.i32()?,
            move_y: r.i32()?,
            changes: Vec::new(),
        };
        let count = usize::from(r.u8()?);
        if count > MAX_CHANGES {
            return Err(WireError::BadValue("change count"));
        }
        for _ in 0..count {
            let change = Change {
                no: r.u32()?,
                code: r.u16()?,
                down: r.u8()? != 0,
            };
            if change.code > MOUSE_X2 {
                return Err(WireError::BadValue("key code"));
            }
            state.changes.push(change);
        }
        Ok(state)
    }
}

/// 노트북 쪽: 상태를 모으고, 언제 보낼지 정한다.
#[derive(Debug, Default)]
pub struct InputSender {
    state: InputState,
    next_change: u32,
    changed: bool,
    repeats_left: u8,
    last_sent: Option<Instant>,
}

impl InputSender {
    pub fn set(&mut self, code: u16, down: bool) {
        if code > MOUSE_X2 || bit(&self.state, code) == down {
            return;
        }
        set_bit(&mut self.state, code, down);
        self.next_change += 1;
        if self.state.changes.len() == MAX_CHANGES {
            self.state.changes.remove(0);
        }
        self.state.changes.push(Change {
            no: self.next_change,
            code,
            down,
        });
        self.changed = true;
    }

    /// 원격 창이 초점을 잃으면 부른다.
    pub fn release_all(&mut self) {
        for code in 0..=MOUSE_X2 {
            self.set(code, false);
        }
    }

    pub fn move_by(&mut self, dx: i32, dy: i32) {
        self.state.move_x = self.state.move_x.wrapping_add(dx);
        self.state.move_y = self.state.move_y.wrapping_add(dy);
        self.changed = true;
    }

    pub fn move_to(&mut self, screen: u8, x: u16, y: u16) {
        (self.state.screen, self.state.x, self.state.y) = (screen, x, y);
        self.changed = true;
    }

    pub fn wheel(&mut self, vertical: i32, horizontal: i32) {
        self.state.wheel_vertical = self.state.wheel_vertical.wrapping_add(vertical);
        self.state.wheel_horizontal = self.state.wheel_horizontal.wrapping_add(horizontal);
        self.changed = true;
    }

    /// 지금 보내야 하면 묶음을 돌려준다. 몇 ms마다 부른다.
    pub fn poll(&mut self, now: Instant) -> Option<InputState> {
        let since = self.last_sent.map(|t| now.saturating_duration_since(t));
        let due = if self.changed {
            self.repeats_left = REPEATS_AFTER_CHANGE;
            true
        } else if self.repeats_left > 0 {
            let due = since.is_none_or(|s| s >= REPEAT_AFTER_CHANGE);
            if due {
                self.repeats_left -= 1;
            }
            due
        } else {
            self.state.anything_held() && since.is_none_or(|s| s >= REPEAT_WHILE_HELD)
        };
        if !due {
            return None;
        }
        self.changed = false;
        self.last_sent = Some(now);
        self.state.seq += 1;
        Some(self.state.clone())
    }
}

/// 본체에서 재현할 동작. 커서가 숨겨져 있으면 `MoveBy`, 보이면 `MoveTo`를 쓴다.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum InputAction {
    Key { code: u16, down: bool },
    MoveBy { dx: i32, dy: i32 },
    MoveTo { screen: u8, x: u16, y: u16 },
    Wheel { vertical: i32, horizontal: i32 },
}

/// 본체 쪽: 번호가 더 큰 묶음만 적용하고 달라진 키만 처리한다.
#[derive(Debug, Default)]
pub struct InputReceiver {
    state: InputState,
    last_change: u32,
    last_packet: Option<Instant>,
}

impl InputReceiver {
    pub fn apply(&mut self, new: &InputState, now: Instant) -> Vec<InputAction> {
        let mut out = Vec::new();
        if new.seq <= self.state.seq {
            return out;
        }
        self.last_packet = Some(now);
        // 누른 자리가 맞도록 움직임을 먼저 적용한다.
        let dx = new.move_x.wrapping_sub(self.state.move_x);
        let dy = new.move_y.wrapping_sub(self.state.move_y);
        if (dx, dy) != (0, 0) {
            out.push(InputAction::MoveBy { dx, dy });
        }
        if (new.screen, new.x, new.y) != (self.state.screen, self.state.x, self.state.y) {
            out.push(InputAction::MoveTo {
                screen: new.screen,
                x: new.x,
                y: new.y,
            });
        }
        for change in &new.changes {
            if change.no > self.last_change {
                self.last_change = change.no;
                self.press(change.code, change.down, &mut out);
            }
        }
        for code in 0..=MOUSE_X2 {
            self.press(code, bit(new, code), &mut out);
        }
        let vertical = new.wheel_vertical.wrapping_sub(self.state.wheel_vertical);
        let horizontal = new
            .wheel_horizontal
            .wrapping_sub(self.state.wheel_horizontal);
        if (vertical, horizontal) != (0, 0) {
            out.push(InputAction::Wheel {
                vertical,
                horizontal,
            });
        }
        let (keys, buttons) = (self.state.keys, self.state.buttons);
        self.state = InputState {
            keys,
            buttons,
            changes: Vec::new(),
            ..new.clone()
        };
        out
    }

    fn press(&mut self, code: u16, down: bool, out: &mut Vec<InputAction>) {
        if code <= MOUSE_X2 && bit(&self.state, code) != down {
            set_bit(&mut self.state, code, down);
            out.push(InputAction::Key { code, down });
        }
    }

    /// 1초 동안 묶음이 없으면 모든 키를 뗀다.
    pub fn check_silence(&mut self, now: Instant) -> Vec<InputAction> {
        match self.last_packet {
            Some(t) if now.saturating_duration_since(t) >= SILENCE_RELEASE => self.release_all(),
            _ => Vec::new(),
        }
    }

    /// 연결이 끊기거나 정리할 때.
    pub fn release_all(&mut self) -> Vec<InputAction> {
        let mut out = Vec::new();
        for code in 0..=MOUSE_X2 {
            self.press(code, false, &mut out);
        }
        out
    }
}
