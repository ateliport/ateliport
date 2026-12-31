//! 파일 연결(TCP). 첫 메시지는 `channel: file`인 `hello`, 그 뒤는 `frame`으로 싼 이진 기록.
//! 목록과 이어받을 위치(`file_offer`, `file_accept`)는 제어 연결로 주고받는다.
//! 확인 값은 BLAKE3(32바이트). 이 crate는 계산하지 않는다.

use std::time::Duration;

use crate::WireError;
use crate::wire::Reader;

pub const CHUNK_SIZE: usize = 1024 * 1024;
pub const MAX_RECORD: usize = CHUNK_SIZE + 64;
/// 보내는 동안 왕복 시간이 평소보다 이만큼 늘면 속도를 절반으로 줄인다.
pub const SLOW_DOWN_RTT_RISE: Duration = Duration::from_millis(30);
pub const SPEED_UP_EVERY: Duration = Duration::from_secs(2);

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum FileRecord {
    Chunk {
        transfer_id: u64,
        file: u32,
        index: u64,
        hash: [u8; 32],
        data: Vec<u8>,
    },
    /// 파일 전체의 확인 값.
    End {
        transfer_id: u64,
        file: u32,
        hash: [u8; 32],
    },
    /// 원본이 전송 중에 바뀌어 처음부터 다시 보낸다.
    Restart { transfer_id: u64, file: u32 },
}

impl FileRecord {
    pub fn encode(&self) -> Result<Vec<u8>, WireError> {
        let mut out = Vec::new();
        let head = |out: &mut Vec<u8>, kind: u8, transfer: u64, file: u32| {
            out.push(kind);
            out.extend_from_slice(&transfer.to_be_bytes());
            out.extend_from_slice(&file.to_be_bytes());
        };
        match self {
            Self::Chunk {
                transfer_id,
                file,
                index,
                hash,
                data,
            } => {
                if data.len() > CHUNK_SIZE {
                    return Err(WireError::TooLong);
                }
                head(&mut out, 1, *transfer_id, *file);
                out.extend_from_slice(&index.to_be_bytes());
                out.extend_from_slice(hash);
                out.extend_from_slice(data);
            }
            Self::End {
                transfer_id,
                file,
                hash,
            } => {
                head(&mut out, 2, *transfer_id, *file);
                out.extend_from_slice(hash);
            }
            Self::Restart { transfer_id, file } => head(&mut out, 3, *transfer_id, *file),
        }
        Ok(out)
    }

    pub fn decode(data: &[u8]) -> Result<Self, WireError> {
        let mut r = Reader::new(data);
        let kind = r.u8()?;
        let (transfer_id, file) = (r.u64()?, r.u32()?);
        let record = match kind {
            1 => {
                let index = r.u64()?;
                let hash = r.array()?;
                let len = data.len() - (1 + 8 + 4 + 8 + 32);
                if len > CHUNK_SIZE {
                    return Err(WireError::TooLong);
                }
                Self::Chunk {
                    transfer_id,
                    file,
                    index,
                    hash,
                    data: r.bytes(len)?.to_vec(),
                }
            }
            2 => Self::End {
                transfer_id,
                file,
                hash: r.array()?,
            },
            3 => Self::Restart { transfer_id, file },
            kind => return Err(WireError::UnknownKind(kind)),
        };
        r.end()?;
        Ok(record)
    }
}
