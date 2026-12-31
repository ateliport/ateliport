//! 가상 모니터 끄기와 켜기, 원래 배치로 되돌리기.

use std::mem::zeroed;
use std::path::Path;
use std::thread::sleep;
use std::time::{Duration, Instant};

use windows_sys::Win32::Devices::Display::*;
use windows_sys::Win32::Graphics::Gdi::DISPLAYCONFIG_PATH_ACTIVE;

use crate::config::{self, Layout, key};

/// wingdi.h의 DISPLAYCONFIG_PATH_MODE_IDX_INVALID. windows-sys에는 없다.
const INVALID: u32 = 0xffff_ffff;
const SUPPLIED: u32 = SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES;

fn source_idx(p: &DISPLAYCONFIG_PATH_INFO) -> u32 {
    // SAFETY: QDC_VIRTUAL_MODE_AWARE 없이 읽었으므로 공용체는 modeInfoIdx다.
    unsafe { p.sourceInfo.Anonymous.modeInfoIdx }
}

fn target_idx(p: &DISPLAYCONFIG_PATH_INFO) -> u32 {
    // SAFETY: 위와 같다.
    unsafe { p.targetInfo.Anonymous.modeInfoIdx }
}

/// `keep`의 경로와 거기서 쓰는 모드만 남긴다. 원점에 화면이 없으면 첫 화면을 원점으로 옮긴다.
fn subset(all: &Layout, keep: &[DISPLAYCONFIG_PATH_INFO]) -> Layout {
    let mut modes: Vec<DISPLAYCONFIG_MODE_INFO> = Vec::new();
    let mut old: Vec<u32> = Vec::new();
    let mut add = |idx: u32, modes: &mut Vec<DISPLAYCONFIG_MODE_INFO>| -> u32 {
        if idx == INVALID || idx as usize >= all.modes.len() {
            return INVALID;
        }
        if let Some(i) = old.iter().position(|&o| o == idx) {
            return i as u32;
        }
        old.push(idx);
        modes.push(all.modes[idx as usize]);
        (modes.len() - 1) as u32
    };
    let mut paths = keep.to_vec();
    for p in &mut paths {
        let s = add(source_idx(p), &mut modes);
        let t = add(target_idx(p), &mut modes);
        p.sourceInfo.Anonymous.modeInfoIdx = s;
        p.targetInfo.Anonymous.modeInfoIdx = t;
    }
    let positions: Vec<(i32, i32)> = modes
        .iter()
        .filter(|m| m.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
        // SAFETY: infoType이 SOURCE면 공용체는 sourceMode다.
        .map(|m| unsafe {
            let s = m.Anonymous.sourceMode.position;
            (s.x, s.y)
        })
        .collect();
    if let Some(&(x, y)) = positions.first()
        && !positions.contains(&(0, 0))
    {
        for m in &mut modes {
            if m.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE {
                // SAFETY: 위와 같다.
                unsafe {
                    m.Anonymous.sourceMode.position.x -= x;
                    m.Anonymous.sourceMode.position.y -= y;
                }
            }
        }
    }
    Layout { paths, modes }
}

pub fn count_virtual(l: &Layout) -> usize {
    l.paths.iter().filter(|p| config::is_virtual(p)).count()
}

/// 가상 모니터를 뺀 배치를 적용한다. `save_to_windows`는 설치 단계를 흉내 낼 때만 쓴다.
pub fn turn_off_virtual(save_to_windows: bool) -> Result<(), String> {
    let now = config::active()?;
    let keep: Vec<_> = now
        .paths
        .iter()
        .filter(|p| !config::is_virtual(p))
        .copied()
        .collect();
    if keep.is_empty() {
        return Err("남는 실제 화면이 없어 끄지 않음".into());
    }
    if keep.len() == now.paths.len() && !save_to_windows {
        return Ok(());
    }
    let mut flags = SDC_APPLY | SUPPLIED;
    if save_to_windows {
        flags |= SDC_SAVE_TO_DATABASE;
    }
    let rc = config::set(Some(&subset(&now, &keep)), flags);
    if rc != 0 {
        return Err(format!("끄기 SetDisplayConfig: {rc}"));
    }
    wait_virtual(0)
}

fn wait_virtual(want: usize) -> Result<(), String> {
    let until = Instant::now() + Duration::from_secs(5);
    loop {
        let got = count_virtual(&config::active()?);
        if got == want {
            return Ok(());
        }
        if Instant::now() > until {
            return Err(format!("5초 뒤 켜진 가상 모니터 {got}대 (기대 {want}대)"));
        }
        sleep(Duration::from_millis(100));
    }
}

/// 지금 켜진 경로에, 아직 꺼져 있는 가상 모니터를 `want`대까지 더한다.
fn plan_on(want: usize) -> Result<Layout, String> {
    let now = config::active()?;
    let all = config::query(QDC_ALL_PATHS)?;
    let mut add: Vec<DISPLAYCONFIG_PATH_INFO> = Vec::new();
    let mut have = count_virtual(&now);
    for p in &all.paths {
        if have >= want {
            break;
        }
        if p.flags & DISPLAYCONFIG_PATH_ACTIVE != 0
            || p.targetInfo.targetAvailable == 0
            || !config::is_virtual(p)
        {
            continue;
        }
        let target = (key(p.targetInfo.adapterId), p.targetInfo.id);
        let source = (key(p.sourceInfo.adapterId), p.sourceInfo.id);
        let taken = now.paths.iter().chain(add.iter()).any(|q| {
            (key(q.targetInfo.adapterId), q.targetInfo.id) == target
                || (key(q.sourceInfo.adapterId), q.sourceInfo.id) == source
        });
        if taken {
            continue;
        }
        let mut q = *p;
        q.flags |= DISPLAYCONFIG_PATH_ACTIVE;
        q.sourceInfo.Anonymous.modeInfoIdx = INVALID;
        q.targetInfo.Anonymous.modeInfoIdx = INVALID;
        add.push(q);
        have += 1;
    }
    if have < want {
        return Err(format!(
            "켤 수 있는 가상 모니터가 {have}대뿐 (기대 {want}대)"
        ));
    }
    let mut plan = subset(&now, &now.paths);
    plan.paths.extend(add);
    Ok(plan)
}

/// 모드 없이 경로만 넘기는 형태.
fn paths_only(mut l: Layout) -> Layout {
    for p in &mut l.paths {
        p.sourceInfo.Anonymous.modeInfoIdx = INVALID;
        p.targetInfo.Anonymous.modeInfoIdx = INVALID;
    }
    l.modes.clear();
    l
}

/// 새 경로에 1920x1080 원본 모드를 직접 주고 오른쪽에 붙인다.
fn with_source_modes(mut l: Layout) -> Layout {
    let mut right = 0;
    for m in &l.modes {
        if m.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE {
            // SAFETY: infoType이 SOURCE면 공용체는 sourceMode다.
            let s = unsafe { m.Anonymous.sourceMode };
            right = right.max(s.position.x + s.width as i32);
        }
    }
    for p in &mut l.paths {
        if source_idx(p) != INVALID {
            continue;
        }
        // SAFETY: 정수만 담은 C 구조체다.
        let mut m: DISPLAYCONFIG_MODE_INFO = unsafe { zeroed() };
        m.infoType = DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE;
        m.adapterId = p.sourceInfo.adapterId;
        m.id = p.sourceInfo.id;
        m.Anonymous.sourceMode.width = 1920;
        m.Anonymous.sourceMode.height = 1080;
        m.Anonymous.sourceMode.pixelFormat = DISPLAYCONFIG_PIXELFORMAT_32BPP;
        m.Anonymous.sourceMode.position.x = right;
        right += 1920;
        p.sourceInfo.Anonymous.modeInfoIdx = l.modes.len() as u32;
        l.modes.push(m);
    }
    l
}

/// 가상 모니터를 `want`대 켠다(임시 배치). 성공한 방법의 이름을 돌려준다.
pub fn turn_on_virtual(want: usize) -> Result<&'static str, String> {
    let plan = plan_on(want)?;
    let tries = [
        ("A: 기존 모드 유지, 새 경로는 모드 없음", plan.clone()),
        ("B: 모든 경로를 모드 없이", paths_only(plan.clone())),
        (
            "C: 새 경로에 1920x1080 원본 모드 지정",
            with_source_modes(plan),
        ),
    ];
    let mut failed = Vec::new();
    for (name, layout) in tries {
        let rc = config::set(Some(&layout), SDC_APPLY | SUPPLIED);
        if rc == 0 {
            match wait_virtual(want) {
                Ok(()) => return Ok(name),
                Err(e) => failed.push(format!("{name}: 성공을 돌려줬으나 {e}")),
            }
        } else {
            failed.push(format!("{name}: SetDisplayConfig {rc}"));
        }
        println!("  실패 {}", failed[failed.len() - 1]);
    }
    Err(failed.join(" / "))
}

/// 배치 비교용 요약: 켜진 모니터마다 장치 경로, 위치, 크기.
pub fn summary(l: &Layout) -> Vec<String> {
    let mut v: Vec<String> = l
        .paths
        .iter()
        .map(|p| {
            let (path, name) =
                config::target_name(p.targetInfo.adapterId, p.targetInfo.id).unwrap_or_default();
            let mode = match l.modes.get(source_idx(p) as usize) {
                // SAFETY: 원본 쪽 색인이 가리키는 항목은 sourceMode다.
                Some(m) => unsafe {
                    let s = m.Anonymous.sourceMode;
                    format!(
                        "{}x{} 위치 {},{}",
                        s.width, s.height, s.position.x, s.position.y
                    )
                },
                None => "모드 없음".into(),
            };
            format!("{name} [{path}] {mode}")
        })
        .collect();
    v.sort();
    v
}

/// 원래 배치로 되돌린다. 각 단계 뒤에 확인하고, 다르면 다음 단계로 간다.
pub fn restore(file: &Path) -> Result<&'static str, String> {
    let saved = config::load(file).map_err(|e| format!("저장 파일: {e}"));
    let want = saved.as_ref().ok().map(summary);
    let ok = |want: &Option<Vec<String>>| -> bool {
        sleep(Duration::from_millis(500));
        match (config::active(), want) {
            (Ok(now), Some(w)) => &summary(&now) == w,
            (Ok(now), None) => count_virtual(&now) < now.paths.len(),
            _ => false,
        }
    };
    let rc = config::set(None, SDC_APPLY | SDC_USE_DATABASE_CURRENT);
    if rc == 0 && ok(&want) {
        return Ok("1: Windows가 저장해 둔 배치");
    }
    println!("  복원 1단계 부족 (SetDisplayConfig {rc})");
    let saved = saved?;
    let rc = config::set(Some(&saved), SDC_APPLY | SUPPLIED);
    if rc == 0 && ok(&want) {
        return Ok("2: 저장 파일의 배치");
    }
    println!("  복원 2단계 부족 (SetDisplayConfig {rc})");
    let rc = config::set(None, SDC_APPLY | SDC_TOPOLOGY_EXTEND);
    Err(format!(
        "D02 원래 배치와 다름. 3단계(모두 확장)를 적용함: {rc}"
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn source(id: u32, x: i32, width: u32) -> DISPLAYCONFIG_MODE_INFO {
        // SAFETY: 정수만 담은 C 구조체다.
        let mut m: DISPLAYCONFIG_MODE_INFO = unsafe { zeroed() };
        m.infoType = DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE;
        m.id = id;
        m.Anonymous.sourceMode.width = width;
        m.Anonymous.sourceMode.position.x = x;
        m
    }

    fn path(source_mode: u32) -> DISPLAYCONFIG_PATH_INFO {
        // SAFETY: 위와 같다.
        let mut p: DISPLAYCONFIG_PATH_INFO = unsafe { zeroed() };
        p.sourceInfo.Anonymous.modeInfoIdx = source_mode;
        p.targetInfo.Anonymous.modeInfoIdx = INVALID;
        p
    }

    fn position(l: &Layout, path: usize) -> i32 {
        let m = l.modes[source_idx(&l.paths[path]) as usize];
        // SAFETY: 원본 모드만 만든다.
        unsafe { m.Anonymous.sourceMode.position.x }
    }

    #[test]
    fn removing_the_primary_moves_the_rest_to_the_origin() {
        let all = Layout {
            paths: vec![path(0), path(1)],
            modes: vec![source(0, 0, 2560), source(1, 2560, 1920)],
        };
        let left = subset(&all, &all.paths[1..]);
        assert_eq!((left.paths.len(), left.modes.len()), (1, 1));
        assert_eq!(source_idx(&left.paths[0]), 0);
        assert_eq!(position(&left, 0), 0);
    }

    #[test]
    fn new_paths_get_source_modes_to_the_right() {
        let plan = Layout {
            paths: vec![path(0), path(INVALID), path(INVALID)],
            modes: vec![source(0, 0, 2560)],
        };
        let l = with_source_modes(plan);
        assert_eq!((position(&l, 1), position(&l, 2)), (2560, 4480));
        assert!(paths_only(l).modes.is_empty());
    }
}
