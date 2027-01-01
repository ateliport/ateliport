//! 사용법: ateli-nvenc-check [all | info | capture | parallel | lowrate | selftest]
//!
//! info     그래픽카드, 화면, NVENC 지원을 보여 준다.
//! capture  켜진 화면마다 5초 캡처하고 바로 압축해 본다(작은 창이 깜박인다).
//! parallel 1080p60 한 화면과 두 화면 동시 압축의 지연을 잰다.
//! lowrate  AV1 저속 설정별 실제 전송량을 재고 영상 파일을 남긴다.
//! selftest NVIDIA 없이 되는 부분(시험 화면 생성)만 확인한다.
//!
//! 화면 배치와 드라이버는 바꾸지 않는다. 결과는 실행 파일 옆 `ateli-nvenc-out`에 적는다.

#[cfg(windows)]
mod content;
#[cfg(windows)]
mod output;
#[cfg(windows)]
mod run;
#[cfg(windows)]
mod window;

#[cfg(windows)]
fn main() -> std::process::ExitCode {
    match run::run() {
        Ok(()) => std::process::ExitCode::SUCCESS,
        Err(e) => {
            output::say(&format!("결과: 실패. {e}"));
            std::process::ExitCode::FAILURE
        }
    }
}

#[cfg(not(windows))]
fn main() {
    println!("Windows에서만 실행합니다.");
}
