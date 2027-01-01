use std::path::Path;
use std::sync::{Arc, Barrier};
use std::time::{Duration, Instant};

use ateli_capture::{Adapter, Duplicator, Gpu, Output, Readback, VENDOR_NVIDIA};
use ateli_encode::{Encoder, Nvenc, Preset, Settings};
use windows::Win32::UI::HiDpi::{
    DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, SetProcessDpiAwarenessContext,
};

use crate::content::{HEIGHT, Scene, WIDTH};
use crate::output::{open_dir, save_bmp, save_ivf, say};
use crate::window::{Blinker, COLORS, SIZE};

pub fn run() -> Result<(), String> {
    let mode = std::env::args().nth(1).unwrap_or_else(|| "all".into());
    if !["all", "info", "capture", "parallel", "lowrate", "selftest"].contains(&mode.as_str()) {
        return Err("all | info | capture | parallel | lowrate | selftest".into());
    }
    // 화면 좌표가 배율에 따라 바뀌지 않게 한다. 실패해도 측정은 계속한다.
    // SAFETY: 상수 하나를 넘긴다.
    let _ = unsafe { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) };
    let dir = open_dir()?;
    say(&format!("ateli-nvenc-check {mode}"));

    if mode == "selftest" {
        return selftest(&dir);
    }
    let adapters = ateli_capture::adapters()?;
    info(&adapters);
    if mode == "info" {
        return Ok(());
    }
    let mut failed = Vec::new();
    if mode == "all" || mode == "capture" {
        capture(&adapters).unwrap_or_else(|e| failed.push(format!("capture: {e}")));
    }
    if mode == "all" || mode == "parallel" {
        parallel(&adapters).unwrap_or_else(|e| failed.push(format!("parallel: {e}")));
    }
    if mode == "all" || mode == "lowrate" {
        lowrate(&adapters, &dir).unwrap_or_else(|e| failed.push(format!("lowrate: {e}")));
    }
    say(&format!("결과 폴더: {}", dir.display()));
    if failed.is_empty() {
        Ok(())
    } else {
        Err(failed.join(" / "))
    }
}

fn nvidia(adapters: &[Adapter]) -> Option<&Adapter> {
    adapters.iter().find(|a| a.vendor == VENDOR_NVIDIA)
}

fn info(adapters: &[Adapter]) {
    say("--- 그래픽카드와 화면");
    for a in adapters {
        say(&format!("{} (제조사 {:04X})", a.name, a.vendor));
        for o in &a.outputs {
            say(&format!(
                "  {} {}x{} 위치 {},{} 가상={}",
                o.device_name, o.width, o.height, o.left, o.top, o.is_virtual
            ));
        }
    }
    match Nvenc::load() {
        Ok(api) => say(&format!(
            "NVENC API {}.{}",
            api.driver_api.0, api.driver_api.1
        )),
        Err(e) => say(&e),
    }
}

fn selftest(dir: &Path) -> Result<(), String> {
    let scene = Scene::new()?;
    let mut frame = vec![0; WIDTH * HEIGHT * 4];
    let mut last = Vec::new();
    for (tick, name) in [(0, "orbit"), (180, "idle"), (330, "scroll")] {
        scene.compose(tick, &mut frame);
        if frame == last {
            return Err(format!("{name} 화면이 앞 화면과 같음"));
        }
        save_bmp(
            &dir.join(format!("source_{name}.bmp")),
            WIDTH,
            HEIGHT,
            &frame,
        )?;
        last.clone_from(&frame);
    }
    say("시험 화면 3장 생성됨");
    Ok(())
}

fn percentile(sorted: &[f64], p: f64) -> f64 {
    let i = ((sorted.len().max(1) - 1) as f64 * p).round() as usize;
    sorted.get(i).copied().unwrap_or(f64::NAN)
}

fn times(mut ms: Vec<f64>) -> String {
    ms.sort_by(f64::total_cmp);
    format!(
        "중간 {:.2}ms, 95% {:.2}ms, 최대 {:.2}ms",
        percentile(&ms, 0.5),
        percentile(&ms, 0.95),
        percentile(&ms, 1.0)
    )
}

fn settings(width: u32, height: u32, fps: u32, bitrate: u32, preset: Preset) -> Settings {
    Settings {
        width,
        height,
        fps,
        bitrate,
        vbv_frames: 1,
        preset,
    }
}

// ---- 1. 가상 모니터를 NVIDIA에서 바로 캡처하고 압축할 수 있나

fn capture(adapters: &[Adapter]) -> Result<(), String> {
    say("--- 캡처 (화면마다 5초)");
    let mut failed = Vec::new();
    for a in adapters {
        for o in &a.outputs {
            say(&format!(
                "{} 가상={} 그래픽카드 {}",
                o.device_name, o.is_virtual, a.name
            ));
            if let Err(e) = capture_one(adapters, a, o) {
                say(&format!("  실패: {e}"));
                failed.push(o.device_name.clone());
            }
        }
    }
    if !adapters
        .iter()
        .any(|a| a.outputs.iter().any(|o| o.is_virtual))
    {
        say("가상 모니터가 켜져 있지 않음: 가상 모니터 캡처는 미확인");
    }
    if failed.is_empty() {
        Ok(())
    } else {
        Err(format!("실패한 화면 {}", failed.join(", ")))
    }
}

fn capture_one(adapters: &[Adapter], adapter: &Adapter, output: &Output) -> Result<(), String> {
    let source = Gpu::new(&adapter.adapter)?;
    let mut duplicator = Duplicator::new(&source, output)?;
    let (w, h) = (duplicator.width, duplicator.height);

    // 화면이 NVIDIA에 있으면 그대로, 아니면 CPU를 거쳐 NVIDIA로 복사한다.
    let api = Nvenc::load().ok().filter(|_| nvidia(adapters).is_some());
    let direct = adapter.vendor == VENDOR_NVIDIA;
    let mut bridge = match (&api, nvidia(adapters)) {
        (Some(_), Some(nv)) if !direct => {
            let gpu = Gpu::new(&nv.adapter)?;
            let texture = gpu.texture(w, h)?;
            Some((gpu, texture, Readback::new(&source, w, h)?))
        }
        _ => None,
    };
    let mut encoder = match &api {
        Some(api) => {
            let (gpu, texture) = match &bridge {
                Some((gpu, texture, _)) => (gpu, texture),
                None => (&source, &duplicator.texture),
            };
            let s = settings(w, h, 60, 20_000_000, Preset::P4);
            Some(Encoder::new(api, &gpu.device, texture, s)?)
        }
        None => {
            say("  NVENC를 쓸 수 없음: 압축은 하지 않고 캡처만 확인");
            None
        }
    };

    let x = output.left + (output.width as i32 - SIZE) / 2;
    let y = output.top + (output.height as i32 - SIZE) / 2;
    let _window = Blinker::start(x, y);
    let mut check = Readback::new(&source, w, h)?;
    let (mut frames, mut seen) = (0u32, false);
    let (mut copy_ms, mut encode_ms, mut bytes) = (Vec::new(), Vec::new(), 0usize);
    let start = Instant::now();
    while start.elapsed() < Duration::from_secs(5) {
        if duplicator.next(100)?.is_none() {
            continue;
        }
        frames += 1;
        // 창의 색이 실제로 잡혔는지(검은 화면이 아닌지) 가끔 확인한다.
        if !seen && frames % 10 == 0 {
            let pixels = check.read(&duplicator.texture)?;
            let centre = ((h / 2 * w + w / 2) * 4) as usize;
            seen = COLORS.iter().any(|c| pixels[centre..centre + 3] == c[..]);
        }
        if let Some((gpu, texture, readback)) = &mut bridge {
            let t = Instant::now();
            let pixels = readback.read(&duplicator.texture)?;
            gpu.upload(texture, w, pixels);
            copy_ms.push(t.elapsed().as_secs_f64() * 1000.0);
        }
        if let Some(encoder) = &mut encoder {
            let t = Instant::now();
            bytes += encoder.encode()?.data.len();
            encode_ms.push(t.elapsed().as_secs_f64() * 1000.0);
        }
    }
    say(&format!(
        "  새 화면 {frames}장, 시험 창 색 확인={seen}, 크기 {w}x{h}"
    ));
    if !copy_ms.is_empty() {
        say(&format!("  그래픽카드 사이 복사: {}", times(copy_ms)));
    }
    if !encode_ms.is_empty() {
        let route = if direct { "바로" } else { "복사 후" };
        say(&format!(
            "  {route} 압축 {}장, {} KB, {}",
            encode_ms.len(),
            bytes / 1024,
            times(encode_ms)
        ));
    }
    if frames == 0 || !seen {
        return Err("화면 내용을 받지 못함".into());
    }
    Ok(())
}

// ---- 2. 두 화면을 동시에 압축해도 지연이 한 화면과 비슷한가

/// 1080p60으로 6초 동안 압축하고 프레임마다 걸린 시간을 돌려준다.
fn stream(
    adapter_name: &str,
    scene: &Scene,
    offset: usize,
    barrier: &Barrier,
) -> Result<Vec<f64>, String> {
    // 장치는 스레드마다 따로 만든다. 어댑터(COM 객체)도 스레드 안에서 다시 찾는다.
    let setup = || -> Result<_, String> {
        let list = ateli_capture::adapters()?;
        let adapter = list
            .iter()
            .find(|a| a.name == adapter_name)
            .ok_or("그래픽카드를 찾지 못함")?;
        let api = Nvenc::load()?;
        let gpu = Gpu::new(&adapter.adapter)?;
        let texture = gpu.texture(WIDTH as u32, HEIGHT as u32)?;
        Ok((api, gpu, texture))
    };
    // 실패해도 다른 쪽이 기다리지 않게 barrier에서 만난다.
    let (api, gpu, texture) = match setup() {
        Ok(v) => v,
        Err(e) => {
            barrier.wait();
            return Err(e);
        }
    };
    let s = settings(WIDTH as u32, HEIGHT as u32, 60, 20_000_000, Preset::P4);
    let encoder = Encoder::new(&api, &gpu.device, &texture, s);
    // 실패해도 다른 쪽이 기다리지 않게 여기서 만난다.
    barrier.wait();
    let mut encoder = encoder?;
    let mut frame = vec![0; WIDTH * HEIGHT * 4];
    let mut ms = Vec::new();
    let period = Duration::from_secs(1) / 60;
    let start = Instant::now();
    for tick in 0..360 {
        scene.compose(tick + offset, &mut frame);
        gpu.upload(&texture, WIDTH as u32, &frame);
        std::thread::sleep((period * tick as u32).saturating_sub(start.elapsed()));
        let t = Instant::now();
        encoder.encode()?;
        ms.push(t.elapsed().as_secs_f64() * 1000.0);
    }
    let late = start.elapsed().saturating_sub(period * 360);
    if late > Duration::from_millis(200) {
        say(&format!("  60fps를 못 맞춤: {}ms 밀림", late.as_millis()));
    }
    Ok(ms)
}

fn parallel(adapters: &[Adapter]) -> Result<(), String> {
    say("--- 동시 압축 (1080p60 20Mbps AV1, 6초)");
    let Some(nv) = nvidia(adapters) else {
        say("NVIDIA 없음: 미확인");
        return Ok(());
    };
    let scene = Arc::new(Scene::new()?);
    for count in [1usize, 2] {
        let barrier = Barrier::new(count);
        let results: Vec<_> = std::thread::scope(|scope| {
            let handles: Vec<_> = (0..count)
                .map(|i| {
                    let (scene, barrier, name) = (scene.clone(), &barrier, &nv.name);
                    scope.spawn(move || stream(name, &scene, i * 90, barrier))
                })
                .collect();
            handles
                .into_iter()
                .map(|h| h.join().unwrap_or_else(|_| Err("압축 스레드 중단".into())))
                .collect()
        });
        for (i, result) in results.into_iter().enumerate() {
            say(&format!("화면 {count}개 중 {}: {}", i + 1, times(result?)));
        }
    }
    Ok(())
}

// ---- 3. 저속 설정

fn lowrate(adapters: &[Adapter], dir: &Path) -> Result<(), String> {
    say("--- 저속 AV1 (1080p, 6초 분량, 버퍼 1프레임)");
    let Some(nv) = nvidia(adapters) else {
        say("NVIDIA 없음: 미확인");
        return Ok(());
    };
    selftest(dir)?;
    let api = Nvenc::load()?;
    let gpu = Gpu::new(&nv.adapter)?;
    let texture = gpu.texture(WIDTH as u32, HEIGHT as u32)?;
    let scene = Scene::new()?;
    let mut frame = vec![0; WIDTH * HEIGHT * 4];

    let mut runs = Vec::new();
    for kbps in [5000, 2000, 1000, 500] {
        for fps in [30, 15, 10] {
            runs.push((kbps, fps, Preset::P4, 1));
        }
    }
    // 비교용: 빠른 설정, 버퍼를 늘린 경우.
    runs.push((1000, 15, Preset::P1, 1));
    runs.push((1000, 15, Preset::P4, 4));

    for (kbps, fps, preset, vbv_frames) in runs {
        let mut s = settings(WIDTH as u32, HEIGHT as u32, fps, kbps * 1000, preset);
        s.vbv_frames = vbv_frames;
        let mut encoder = Encoder::new(&api, &gpu.device, &texture, s)?;
        let (mut out, mut ms) = (Vec::new(), Vec::new());
        let (mut total, mut largest, mut first, mut qp) = (0, 0, 0, 0u64);
        for i in 0..fps as usize * 6 {
            scene.compose(i * 60 / fps as usize, &mut frame);
            gpu.upload(&texture, WIDTH as u32, &frame);
            let t = Instant::now();
            let packet = encoder.encode()?;
            ms.push(t.elapsed().as_secs_f64() * 1000.0);
            total += packet.data.len();
            qp += u64::from(packet.average_qp);
            if i == 0 {
                first = packet.data.len();
            } else {
                largest = largest.max(packet.data.len());
            }
            out.push(packet.data);
        }
        let name = format!("av1_{kbps}k_{fps}fps_{preset:?}_vbv{vbv_frames}.ivf");
        save_ivf(&dir.join(&name), s.width, s.height, fps, &out)?;
        let send_ms = |bytes: usize| bytes as f64 * 8.0 / f64::from(kbps);
        say(&format!(
            "{name}: 실제 {}kbps, 첫 장 {}KB({:.0}ms 분량), 가장 큰 장 {}KB({:.0}ms 분량), 평균 QP {}, 압축 {}",
            total * 8 / 6 / 1000,
            first / 1024,
            send_ms(first),
            largest / 1024,
            send_ms(largest),
            qp / out.len() as u64,
            times(ms)
        ));
    }
    Ok(())
}
