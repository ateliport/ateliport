use std::collections::BTreeSet;

use ateli_proto::api::*;
use ateli_proto::input::InputAction;
use ateli_proto::message::{Codec, DisplaySpec};

pub const TEST_WIDTH: u16 = 64;
pub const TEST_HEIGHT: u16 = 36;

/// 화면 번호와 장 번호로 정해지는 시험 화면: [번호 8][가로 2][세로 2][RGBA].
pub fn test_pattern(screen: u8, number: u64, width: u16, height: u16) -> Vec<u8> {
    let mut data = Vec::new();
    data.extend_from_slice(&number.to_be_bytes());
    data.extend_from_slice(&width.to_be_bytes());
    data.extend_from_slice(&height.to_be_bytes());
    for y in 0..height {
        for x in 0..width {
            let bar = (u64::from(x) + number) % u64::from(width);
            data.extend_from_slice(&[bar as u8 * 4, y as u8 * 7, screen * 200, 255]);
        }
    }
    data
}

/// `next_frame`을 부를 때마다 다음 장을 만든다.
pub struct TestScreen {
    screen: u8,
    number: u64,
    keyframe_wanted: bool,
}

impl TestScreen {
    pub fn new(screen: u8) -> Self {
        Self {
            screen,
            number: 0,
            keyframe_wanted: true,
        }
    }
}

impl ScreenSource for TestScreen {
    fn next_frame(&mut self) -> ApiResult<Option<EncodedFrame>> {
        self.number += 1;
        Ok(Some(EncodedFrame {
            screen: self.screen,
            codec: Codec::Raw,
            keyframe: std::mem::take(&mut self.keyframe_wanted),
            capture_time_us: self.number * 16_667,
            data: test_pattern(self.screen, self.number, TEST_WIDTH, TEST_HEIGHT),
        }))
    }
    fn request_keyframe(&mut self) {
        self.keyframe_wanted = true;
    }
    fn set_bitrate_kbps(&mut self, _kbps: u32) {}
}

/// 받은 시험 화면이 온전한지 확인하고 화면별로 센다.
#[derive(Debug, Default)]
pub struct TestViewer {
    pub intact: [u32; 2],
    seen: BTreeSet<(u8, u64)>,
}

impl FrameSink for TestViewer {
    fn present(&mut self, frame: EncodedFrame) -> ApiResult<()> {
        let data = &frame.data;
        let damaged = || ApiError::new("damaged test frame");
        let number = u64::from_be_bytes(data.get(..8).ok_or_else(damaged)?.try_into().unwrap());
        let screen = usize::from(frame.screen);
        if screen > 1 || *data != test_pattern(frame.screen, number, TEST_WIDTH, TEST_HEIGHT) {
            return Err(damaged());
        }
        if self.seen.insert((frame.screen, number)) {
            self.intact[screen] += 1;
        }
        Ok(())
    }
}

#[derive(Debug, Default)]
pub struct RecordingInjector(pub Vec<InputAction>);

impl InputInjector for RecordingInjector {
    fn inject(&mut self, action: InputAction) -> ApiResult<()> {
        self.0.push(action);
        Ok(())
    }
}

/// 적용과 복원을 기억하는 가짜 모니터.
#[derive(Debug, Default)]
pub struct FakeDisplays {
    pub applied: Vec<DisplaySpec>,
    pub restored: bool,
}

impl DisplayController for FakeDisplays {
    fn apply(&mut self, displays: &[DisplaySpec]) -> ApiResult<Vec<DisplaySpec>> {
        self.applied = displays.to_vec();
        self.restored = false;
        Ok(self.applied.clone())
    }
    fn restore(&mut self) -> ApiResult<()> {
        self.applied.clear();
        self.restored = true;
        Ok(())
    }
}
