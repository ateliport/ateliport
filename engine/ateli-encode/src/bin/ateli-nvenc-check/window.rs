//! 캡처 확인용 작은 창. 화면 가운데에서 두 색을 번갈아 칠해 새 화면이 계속 나오게 한다.

use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::thread::JoinHandle;
use std::time::Duration;

use windows::Win32::Foundation::{COLORREF, RECT};
use windows::Win32::Graphics::Gdi::{CreateSolidBrush, DeleteObject, FillRect, GetDC, ReleaseDC};
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DestroyWindow, DispatchMessageW, MSG, PM_REMOVE, PeekMessageW,
    TranslateMessage, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_POPUP, WS_VISIBLE,
};
use windows::core::w;

pub const SIZE: i32 = 200;

/// 두 색(파랑·초록·빨강 순).
pub const COLORS: [[u8; 3]; 2] = [[255, 0, 255], [0, 255, 0]];

pub struct Blinker {
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

impl Blinker {
    pub fn start(x: i32, y: i32) -> Self {
        let stop = Arc::new(AtomicBool::new(false));
        let flag = stop.clone();
        let thread = std::thread::spawn(move || {
            // SAFETY: 창과 DC는 이 스레드 안에서 만들고 닫는다.
            unsafe {
                let Ok(window) = CreateWindowExW(
                    WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                    w!("STATIC"),
                    w!("ateli-nvenc-check"),
                    WS_POPUP | WS_VISIBLE,
                    x,
                    y,
                    SIZE,
                    SIZE,
                    None,
                    None,
                    None,
                    None,
                ) else {
                    return;
                };
                let mut n = 0;
                while !flag.load(Ordering::Relaxed) {
                    let mut msg = MSG::default();
                    while PeekMessageW(&mut msg, None, 0, 0, PM_REMOVE).as_bool() {
                        let _ = TranslateMessage(&msg);
                        DispatchMessageW(&msg);
                    }
                    let [b, g, r] = COLORS[n % 2].map(u32::from);
                    let brush = CreateSolidBrush(COLORREF(r | (g << 8) | (b << 16)));
                    let dc = GetDC(Some(window));
                    let all = RECT {
                        left: 0,
                        top: 0,
                        right: SIZE,
                        bottom: SIZE,
                    };
                    FillRect(dc, &all, brush);
                    ReleaseDC(Some(window), dc);
                    let _ = DeleteObject(brush.into());
                    n += 1;
                    std::thread::sleep(Duration::from_millis(15));
                }
                let _ = DestroyWindow(window);
            }
        });
        Self {
            stop,
            thread: Some(thread),
        }
    }
}

impl Drop for Blinker {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Relaxed);
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}
