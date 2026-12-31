//! 가짜 노트북: 연결해 두 화면을 받고, 입력을 보낸 뒤 `bye`로 끝낸다.

use std::io;
use std::net::{SocketAddr, TcpStream};
use std::time::{Duration, Instant};

use ateli_proto::api::*;
use ateli_proto::channel::{DataChannel, InputPacket};
use ateli_proto::input::InputSender;
use ateli_proto::message::*;
use ateli_proto::{Envelope, Message, PROTOCOL_VERSION};

use crate::{ALLOWED_FINGERPRINT, LoopbackTransport, TestViewer};

pub struct LaptopConfig {
    pub host: SocketAddr,
    pub version: Version,
    pub fingerprint: String,
    /// 화면마다 온전히 받아야 하는 장 수.
    pub frames_per_screen: u32,
}

impl LaptopConfig {
    pub fn new(host: SocketAddr) -> Self {
        Self {
            host,
            version: PROTOCOL_VERSION,
            fingerprint: ALLOWED_FINGERPRINT.into(),
            frames_per_screen: 30,
        }
    }
}

#[derive(Debug)]
pub struct LaptopReport {
    pub frames: [u32; 2],
}

/// 시험에서 누른 채 두는 키(왼쪽 Shift). 본체는 끝날 때 떼야 한다.
pub const HELD_KEY: u16 = 0xA0;
/// 눌렀다 바로 떼는 키(A).
pub const TAPPED_KEY: u16 = 0x41;

fn bad(what: impl std::fmt::Display) -> io::Error {
    io::Error::other(what.to_string())
}

fn request(tcp: &mut TcpStream, id: u64, session: &str, body: Message) -> io::Result<Envelope> {
    Envelope {
        id,
        session: session.into(),
        body,
    }
    .write_to(tcp)?;
    let answer = read_message(tcp)?.ok_or_else(|| bad("host closed"))?;
    if let Message::Error { code, .. } = answer.body {
        return Err(bad(format!("{code:?}")));
    }
    if answer.id != id {
        return Err(bad("answer for another request"));
    }
    Ok(answer)
}

pub fn run_laptop(config: &LaptopConfig) -> io::Result<LaptopReport> {
    if !config.host.ip().is_loopback() {
        return Err(bad("the fake laptop is loopback only"));
    }
    let limit = Duration::from_secs(10);
    let mut tcp = TcpStream::connect_timeout(&config.host, limit)?;
    tcp.set_read_timeout(Some(limit))?;

    let hello = Hello {
        version: config.version,
        fingerprint: config.fingerprint.clone(),
        channel: ChannelRole::Control,
        codecs: vec![CodecSupport {
            codec: Codec::Raw,
            chroma: Chroma::Yuv444,
        }],
        features: Vec::new(),
    };
    let ack = request(&mut tcp, 1, "", Message::Hello(hello))?;
    let Message::HelloAck(host) = ack.body else {
        return Err(bad("expected hello_ack"));
    };

    let mut net = LoopbackTransport::bind().map_err(bad)?;
    let monitor = |screen: u8| DisplaySpec {
        screen,
        width: 1920,
        height: 1080,
        x: i32::from(screen) * 1920,
        y: 0,
        refresh_hz: 60,
        scale_percent: 100,
    };
    let monitors = vec![monitor(0), monitor(1)];
    let open = Message::SessionOpen {
        monitors: monitors.clone(),
        codecs: host.codecs,
        take_over: false,
        udp_offer: net.local_addr().map_err(bad)?.to_string(),
    };
    let ready = request(&mut tcp, 2, "", open)?;
    let session = ready.session.clone();
    let Message::SessionReady { udp_answer, .. } = ready.body else {
        return Err(bad("expected session_ready"));
    };
    net.connect(udp_answer.parse().map_err(bad)?).map_err(bad)?;
    let set = Message::DisplaysSet { displays: monitors };
    request(&mut tcp, 3, &session, set)?;

    let mut input = InputSender::default();
    input.set(HELD_KEY, true);
    input.set(TAPPED_KEY, true);
    input.set(TAPPED_KEY, false);

    let mut viewer = TestViewer::default();
    let started = Instant::now();
    // 입력이 여러 번 나가도록 적어도 200ms는 머문다.
    while viewer.intact.iter().any(|n| *n < config.frames_per_screen)
        || started.elapsed() < Duration::from_millis(200)
    {
        if started.elapsed() > limit {
            return Err(bad(format!("only got {:?} frames", viewer.intact)));
        }
        if let Some(state) = input.poll(Instant::now()) {
            net.send_data(DataChannel::Input, &InputPacket::State(state).encode())
                .map_err(bad)?;
        }
        if let Some(TransportEvent::Frame(frame)) =
            net.poll(Duration::from_millis(5)).map_err(bad)?
        {
            viewer.present(frame).map_err(bad)?;
        }
    }

    Envelope {
        id: 4,
        session,
        body: Message::Bye {
            reason: "test done".into(),
        },
    }
    .write_to(&mut tcp)?;
    Ok(LaptopReport {
        frames: viewer.intact,
    })
}
