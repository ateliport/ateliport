//! 시험 화면: 글자 있는 작업 화면, 도는 3D 보기, 스크롤, 커서.
//!
//! 60Hz 기준 360틱(6초)을 되풀이한다. 0~2초 보기 회전, 2~4초 정지, 4~6초 글자 스크롤.
//! 글자는 Windows가 그리므로 실제 작업 화면의 글자 테두리와 비슷하다.

use std::ptr::null_mut;

use windows::Win32::Foundation::COLORREF;
use windows::Win32::Graphics::Gdi::{
    BI_RGB, BITMAPINFO, BITMAPINFOHEADER, CLEARTYPE_QUALITY, CreateCompatibleDC, CreateDIBSection,
    CreateFontW, DEFAULT_CHARSET, DIB_RGB_COLORS, DeleteDC, DeleteObject, GdiFlush, SelectObject,
    SetBkMode, SetTextColor, TRANSPARENT, TextOutW,
};
use windows::core::{PCWSTR, w};

pub const WIDTH: usize = 1920;
pub const HEIGHT: usize = 1080;
const VIEW: usize = 960;
const VIEW_STEPS: usize = 40;
const LIST_W: usize = 480;
const LIST_H: usize = 3000;

const WORDS: [&str; 16] = [
    "Edit",
    "Poly",
    "Extrude",
    "Bevel",
    "Chamfer",
    "Material",
    "Roughness",
    "Normal",
    "Light",
    "Camera",
    "Layer",
    "Subdiv",
    "Dynamesh",
    "Mask",
    "Smooth",
    "Export",
];

/// 되풀이해도 같은 값이 나오는 난수.
struct Rng(u64);

impl Rng {
    fn below(&mut self, n: u64) -> u64 {
        self.0 = self
            .0
            .wrapping_mul(6_364_136_223_846_793_005)
            .wrapping_add(1_442_695_040_888_963_407);
        (self.0 >> 33) % n
    }
    fn word(&mut self) -> &'static str {
        WORDS[self.below(16) as usize]
    }
}

struct Text {
    x: i32,
    y: i32,
    text: String,
}

/// 단색 바탕에 Windows 글꼴로 글자를 그린 BGRA 그림.
fn render_text(
    width: usize,
    height: usize,
    background: [u8; 3],
    color: COLORREF,
    face: PCWSTR,
    lines: &[Text],
) -> Result<Vec<u8>, String> {
    let info = BITMAPINFO {
        bmiHeader: BITMAPINFOHEADER {
            biSize: size_of::<BITMAPINFOHEADER>() as u32,
            biWidth: width as i32,
            biHeight: -(height as i32),
            biPlanes: 1,
            biBitCount: 32,
            biCompression: BI_RGB.0,
            ..Default::default()
        },
        ..Default::default()
    };
    // SAFETY: 만든 GDI 객체는 이 함수 안에서만 쓰고 지운다. bits는 width*height*4 바이트다.
    unsafe {
        let dc = CreateCompatibleDC(None);
        let mut bits = null_mut();
        let bitmap = CreateDIBSection(Some(dc), &info, DIB_RGB_COLORS, &mut bits, None, 0)
            .map_err(|e| format!("글자 그림을 만들지 못함: {e}"))?;
        let pixels = std::slice::from_raw_parts_mut(bits.cast::<u8>(), width * height * 4);
        for px in pixels.as_chunks_mut::<4>().0 {
            px.copy_from_slice(&[background[0], background[1], background[2], 255]);
        }
        let font = CreateFontW(
            -13,
            0,
            0,
            0,
            400,
            0,
            0,
            0,
            DEFAULT_CHARSET,
            Default::default(),
            Default::default(),
            CLEARTYPE_QUALITY,
            0,
            face,
        );
        let old_bitmap = SelectObject(dc, bitmap.into());
        let old_font = SelectObject(dc, font.into());
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, color);
        for line in lines {
            let wide: Vec<u16> = line.text.encode_utf16().collect();
            let _ = TextOutW(dc, line.x, line.y, &wide);
        }
        let _ = GdiFlush();
        let out = pixels.to_vec();
        SelectObject(dc, old_font);
        SelectObject(dc, old_bitmap);
        let _ = DeleteObject(font.into());
        let _ = DeleteObject(bitmap.into());
        let _ = DeleteDC(dc);
        Ok(out)
    }
}

fn fill(frame: &mut [u8], x: usize, y: usize, w: usize, h: usize, bgr: [u8; 3]) {
    for row in y..(y + h).min(HEIGHT) {
        for col in x..(x + w).min(WIDTH) {
            frame[(row * WIDTH + col) * 4..][..3].copy_from_slice(&bgr);
        }
    }
}

/// 무늬 있는 구를 `angle`만큼 돌려 그린다.
fn sphere(angle: f32, texture: &[f32]) -> Vec<u8> {
    let mut out = vec![255u8; VIEW * VIEW * 4];
    let (sin, cos) = angle.sin_cos();
    for py in 0..VIEW {
        let y = py as f32 / (VIEW - 1) as f32 * 2.0 - 1.0;
        for px in 0..VIEW {
            let x = px as f32 / (VIEW - 1) as f32 * 2.0 - 1.0;
            let r = x * x + y * y;
            let bgr = if r < 0.8 {
                let z = (0.8 - r).sqrt();
                let (rx, rz) = (x * cos + z * sin, -x * sin + z * cos);
                let u = ((rx.atan2(rz) / std::f32::consts::TAU + 0.5) * 512.0) as usize;
                let v = ((y / 1.8 + 0.5) * 256.0) as usize;
                let c = texture[(v / 4 % 64) * 128 + u / 4 % 128] * (0.25 + 0.8 * z);
                [c * 0.7, c * 0.85, c].map(|c| c.clamp(0.0, 255.0) as u8)
            } else {
                [66, 62, 60]
            };
            out[(py * VIEW + px) * 4..][..3].copy_from_slice(&bgr);
        }
    }
    out
}

pub struct Scene {
    base: Vec<u8>,
    list: Vec<u8>,
    views: Vec<Vec<u8>>,
}

impl Scene {
    pub fn new() -> Result<Self, String> {
        let mut rng = Rng(1);
        let mut labels = Vec::new();
        for y in (0..60).step_by(20) {
            for i in 0..23 {
                labels.push(Text {
                    x: 6 + i * 80,
                    y: y + 2,
                    text: rng.word().into(),
                });
            }
        }
        for y in (70..1070).step_by(20) {
            labels.push(Text {
                x: 1500,
                y,
                text: format!("{} {}: 0.{:03}", rng.word(), rng.word(), rng.below(1000)),
            });
        }
        let mut base = render_text(
            WIDTH,
            HEIGHT,
            [48, 45, 45],
            COLORREF(0x00D2_D2D2),
            w!("Segoe UI"),
            &labels,
        )?;
        for y in (70..1070).step_by(20) {
            let w = 20 + rng.below(100) as usize;
            fill(&mut base, 1780, y, w, 12, [160, 110, 70]);
        }
        let code: Vec<Text> = (0..LIST_H / 18)
            .map(|i| Text {
                x: 4,
                y: i as i32 * 18,
                text: format!("{i:4}  {}.{}({})", rng.word(), rng.word(), rng.below(999)),
            })
            .collect();
        let list = render_text(
            LIST_W,
            LIST_H,
            [30, 30, 30],
            COLORREF(0x00AA_DCDC),
            w!("Consolas"),
            &code,
        )?;
        let texture: Vec<f32> = (0..64 * 128)
            .map(|_| 60.0 + rng.below(140) as f32)
            .collect();
        let views = (0..VIEW_STEPS)
            .map(|i| sphere(i as f32 * 0.036, &texture))
            .collect();
        Ok(Self { base, list, views })
    }

    /// `tick`(60Hz)의 화면을 `frame`(1920x1080 BGRA)에 만든다.
    pub fn compose(&self, tick: usize, frame: &mut [u8]) {
        let t = tick % 360;
        frame.copy_from_slice(&self.base);
        let view = &self.views[(t.min(119) / 3).min(VIEW_STEPS - 1)];
        for row in 0..VIEW {
            let at = ((80 + row) * WIDTH + 520) * 4;
            frame[at..at + VIEW * 4].copy_from_slice(&view[row * VIEW * 4..(row + 1) * VIEW * 4]);
        }
        let scroll = t.saturating_sub(240) * 3;
        for row in 0..980 {
            let at = ((80 + row) * WIDTH + 10) * 4;
            let from = (scroll + row) * LIST_W * 4;
            frame[at..at + LIST_W * 4].copy_from_slice(&self.list[from..from + LIST_W * 4]);
        }
        let x = (700 + t * 2) % 1800;
        let y = (500.0 + 100.0 * (t as f32 / 20.0).sin()) as usize;
        fill(frame, x, y, 10, 16, [255, 255, 255]);
    }
}
