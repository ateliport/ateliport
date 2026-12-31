//! TCP 위의 틀: 길이 4바이트(빅 엔디언) + 내용. 길이를 넘으면 연결을 끊는다.

use std::io::{self, Read, Write};

use crate::WireError;

/// 제어 메시지(UTF-8 JSON) 하나의 최대 크기.
pub const MAX_CONTROL: usize = 64 * 1024;

pub fn write_frame(out: &mut impl Write, body: &[u8], max: usize) -> io::Result<()> {
    if body.len() > max {
        return Err(invalid(WireError::TooLong));
    }
    let mut packet = Vec::with_capacity(4 + body.len());
    packet.extend_from_slice(&(body.len() as u32).to_be_bytes());
    packet.extend_from_slice(body);
    out.write_all(&packet)?;
    out.flush()
}

/// 상대가 틀 사이에서 닫았으면 `Ok(None)`. 길이는 메모리를 잡기 전에 확인한다.
/// 오류가 나면 흐름의 위치를 알 수 없으므로 연결을 닫아야 한다.
pub fn read_frame(input: &mut impl Read, max: usize) -> io::Result<Option<Vec<u8>>> {
    let mut len = [0u8; 4];
    let mut got = 0;
    while got < 4 {
        match input.read(&mut len[got..]) {
            Ok(0) if got == 0 => return Ok(None),
            Ok(0) => return Err(io::ErrorKind::UnexpectedEof.into()),
            Ok(n) => got += n,
            Err(e) if e.kind() == io::ErrorKind::Interrupted => {}
            Err(e) => return Err(e),
        }
    }
    let len = u32::from_be_bytes(len) as usize;
    if len > max {
        return Err(invalid(WireError::TooLong));
    }
    let mut body = vec![0; len];
    input.read_exact(&mut body)?;
    Ok(Some(body))
}

pub(crate) fn invalid(error: impl std::error::Error + Send + Sync + 'static) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, error)
}
