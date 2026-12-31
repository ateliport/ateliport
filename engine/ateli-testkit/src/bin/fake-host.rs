//! 노트북 한 대를 받는다. 첫 줄에 듣는 주소를 적는다.

use std::io::{self, Write};
use std::net::TcpListener;

fn main() -> io::Result<()> {
    let listener = TcpListener::bind("127.0.0.1:0")?;
    println!("listening {}", listener.local_addr()?);
    io::stdout().flush()?;
    let report = ateli_testkit::run_host(&listener)?;
    println!(
        "done frames_sent={} inputs={} displays_restored={}",
        report.frames_sent,
        report.input.len(),
        report.displays_restored
    );
    Ok(())
}
