//! 사용법: ateli-vdd-check list | probe [횟수] | park | restore <파일>
//!
//! list  지금 화면을 보여 준다. 아무것도 바꾸지 않는다.
//! probe 가상 모니터를 껐다 켜 보고 원래 배치로 되돌린다. 실제 모니터는 끄지 않는다.
//! park  가상 모니터를 끈 상태를 Windows에 저장한다(설치 단계 흉내).
//! restore 저장 파일이 남았을 때 되돌린다.

#[cfg(windows)]
fn main() -> std::process::ExitCode {
    match win::run() {
        Ok(()) => std::process::ExitCode::SUCCESS,
        Err(e) => {
            println!("결과: 실패. {e}");
            std::process::ExitCode::FAILURE
        }
    }
}

#[cfg(not(windows))]
fn main() {
    println!("Windows에서만 실행합니다.");
}

#[cfg(windows)]
mod win {
    use std::path::{Path, PathBuf};

    use ateli_display::{config, ops};
    use windows_sys::Win32::System::RemoteDesktop::{
        ProcessIdToSessionId, WTSGetActiveConsoleSessionId,
    };
    use windows_sys::Win32::System::Threading::GetCurrentProcessId;

    pub fn run() -> Result<(), String> {
        let args: Vec<String> = std::env::args().skip(1).collect();
        match args.first().map(String::as_str) {
            Some("list") => list(),
            Some("probe") => {
                let cycles = args.get(1).and_then(|s| s.parse().ok()).unwrap_or(3);
                probe(cycles)
            }
            Some("park") => {
                list()?;
                ops::turn_off_virtual(true)?;
                println!("가상 모니터를 끈 상태를 저장함");
                list()
            }
            Some("restore") => {
                let file = args.get(1).ok_or("저장 파일 경로가 필요함")?;
                println!("복원됨: {}", ops::restore(Path::new(file))?);
                Ok(())
            }
            _ => Err("list | probe [횟수] | park | restore <파일>".into()),
        }
    }

    fn list() -> Result<(), String> {
        let mut session = 0;
        // SAFETY: 출력 변수는 살아 있는 지역 변수다.
        unsafe { ProcessIdToSessionId(GetCurrentProcessId(), &mut session) };
        // SAFETY: 인자가 없는 조회 함수다.
        let console = unsafe { WTSGetActiveConsoleSessionId() };
        println!("세션 {session}, 콘솔 세션 {console}");
        let active = config::active()?;
        println!("켜진 화면 {}개:", active.paths.len());
        for line in ops::summary(&active) {
            println!("  {line}");
        }
        let all = config::query(windows_sys::Win32::Devices::Display::QDC_ALL_PATHS)?;
        let mut seen = Vec::new();
        for p in &all.paths {
            let id = (config::key(p.targetInfo.adapterId), p.targetInfo.id);
            if p.targetInfo.targetAvailable == 0 || seen.contains(&id) {
                continue;
            }
            seen.push(id);
            let (path, name) =
                config::target_name(p.targetInfo.adapterId, p.targetInfo.id).unwrap_or_default();
            println!(
                "  연결된 대상 {}: {name} [{path}] 가상={}",
                p.targetInfo.id,
                config::is_virtual(p)
            );
        }
        Ok(())
    }

    /// 어떤 이유로 끝나든 저장한 배치로 되돌린다.
    struct Restore {
        file: PathBuf,
        done: bool,
    }

    impl Drop for Restore {
        fn drop(&mut self) {
            if !self.done {
                match ops::restore(&self.file) {
                    Ok(step) => {
                        println!("중간에 멈춰 되돌림: {step}");
                        let _ = std::fs::remove_file(&self.file);
                    }
                    Err(e) => println!("되돌리지 못함: {e}. 저장 파일: {}", self.file.display()),
                }
            }
        }
    }

    fn probe(cycles: u32) -> Result<(), String> {
        list()?;
        let before = config::active()?;
        let file = std::env::temp_dir().join("ateli-layout.bin");
        config::save(&before, &file)
            .map_err(|e| format!("배치를 저장하지 못해 바꾸지 않음 ({}): {e}", file.display()))?;
        println!("배치 저장: {}", file.display());
        let mut guard = Restore { file, done: false };
        let original = ops::summary(&before);

        for cycle in 1..=cycles {
            for want in [1, 2] {
                println!("--- {cycle}회차, 가상 모니터 {want}대");
                ops::turn_off_virtual(false)?;
                println!("  꺼진 상태 확인");
                let how = ops::turn_on_virtual(want)?;
                println!("  켜짐. 방법 {how}");
                for line in ops::summary(&config::active()?) {
                    println!("    {line}");
                }
                let step = ops::restore(&guard.file)?;
                println!("  복원 단계 {step}");
            }
        }

        // 2단계(저장 파일)도 따로 확인한다.
        ops::turn_off_virtual(false)?;
        ops::turn_on_virtual(1)?;
        let saved = config::load(&guard.file).map_err(|e| e.to_string())?;
        let rc = config::set(
            Some(&saved),
            windows_sys::Win32::Devices::Display::SDC_APPLY
                | windows_sys::Win32::Devices::Display::SDC_USE_SUPPLIED_DISPLAY_CONFIG
                | windows_sys::Win32::Devices::Display::SDC_ALLOW_CHANGES,
        );
        std::thread::sleep(std::time::Duration::from_millis(500));
        let same = ops::summary(&config::active()?) == original;
        println!("저장 파일만으로 복원: SetDisplayConfig {rc}, 원래와 같음={same}");

        ops::restore(&guard.file)?;
        guard.done = true;
        std::fs::remove_file(&guard.file).map_err(|e| e.to_string())?;
        if rc != 0 || !same {
            return Err("저장 파일 복원이 원래 배치와 다름".into());
        }
        println!(
            "결과: 성공. 배치 변경만으로 꺼 둔 가상 모니터 1대·2대를 {cycles}회 켰고 매번 되돌림."
        );
        Ok(())
    }
}
