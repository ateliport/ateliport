//! 결과를 화면과 파일에 같이 적는다.

use std::fs::{File, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::Mutex;

static REPORT: Mutex<Option<File>> = Mutex::new(None);

pub fn open_dir() -> Result<PathBuf, String> {
    let exe = std::env::current_exe().map_err(|e| e.to_string())?;
    let dir = exe
        .parent()
        .unwrap_or(Path::new("."))
        .join("ateli-nvenc-out");
    std::fs::create_dir_all(&dir).map_err(|e| format!("{}: {e}", dir.display()))?;
    let file = OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(true)
        .open(dir.join("report.txt"))
        .map_err(|e| e.to_string())?;
    if let Ok(mut report) = REPORT.lock() {
        *report = Some(file);
    }
    Ok(dir)
}

pub fn say(line: &str) {
    println!("{line}");
    if let Ok(mut report) = REPORT.lock()
        && let Some(file) = report.as_mut()
    {
        let _ = writeln!(file, "{line}");
    }
}

/// 24비트 BMP로 저장한다(입력은 BGRA, 위에서 아래).
pub fn save_bmp(path: &Path, width: usize, height: usize, bgra: &[u8]) -> Result<(), String> {
    let row = (width * 3).div_ceil(4) * 4;
    let size = 54 + row * height;
    let mut out = Vec::with_capacity(size);
    out.extend_from_slice(b"BM");
    out.extend_from_slice(&(size as u32).to_le_bytes());
    out.extend_from_slice(&[0; 4]);
    out.extend_from_slice(&54u32.to_le_bytes());
    out.extend_from_slice(&40u32.to_le_bytes());
    out.extend_from_slice(&(width as i32).to_le_bytes());
    out.extend_from_slice(&(height as i32).to_le_bytes());
    out.extend_from_slice(&1u16.to_le_bytes());
    out.extend_from_slice(&24u16.to_le_bytes());
    out.resize(54, 0);
    for y in (0..height).rev() {
        let start = out.len();
        for px in bgra[y * width * 4..(y + 1) * width * 4].as_chunks::<4>().0 {
            out.extend_from_slice(&px[..3]);
        }
        out.resize(start + row, 0);
    }
    std::fs::write(path, out).map_err(|e| format!("{}: {e}", path.display()))
}

/// AV1 조각을 ffmpeg가 읽는 IVF 파일로 묶는다.
pub fn save_ivf(
    path: &Path,
    width: u32,
    height: u32,
    fps: u32,
    frames: &[Vec<u8>],
) -> Result<(), String> {
    let mut out = Vec::new();
    out.extend_from_slice(b"DKIF");
    out.extend_from_slice(&0u16.to_le_bytes());
    out.extend_from_slice(&32u16.to_le_bytes());
    out.extend_from_slice(b"AV01");
    out.extend_from_slice(&(width as u16).to_le_bytes());
    out.extend_from_slice(&(height as u16).to_le_bytes());
    out.extend_from_slice(&fps.to_le_bytes());
    out.extend_from_slice(&1u32.to_le_bytes());
    out.extend_from_slice(&(frames.len() as u32).to_le_bytes());
    out.extend_from_slice(&[0; 4]);
    for (i, frame) in frames.iter().enumerate() {
        out.extend_from_slice(&(frame.len() as u32).to_le_bytes());
        out.extend_from_slice(&(i as u64).to_le_bytes());
        out.extend_from_slice(frame);
    }
    std::fs::write(path, out).map_err(|e| format!("{}: {e}", path.display()))
}
