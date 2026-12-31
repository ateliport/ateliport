//! 끝난 기준: 가짜 본체와 가짜 노트북이 연결되고 시험 화면을 주고받는다.

use std::io::{BufRead, BufReader, Read};
use std::net::TcpListener;
use std::process::{Command, Stdio};
use std::thread;

use ateli_proto::input::InputAction;
use ateli_proto::message::Version;
use ateli_testkit::*;

fn listen() -> (TcpListener, std::net::SocketAddr) {
    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let address = listener.local_addr().unwrap();
    (listener, address)
}

#[test]
fn connect_and_exchange_test_screens_and_input() {
    let (listener, address) = listen();
    let host = thread::spawn(move || run_host(&listener));
    let laptop = run_laptop(&LaptopConfig::new(address)).unwrap();
    let host = host.join().unwrap().unwrap();

    assert!(
        laptop.frames.iter().all(|n| *n >= 30),
        "{:?}",
        laptop.frames
    );
    assert_eq!(host.displays_applied, 2);
    assert!(host.displays_restored);
    let key = |code, down| InputAction::Key { code, down };
    // Shift를 누르고, A를 눌렀다 떼고, 끝날 때 Shift를 뗀다. 반복 묶음은 아무것도 더하지 않는다.
    assert_eq!(
        host.input,
        [
            key(0xA0, true),
            key(0x41, true),
            key(0x41, false),
            key(0xA0, false)
        ]
    );
}

#[test]
fn another_major_version_and_an_unknown_device_are_refused() {
    for (change, code) in [(true, "N03"), (false, "A01")] {
        let (listener, address) = listen();
        let host = thread::spawn(move || run_host(&listener));
        let mut config = LaptopConfig::new(address);
        if change {
            config.version = Version { major: 2, minor: 0 };
        } else {
            config.fingerprint = "c".repeat(64);
        }
        let error = run_laptop(&config).unwrap_err().to_string();
        assert_eq!(error, code);
        assert!(host.join().unwrap().is_err());
    }
}

/// Windows의 clippy에서는 `env!("CARGO_BIN_EXE_…")`가 컴파일되지 않아 실행할 때 읽는다.
fn program(name: &str) -> String {
    std::env::var(format!("CARGO_BIN_EXE_{name}")).unwrap()
}

#[test]
fn two_separate_programs_connect() {
    let mut host = Command::new(program("fake-host"))
        .stdout(Stdio::piped())
        .spawn()
        .unwrap();
    let mut lines = BufReader::new(host.stdout.take().unwrap());
    let mut first = String::new();
    lines.read_line(&mut first).unwrap();
    let address = first.trim().strip_prefix("listening ").unwrap();

    let laptop = Command::new(program("fake-laptop"))
        .arg(address)
        .output()
        .unwrap();
    let mut rest = String::new();
    lines.read_to_string(&mut rest).unwrap();
    assert!(
        laptop.status.success(),
        "{}",
        String::from_utf8_lossy(&laptop.stderr)
    );
    assert!(host.wait().unwrap().success());
    assert!(rest.contains("displays_restored=true"), "{rest}");
}
