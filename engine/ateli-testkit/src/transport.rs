//! `ateli-net` 대신 쓰는 가짜 통로. UDP 조각 나누기만 하고 암호화, 재전송, 대기열 제한은 없다.
//! 조각 형식은 이 시험 도구만의 것이며 실제 전송 규격이 아니다.

use std::collections::HashMap;
use std::io;
use std::net::{SocketAddr, UdpSocket};
use std::time::{Duration, Instant};

use ateli_proto::api::*;
use ateli_proto::channel::DataChannel;
use ateli_proto::message::Codec;

const PART: usize = 1200;
const HEADER: usize = 1 + 4 + 2 + 2;

pub struct LoopbackTransport {
    socket: UdpSocket,
    peer: Option<SocketAddr>,
    next_id: u32,
    partial: HashMap<(u8, u32), Vec<Option<Vec<u8>>>>,
}

fn failed(error: io::Error) -> ApiError {
    ApiError::new(format!("udp: {error}"))
}

impl LoopbackTransport {
    pub fn bind() -> ApiResult<Self> {
        Ok(Self {
            socket: UdpSocket::bind("127.0.0.1:0").map_err(failed)?,
            peer: None,
            next_id: 0,
            partial: HashMap::new(),
        })
    }

    pub fn local_addr(&self) -> ApiResult<SocketAddr> {
        self.socket.local_addr().map_err(failed)
    }

    pub fn connect(&mut self, peer: SocketAddr) -> ApiResult<()> {
        if !peer.ip().is_loopback() {
            return Err(ApiError::new("the fake transport is loopback only"));
        }
        self.peer = Some(peer);
        Ok(())
    }

    /// 종류: 0 화면, 1 소리, 2 입력 통로, 3 커서 통로.
    fn send(&mut self, kind: u8, body: &[u8]) -> ApiResult<()> {
        let peer = self.peer.ok_or_else(|| ApiError::new("no peer"))?;
        self.next_id = self.next_id.wrapping_add(1);
        let count = body.len().div_ceil(PART).max(1);
        let count16 = u16::try_from(count).map_err(|_| ApiError::new("too large"))?;
        for index in 0..count {
            let part = &body[index * PART..body.len().min((index + 1) * PART)];
            let mut packet = vec![kind];
            packet.extend_from_slice(&self.next_id.to_be_bytes());
            packet.extend_from_slice(&(index as u16).to_be_bytes());
            packet.extend_from_slice(&count16.to_be_bytes());
            packet.extend_from_slice(part);
            self.socket.send_to(&packet, peer).map_err(failed)?;
        }
        Ok(())
    }

    fn accept(&mut self, packet: &[u8]) -> Option<TransportEvent> {
        if packet.len() < HEADER {
            return None;
        }
        let kind = packet[0];
        let id = u32::from_be_bytes(packet[1..5].try_into().ok()?);
        let index = usize::from(u16::from_be_bytes(packet[5..7].try_into().ok()?));
        let count = usize::from(u16::from_be_bytes(packet[7..9].try_into().ok()?));
        if index >= count {
            return None;
        }
        // 오래된 미완성 묶음은 버린다.
        self.partial.retain(|key, _| id.wrapping_sub(key.1) < 32);
        let parts = self
            .partial
            .entry((kind, id))
            .or_insert_with(|| vec![None; count]);
        *parts.get_mut(index)? = Some(packet[HEADER..].to_vec());
        if parts.iter().any(Option::is_none) {
            return None;
        }
        let body: Vec<u8> = self
            .partial
            .remove(&(kind, id))?
            .into_iter()
            .flatten()
            .flatten()
            .collect();
        match kind {
            0 => Some(TransportEvent::Frame(EncodedFrame {
                screen: *body.first()?,
                codec: Codec::Raw,
                keyframe: *body.get(1)? != 0,
                capture_time_us: u64::from_be_bytes(body.get(2..10)?.try_into().ok()?),
                data: body[10..].to_vec(),
            })),
            1 => Some(TransportEvent::Audio(AudioPacket {
                capture_time_us: u64::from_be_bytes(body.get(..8)?.try_into().ok()?),
                data: body[8..].to_vec(),
            })),
            2 => Some(TransportEvent::Data(DataChannel::Input, body)),
            3 => Some(TransportEvent::Data(DataChannel::Cursor, body)),
            _ => None,
        }
    }
}

impl Transport for LoopbackTransport {
    fn send_frame(&mut self, frame: &EncodedFrame) -> ApiResult<()> {
        if frame.codec != Codec::Raw {
            return Err(ApiError::new(
                "the fake transport carries raw test frames only",
            ));
        }
        let mut body = vec![frame.screen, u8::from(frame.keyframe)];
        body.extend_from_slice(&frame.capture_time_us.to_be_bytes());
        body.extend_from_slice(&frame.data);
        self.send(0, &body)
    }

    fn send_audio(&mut self, packet: &AudioPacket) -> ApiResult<()> {
        let mut body = packet.capture_time_us.to_be_bytes().to_vec();
        body.extend_from_slice(&packet.data);
        self.send(1, &body)
    }

    fn send_data(&mut self, channel: DataChannel, data: &[u8]) -> ApiResult<()> {
        let kind = match channel {
            DataChannel::Input => 2,
            DataChannel::Cursor => 3,
        };
        self.send(kind, data)
    }

    fn poll(&mut self, timeout: Duration) -> ApiResult<Option<TransportEvent>> {
        let deadline = Instant::now() + timeout;
        let mut buffer = [0u8; HEADER + PART];
        loop {
            let left = deadline.saturating_duration_since(Instant::now());
            if left.is_zero() {
                return Ok(None);
            }
            self.socket.set_read_timeout(Some(left)).map_err(failed)?;
            match self.socket.recv_from(&mut buffer) {
                Ok((len, from)) if Some(from) == self.peer => {
                    if let Some(event) = self.accept(&buffer[..len]) {
                        return Ok(Some(event));
                    }
                }
                Ok(_) => {}
                // Windows는 상대가 먼저 닫으면 ConnectionReset을 돌려준다.
                Err(e)
                    if matches!(
                        e.kind(),
                        io::ErrorKind::WouldBlock
                            | io::ErrorKind::TimedOut
                            | io::ErrorKind::ConnectionReset
                    ) => {}
                Err(e) => return Err(failed(e)),
            }
        }
    }
}
