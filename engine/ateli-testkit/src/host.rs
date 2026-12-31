//! 가짜 본체: 노트북 한 대를 받아 `bye`나 연결 끊김까지 시험 화면을 보낸다.

use std::io;
use std::net::{SocketAddr, TcpListener, TcpStream};
use std::sync::mpsc::{self, TryRecvError};
use std::thread;
use std::time::{Duration, Instant};

use ateli_proto::api::*;
use ateli_proto::channel::{DataChannel, InputPacket};
use ateli_proto::input::{InputAction, InputReceiver};
use ateli_proto::message::*;
use ateli_proto::session::{CleanupStep, clean_up};
use ateli_proto::{Envelope, ErrorCode, Message, PROTOCOL_VERSION};

use crate::{ALLOWED_FINGERPRINT, FakeDisplays, LoopbackTransport, RecordingInjector, TestScreen};

const SESSION: &str = "test-session";
const LIMIT: Duration = Duration::from_secs(20);

#[derive(Debug)]
pub struct HostReport {
    /// 재현한 입력. 끝날 때 뗀 것까지.
    pub input: Vec<InputAction>,
    pub displays_applied: usize,
    pub displays_restored: bool,
    pub frames_sent: u64,
}

fn bad(what: impl std::fmt::Display) -> io::Error {
    io::Error::other(what.to_string())
}

fn expect(stream: &mut TcpStream) -> io::Result<Envelope> {
    read_message(stream)?.ok_or_else(|| bad("laptop closed"))
}

fn reply(stream: &mut TcpStream, id: u64, body: Message) -> io::Result<()> {
    Envelope {
        id,
        session: SESSION.into(),
        body,
    }
    .write_to(stream)
}

fn refuse(stream: &mut TcpStream, id: u64, code: ErrorCode) -> io::Error {
    let _ = reply(
        stream,
        id,
        Message::Error {
            code,
            message: code.meaning().into(),
            recoverable: false,
        },
    );
    bad(format!("refused: {code:?}"))
}

/// `listener`는 loopback이어야 한다. 노트북 한 대를 처리하고 돌아온다.
pub fn run_host(listener: &TcpListener) -> io::Result<HostReport> {
    if !listener.local_addr()?.ip().is_loopback() {
        return Err(bad("the fake host is loopback only"));
    }
    let (mut tcp, _) = listener.accept()?;
    tcp.set_read_timeout(Some(LIMIT))?;

    let first = expect(&mut tcp)?;
    let Message::Hello(hello) = first.body else {
        return Err(bad("expected hello"));
    };
    if !hello.version.compatible_with(PROTOCOL_VERSION) {
        return Err(refuse(&mut tcp, first.id, ErrorCode::N03));
    }
    if hello.fingerprint != ALLOWED_FINGERPRINT {
        return Err(refuse(&mut tcp, first.id, ErrorCode::A01));
    }
    let raw = CodecSupport {
        codec: Codec::Raw,
        chroma: Chroma::Yuv444,
    };
    let ack = Hello {
        version: PROTOCOL_VERSION,
        fingerprint: "b".repeat(64),
        channel: ChannelRole::Control,
        codecs: vec![raw],
        features: Vec::new(),
    };
    reply(&mut tcp, first.id, Message::HelloAck(ack))?;

    let open = expect(&mut tcp)?;
    let Message::SessionOpen {
        monitors,
        udp_offer,
        ..
    } = open.body
    else {
        return Err(bad("expected session_open"));
    };
    let peer: SocketAddr = udp_offer.parse().map_err(bad)?;
    let mut net = LoopbackTransport::bind().map_err(bad)?;
    net.connect(peer).map_err(bad)?;
    let screens: Vec<u8> = (0..monitors.len().min(2) as u8).collect();
    let answer = net.local_addr().map_err(bad)?;
    reply(
        &mut tcp,
        open.id,
        Message::SessionReady {
            codec: raw,
            screens: screens.clone(),
            udp_port: answer.port(),
            udp_answer: answer.to_string(),
        },
    )?;

    let set = expect(&mut tcp)?;
    let Message::DisplaysSet { displays } = set.body else {
        return Err(bad("expected displays_set"));
    };
    let mut monitor = FakeDisplays::default();
    let applied = monitor.apply(&displays).map_err(bad)?;
    let displays_applied = applied.len();
    reply(
        &mut tcp,
        set.id,
        Message::DisplaysApplied { displays: applied },
    )?;

    // 제어 연결은 따로 읽고, `bye`나 끊김이 오면 끝낸다.
    tcp.set_read_timeout(None)?;
    let (done, ended) = mpsc::channel();
    let mut reader = tcp.try_clone()?;
    thread::spawn(move || {
        while let Ok(Some(message)) = read_message(&mut reader) {
            if matches!(message.body, Message::Bye { .. }) {
                break;
            }
        }
        let _ = done.send(());
    });

    let mut sources: Vec<TestScreen> = screens.into_iter().map(TestScreen::new).collect();
    let mut receiver = InputReceiver::default();
    let mut injector = RecordingInjector::default();
    let mut frames_sent = 0;
    let started = Instant::now();
    while matches!(ended.try_recv(), Err(TryRecvError::Empty)) && started.elapsed() < LIMIT {
        for source in &mut sources {
            if let Some(frame) = source.next_frame().map_err(bad)? {
                // 노트북이 먼저 닫았을 수 있다. 종료는 제어 연결로 판단한다.
                let _ = net.send_frame(&frame);
                frames_sent += 1;
            }
        }
        let next = Instant::now() + Duration::from_millis(16);
        while let Ok(Some(event)) = net.poll(next.saturating_duration_since(Instant::now())) {
            if let TransportEvent::Data(DataChannel::Input, data) = event
                && let Ok(InputPacket::State(state)) = InputPacket::decode(&data)
            {
                for action in receiver.apply(&state, Instant::now()) {
                    injector.inject(action).map_err(bad)?;
                }
            }
        }
        for action in receiver.check_silence(Instant::now()) {
            injector.inject(action).map_err(bad)?;
        }
    }

    let failed = clean_up(|step| match step {
        CleanupStep::ReleaseKeys => receiver
            .release_all()
            .into_iter()
            .try_for_each(|a| injector.inject(a)),
        CleanupStep::RestoreDisplays => monitor.restore(),
        CleanupStep::DetachUsb | CleanupStep::StopProcesses => Ok(()),
    });
    if !failed.is_empty() {
        return Err(bad("cleanup failed"));
    }
    Ok(HostReport {
        input: injector.0,
        displays_applied,
        displays_restored: monitor.restored,
        frames_sent,
    })
}
