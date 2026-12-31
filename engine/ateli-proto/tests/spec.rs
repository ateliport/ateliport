//! 규격의 "끝내기 전에" 시험: 길이 초과, 깨진 JSON, 모르는 메시지, 옛 번호의 입력 묶음.

use std::time::{Duration, Instant};

use ateli_proto::channel::{CursorPacket, Gamepad, GamepadReceiver, InputPacket};
use ateli_proto::file::{CHUNK_SIZE, FileRecord, MAX_RECORD};
use ateli_proto::frame::{MAX_CONTROL, read_frame, write_frame};
use ateli_proto::input::*;
use ateli_proto::message::*;
use ateli_proto::session::{CleanupStep, ConnectionState, clean_up};
use ateli_proto::*;

fn envelope(body: Message) -> Envelope {
    Envelope {
        id: 7,
        session: "s".into(),
        body,
    }
}

fn hello() -> Hello {
    Hello {
        version: PROTOCOL_VERSION,
        fingerprint: "ab".repeat(32),
        channel: ChannelRole::Control,
        codecs: vec![CodecSupport {
            codec: Codec::Av1,
            chroma: Chroma::Yuv420,
        }],
        features: vec!["clipboard".into()],
    }
}

fn every_message() -> Vec<Message> {
    let display = DisplaySpec {
        screen: 0,
        width: 1920,
        height: 1080,
        x: 0,
        y: 0,
        refresh_hz: 60,
        scale_percent: 100,
    };
    let codec = CodecSupport {
        codec: Codec::Hevc,
        chroma: Chroma::Yuv444,
    };
    vec![
        Message::Hello(hello()),
        Message::HelloAck(hello()),
        Message::PairRequest {
            name: "laptop".into(),
            fingerprint: "f".into(),
        },
        Message::PairResult {
            result: PairResult::Timeout,
        },
        Message::SessionOpen {
            monitors: vec![display],
            codecs: vec![codec],
            take_over: false,
            udp_offer: "o".into(),
        },
        Message::SessionReady {
            codec,
            screens: vec![0, 1],
            udp_port: UDP_PORT,
            udp_answer: "a".into(),
        },
        Message::DisplaysSet {
            displays: vec![display],
        },
        Message::DisplaysApplied {
            displays: vec![display],
        },
        Message::QualityHint {
            screen: 1,
            stalled: true,
            hidden: false,
            precise_color: true,
        },
        Message::UsbOffer {
            device: UsbDevice {
                bus_id: "1-2".into(),
                vendor_id: 1,
                product_id: 2,
                name: "tablet".into(),
                interfaces: vec![UsbInterface {
                    class: 3,
                    subclass: 0,
                    protocol: 0,
                }],
            },
        },
        Message::UsbDecision {
            bus_id: "1-2".into(),
            mode: UsbMode::Forward,
        },
        Message::UsbState {
            bus_id: "1-2".into(),
            state: UsbState::Failed,
            error: Some(ErrorCode::U02),
        },
        Message::FileOffer {
            transfer_id: 1,
            files: vec![FileEntry {
                path: "a/b.fbx".into(),
                size: 5,
                modified_unix_ms: 0,
            }],
            more: false,
        },
        Message::FileAccept {
            transfer_id: 1,
            free_bytes: 10,
            have: vec![ReceivedChunks {
                file: 0,
                ranges: vec![(0, 3)],
            }],
            rejected: vec![RejectedFile {
                file: 1,
                code: ErrorCode::F03,
            }],
            more: false,
        },
        Message::ClipboardSet {
            text: "안녕".into(),
            origin: "f".into(),
        },
        Message::Stats {
            rtt_ms: 1,
            frame_age_ms: 2,
            fps: 60,
            kbps: 100,
            skipped: 0,
        },
        Message::Error {
            code: ErrorCode::V02,
            message: "m".into(),
            recoverable: true,
        },
        Message::Bye {
            reason: "done".into(),
        },
    ]
}

#[test]
fn every_message_round_trips_and_is_known() {
    let all = every_message();
    assert_eq!(all.len(), KNOWN_TYPES.len());
    for (body, name) in all.into_iter().zip(KNOWN_TYPES) {
        let sent = envelope(body);
        let bytes = sent.encode().unwrap();
        let json: serde_json::Value = serde_json::from_slice(&bytes).unwrap();
        assert_eq!(json["type"], *name);
        assert_eq!(json["id"], 7);
        assert_eq!(json["session"], "s");
        assert_eq!(Envelope::decode(&bytes).unwrap(), Received::Known(sent));
    }
}

#[test]
fn unknown_messages_fields_and_values_are_tolerated() {
    let unknown = br#"{"type":"from_the_future","id":1,"session":""}"#;
    assert_eq!(Envelope::decode(unknown).unwrap(), Received::Unknown);
    let extra = br#"{"type":"bye","id":1,"session":"","reason":"r","new_field":3}"#;
    assert!(matches!(
        Envelope::decode(extra).unwrap(),
        Received::Known(_)
    ));
    let code =
        br#"{"type":"error","id":1,"session":"","code":"Z99","message":"","recoverable":true}"#;
    let Received::Known(e) = Envelope::decode(code).unwrap() else {
        panic!()
    };
    assert!(matches!(
        e.body,
        Message::Error {
            code: ErrorCode::Unknown,
            ..
        }
    ));
}

#[test]
fn broken_json_is_refused() {
    for bad in [
        &b"{"[..],
        b"[]",
        b"\xff\xfe",
        br#"{"id":1,"session":""}"#,
        br#"{"type":"bye","session":"","reason":""}"#,
        br#"{"type":"bye","id":1,"session":""}"#,
    ] {
        assert!(Envelope::decode(bad).is_err());
    }
}

#[test]
fn oversize_is_refused_before_allocating() {
    let mut huge = &u32::MAX.to_be_bytes()[..];
    assert!(read_frame(&mut huge, MAX_CONTROL).is_err());
    assert!(write_frame(&mut Vec::new(), &vec![0; MAX_CONTROL + 1], MAX_CONTROL).is_err());
    let clip = |text: String| {
        envelope(Message::ClipboardSet {
            text,
            origin: "f".into(),
        })
        .encode()
    };
    assert!(clip("a".repeat(MAX_CLIPBOARD)).is_ok());
    assert_eq!(clip("a".repeat(MAX_CLIPBOARD + 1)), Err(WireError::TooLong));
    // 48KB 이하라도 JSON에서 늘어나 64KB를 넘으면 보내지 않는다.
    assert_eq!(clip("\n".repeat(MAX_CLIPBOARD)), Err(WireError::TooLong));
}

#[test]
fn a_cut_frame_is_an_error_and_a_clean_close_is_not() {
    assert!(read_frame(&mut &[][..], MAX_CONTROL).unwrap().is_none());
    assert!(read_frame(&mut &[0, 0][..], MAX_CONTROL).is_err());
    assert!(read_frame(&mut &[0, 0, 0, 5, 1][..], MAX_CONTROL).is_err());
}

#[test]
fn versions() {
    let v: Version = "1.3".parse().unwrap();
    assert!(v.compatible_with(PROTOCOL_VERSION));
    assert!(
        !"2.0"
            .parse::<Version>()
            .unwrap()
            .compatible_with(PROTOCOL_VERSION)
    );
    assert!("1".parse::<Version>().is_err());
    let mine = vec!["a".to_string(), "b".to_string()];
    assert_eq!(common_features(&mine, &["b".to_string()]), ["b"]);
}

fn send(sender: &mut InputSender, at: Instant) -> InputState {
    let state = sender.poll(at).unwrap();
    let bytes = InputPacket::State(state.clone()).encode();
    assert_eq!(
        InputPacket::decode(&bytes).unwrap(),
        InputPacket::State(state.clone())
    );
    state
}

#[test]
fn old_and_repeated_input_bundles_do_nothing() {
    let (mut sender, mut receiver, now) = (
        InputSender::default(),
        InputReceiver::default(),
        Instant::now(),
    );
    sender.set(0x41, true);
    let old = send(&mut sender, now);
    sender.set(0x41, false);
    let new = send(&mut sender, now);
    assert_eq!(
        receiver.apply(&new, now).len(),
        2,
        "lost press is replayed, then release"
    );
    assert!(receiver.apply(&old, now).is_empty());
    assert!(receiver.apply(&new, now).is_empty());
}

#[test]
fn a_short_tap_survives_loss_and_is_not_replayed_twice() {
    let (mut sender, mut receiver, now) = (
        InputSender::default(),
        InputReceiver::default(),
        Instant::now(),
    );
    sender.set(MOUSE_LEFT, true);
    sender.set(MOUSE_LEFT, false);
    let first = send(&mut sender, now);
    let key = |down| InputAction::Key {
        code: MOUSE_LEFT,
        down,
    };
    assert_eq!(receiver.apply(&first, now), [key(true), key(false)]);
    let repeat = send(&mut sender, now + REPEAT_AFTER_CHANGE);
    assert!(receiver.apply(&repeat, now).is_empty());
}

#[test]
fn keys_are_released_after_one_second_of_silence() {
    let (mut sender, mut receiver, now) = (
        InputSender::default(),
        InputReceiver::default(),
        Instant::now(),
    );
    sender.set(0xA0, true);
    receiver.apply(&send(&mut sender, now), now);
    assert!(
        receiver
            .check_silence(now + Duration::from_millis(999))
            .is_empty()
    );
    assert_eq!(
        receiver.check_silence(now + SILENCE_RELEASE),
        [InputAction::Key {
            code: 0xA0,
            down: false
        }]
    );
    // 노트북이 여전히 누르고 있으면 다음 묶음이 다시 누른다.
    let next = send(&mut sender, now + SILENCE_RELEASE);
    assert_eq!(
        receiver.apply(&next, now + SILENCE_RELEASE),
        [InputAction::Key {
            code: 0xA0,
            down: true
        }]
    );
}

#[test]
fn send_schedule_is_now_then_twice_then_while_held() {
    let (mut sender, start) = (InputSender::default(), Instant::now());
    sender.set(0x10, true);
    let sent: Vec<u64> = (0..200)
        .filter(|ms| sender.poll(start + Duration::from_millis(*ms)).is_some())
        .collect();
    assert_eq!(sent, [0, 20, 40, 90, 140, 190]);
    sender.set(0x10, false);
    let sent = (200..500)
        .filter(|ms| sender.poll(start + Duration::from_millis(*ms)).is_some())
        .count();
    assert_eq!(sent, 3);
}

#[test]
fn motion_and_wheel_are_differences_of_totals() {
    let (mut sender, mut receiver, now) = (
        InputSender::default(),
        InputReceiver::default(),
        Instant::now(),
    );
    sender.move_by(5, -3);
    let _lost = send(&mut sender, now);
    sender.move_by(1, 1);
    sender.wheel(120, 0);
    assert_eq!(
        receiver.apply(&send(&mut sender, now), now),
        [
            InputAction::MoveBy { dx: 6, dy: -2 },
            InputAction::Wheel {
                vertical: 120,
                horizontal: 0
            }
        ]
    );
}

#[test]
fn gamepad_goes_neutral_after_silence() {
    let (mut receiver, now) = (GamepadReceiver::default(), Instant::now());
    let pad = Gamepad {
        seq: 2,
        buttons: 1,
        left_x: -5,
        ..Gamepad::default()
    };
    let bytes = InputPacket::Gamepad(pad).encode();
    assert_eq!(
        InputPacket::decode(&bytes).unwrap(),
        InputPacket::Gamepad(pad)
    );
    assert!(receiver.apply(pad, now).is_some());
    assert!(receiver.apply(Gamepad { seq: 1, ..pad }, now).is_none());
    let neutral = receiver.check_silence(now + SILENCE_RELEASE).unwrap();
    assert_eq!((neutral.buttons, neutral.left_x), (0, 0));
    assert!(receiver.check_silence(now + SILENCE_RELEASE * 2).is_none());
}

#[test]
fn binary_records_round_trip_and_refuse_damage() {
    let shape = CursorPacket::Shape {
        shape: 1,
        width: 2,
        height: 1,
        hot_x: 0,
        hot_y: 0,
        rgba: vec![9; 8],
    };
    assert_eq!(CursorPacket::decode(&shape.encode()).unwrap(), shape);
    let chunk = FileRecord::Chunk {
        transfer_id: 1,
        file: 2,
        index: 3,
        hash: [4; 32],
        data: vec![5; CHUNK_SIZE],
    };
    let bytes = chunk.encode().unwrap();
    assert!(bytes.len() <= MAX_RECORD);
    assert_eq!(FileRecord::decode(&bytes).unwrap(), chunk);
    let end = FileRecord::End {
        transfer_id: 1,
        file: 2,
        hash: [0; 32],
    };
    assert_eq!(FileRecord::decode(&end.encode().unwrap()).unwrap(), end);

    // 어떤 바이트 묶음도 죽지 않고 오류로 끝난다.
    let mut seed = 0x2545_F491_4F6C_DD1Du64;
    for _ in 0..20_000 {
        let mut next = || {
            seed ^= seed << 13;
            seed ^= seed >> 7;
            seed ^= seed << 17;
            seed
        };
        let len = (next() % 120) as usize;
        let mut data: Vec<u8> = (0..len).map(|_| next() as u8).collect();
        if let Some(kind) = data.first_mut() {
            *kind %= 5;
        }
        let _ = InputPacket::decode(&data);
        let _ = CursorPacket::decode(&data);
        let _ = FileRecord::decode(&data);
        let _ = Envelope::decode(&data);
    }
    for cut in 0..shape.encode().len() {
        assert!(CursorPacket::decode(&shape.encode()[..cut]).is_err());
    }
}

#[test]
fn cleanup_goes_on_after_a_failed_step() {
    let mut done = Vec::new();
    let failed = clean_up(|step| {
        done.push(step);
        if step == CleanupStep::DetachUsb {
            Err("x")
        } else {
            Ok(())
        }
    });
    assert_eq!(done, session::CLEANUP_ORDER);
    assert_eq!(failed, [(CleanupStep::DetachUsb, "x")]);
    assert_eq!(
        ConnectionState::Connected.on_timeout(),
        ConnectionState::CleaningUp
    );
    assert_eq!(
        ConnectionState::CleaningUp.on_timeout(),
        ConnectionState::Off
    );
}
