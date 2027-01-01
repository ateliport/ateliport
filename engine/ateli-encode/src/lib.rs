//! 확인용 코드(2번): D3D11 텍스처를 NVENC AV1로 압축할 수 있는가.
//!
//! NVENC 머리 파일은 MIT 문구가 붙은 FFmpeg/nv-codec-headers에서 옮겼다(`sys.rs`).
//! `nvEncodeAPI64.dll`은 NVIDIA 드라이버에 들어 있는 것을 실행할 때 불러온다.
//! 본 제작의 압축기가 아니다.
#![cfg(windows)]

mod nvenc;
#[allow(
    dead_code,
    non_camel_case_types,
    non_snake_case,
    non_upper_case_globals,
    unused_imports,
    clippy::all
)]
#[rustfmt::skip]
mod sys;

pub use nvenc::{Encoder, Frame, Nvenc, Preset, Settings};
