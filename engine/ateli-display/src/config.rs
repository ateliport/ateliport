//! 화면 배치 읽기, 적용, 파일 저장.

use std::fs;
use std::io::{self, Write as _};
use std::mem::{size_of, zeroed};
use std::path::Path;
use std::ptr;

use windows_sys::Win32::Devices::Display::*;
use windows_sys::Win32::Foundation::{ERROR_INSUFFICIENT_BUFFER, ERROR_SUCCESS, LUID};

/// Virtual Display Driver가 만드는 모니터의 EDID 제조사·제품 번호.
const VIRTUAL_MARK: &str = "#MTT1337#";

#[derive(Clone)]
pub struct Layout {
    pub paths: Vec<DISPLAYCONFIG_PATH_INFO>,
    pub modes: Vec<DISPLAYCONFIG_MODE_INFO>,
}

pub fn query(flags: u32) -> Result<Layout, String> {
    for _ in 0..5 {
        let (mut np, mut nm) = (0u32, 0u32);
        // SAFETY: 두 출력 변수는 살아 있는 지역 변수다.
        let rc = unsafe { GetDisplayConfigBufferSizes(flags, &mut np, &mut nm) };
        if rc != ERROR_SUCCESS {
            return Err(format!("GetDisplayConfigBufferSizes: {rc}"));
        }
        // SAFETY: 두 구조체는 정수만 담은 C 구조체라 0으로 채워도 된다.
        let mut paths = vec![unsafe { zeroed::<DISPLAYCONFIG_PATH_INFO>() }; np as usize];
        // SAFETY: 위와 같다.
        let mut modes = vec![unsafe { zeroed::<DISPLAYCONFIG_MODE_INFO>() }; nm as usize];
        // SAFETY: 버퍼 길이를 np, nm으로 정확히 알려 준다.
        let rc = unsafe {
            QueryDisplayConfig(
                flags,
                &mut np,
                paths.as_mut_ptr(),
                &mut nm,
                modes.as_mut_ptr(),
                ptr::null_mut(),
            )
        };
        if rc == ERROR_INSUFFICIENT_BUFFER {
            continue;
        }
        if rc != ERROR_SUCCESS {
            return Err(format!("QueryDisplayConfig: {rc}"));
        }
        paths.truncate(np as usize);
        modes.truncate(nm as usize);
        return Ok(Layout { paths, modes });
    }
    Err("화면 구성이 계속 바뀌어 읽지 못함".into())
}

pub fn active() -> Result<Layout, String> {
    query(QDC_ONLY_ACTIVE_PATHS)
}

/// 반환값은 Win32 오류 번호(0이 성공).
pub fn set(layout: Option<&Layout>, flags: u32) -> i32 {
    let (np, pp, nm, mp) = match layout {
        Some(l) => (
            l.paths.len() as u32,
            l.paths.as_ptr(),
            l.modes.len() as u32,
            if l.modes.is_empty() {
                ptr::null()
            } else {
                l.modes.as_ptr()
            },
        ),
        None => (0, ptr::null(), 0, ptr::null()),
    };
    // SAFETY: 포인터와 길이는 같은 Vec에서 나왔고 호출 동안 살아 있다.
    unsafe { SetDisplayConfig(np, pp, nm, mp, flags) }
}

fn wide(buf: &[u16]) -> String {
    let end = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
    String::from_utf16_lossy(&buf[..end])
}

/// 대상(모니터)의 장치 경로와 이름.
pub fn target_name(adapter: LUID, id: u32) -> Option<(String, String)> {
    // SAFETY: 정수와 배열만 담은 C 구조체다.
    let mut n: DISPLAYCONFIG_TARGET_DEVICE_NAME = unsafe { zeroed() };
    n.header.r#type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
    n.header.size = size_of::<DISPLAYCONFIG_TARGET_DEVICE_NAME>() as u32;
    n.header.adapterId = adapter;
    n.header.id = id;
    // SAFETY: header.size가 구조체 크기와 같다.
    let rc = unsafe { DisplayConfigGetDeviceInfo(&mut n.header) };
    (rc == 0).then(|| {
        (
            wide(&n.monitorDevicePath),
            wide(&n.monitorFriendlyDeviceName),
        )
    })
}

fn adapter_path(adapter: LUID) -> Option<String> {
    // SAFETY: 정수와 배열만 담은 C 구조체다.
    let mut n: DISPLAYCONFIG_ADAPTER_NAME = unsafe { zeroed() };
    n.header.r#type = DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME;
    n.header.size = size_of::<DISPLAYCONFIG_ADAPTER_NAME>() as u32;
    n.header.adapterId = adapter;
    // SAFETY: header.size가 구조체 크기와 같다.
    let rc = unsafe { DisplayConfigGetDeviceInfo(&mut n.header) };
    (rc == 0).then(|| wide(&n.adapterDevicePath))
}

pub fn is_virtual(path: &DISPLAYCONFIG_PATH_INFO) -> bool {
    target_name(path.targetInfo.adapterId, path.targetInfo.id)
        .is_some_and(|(p, _)| p.to_uppercase().contains(VIRTUAL_MARK))
}

pub fn key(luid: LUID) -> (u32, i32) {
    (luid.LowPart, luid.HighPart)
}

const MAGIC: &[u8; 8] = b"ATLYOUT1";

fn bytes_of<T: Copy>(v: &[T]) -> &[u8] {
    // SAFETY: T는 정수만 담은 C 구조체이고 길이는 원소 크기의 곱이다.
    unsafe { std::slice::from_raw_parts(v.as_ptr().cast(), size_of_val(v)) }
}

fn take<'a>(data: &mut &'a [u8], n: usize) -> io::Result<&'a [u8]> {
    if data.len() < n {
        return Err(io::Error::new(io::ErrorKind::InvalidData, "잘린 배치 파일"));
    }
    let (head, rest) = data.split_at(n);
    *data = rest;
    Ok(head)
}

fn take_u32(data: &mut &[u8]) -> io::Result<u32> {
    let b = take(data, 4)?;
    Ok(u32::from_le_bytes([b[0], b[1], b[2], b[3]]))
}

fn take_vec<T: Copy>(data: &mut &[u8], n: usize) -> io::Result<Vec<T>> {
    if n > 256 {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "항목이 너무 많음",
        ));
    }
    let raw = take(data, n * size_of::<T>())?;
    Ok(raw
        .chunks_exact(size_of::<T>())
        // SAFETY: 조각 길이가 T 크기와 같고 T는 어떤 비트 값도 허용하는 C 구조체다.
        .map(|c| unsafe { ptr::read_unaligned(c.as_ptr().cast::<T>()) })
        .collect())
}

/// 저장한다. 어댑터 번호(LUID)는 재부팅하면 바뀌므로 장치 경로를 함께 적는다.
/// 이미 파일이 있으면 덮어쓰지 않는다. 먼저 있던 것이 원래 배치다.
pub fn save(layout: &Layout, file: &Path) -> io::Result<()> {
    let mut luids: Vec<LUID> = Vec::new();
    for p in &layout.paths {
        for l in [p.sourceInfo.adapterId, p.targetInfo.adapterId] {
            if !luids.iter().any(|x| key(*x) == key(l)) {
                luids.push(l);
            }
        }
    }
    let mut out = MAGIC.to_vec();
    out.extend((layout.paths.len() as u32).to_le_bytes());
    out.extend((layout.modes.len() as u32).to_le_bytes());
    out.extend((luids.len() as u32).to_le_bytes());
    out.extend(bytes_of(&layout.paths));
    out.extend(bytes_of(&layout.modes));
    for l in luids {
        let path = adapter_path(l)
            .ok_or_else(|| io::Error::other("어댑터 이름을 읽지 못해 저장하지 않음"))?;
        out.extend(l.LowPart.to_le_bytes());
        out.extend(l.HighPart.to_le_bytes());
        out.extend((path.len() as u32).to_le_bytes());
        out.extend(path.as_bytes());
    }
    let mut f = fs::File::options()
        .write(true)
        .create_new(true)
        .open(file)?;
    f.write_all(&out)?;
    f.sync_all()
}

/// 읽고, 지금의 어댑터 번호로 바꿔 돌려준다.
pub fn load(file: &Path) -> io::Result<Layout> {
    let all = fs::read(file)?;
    let mut data = all.as_slice();
    if take(&mut data, MAGIC.len())? != MAGIC {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "배치 파일이 아님",
        ));
    }
    let np = take_u32(&mut data)? as usize;
    let nm = take_u32(&mut data)? as usize;
    let nl = take_u32(&mut data)?;
    let mut paths: Vec<DISPLAYCONFIG_PATH_INFO> = take_vec(&mut data, np)?;
    let mut modes: Vec<DISPLAYCONFIG_MODE_INFO> = take_vec(&mut data, nm)?;

    let now = query(QDC_ALL_PATHS).map_err(io::Error::other)?;
    let current: Vec<(String, LUID)> = now
        .paths
        .iter()
        .filter_map(|p| adapter_path(p.targetInfo.adapterId).map(|s| (s, p.targetInfo.adapterId)))
        .collect();
    let mut map = Vec::new();
    for _ in 0..nl {
        let old = (take_u32(&mut data)?, take_u32(&mut data)? as i32);
        let len = take_u32(&mut data)? as usize;
        let name = String::from_utf8_lossy(take(&mut data, len)?).into_owned();
        if let Some((_, new)) = current.iter().find(|(s, _)| *s == name) {
            map.push((old, *new));
        }
    }
    let remap = |l: &mut LUID| {
        if let Some((_, new)) = map.iter().find(|(old, _)| *old == key(*l)) {
            *l = *new;
        }
    };
    for p in &mut paths {
        remap(&mut p.sourceInfo.adapterId);
        remap(&mut p.targetInfo.adapterId);
    }
    for m in &mut modes {
        remap(&mut m.adapterId);
    }
    Ok(Layout { paths, modes })
}
