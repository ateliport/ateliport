//! `fake-laptop 127.0.0.1:포트`

use std::io;

use ateli_testkit::{LaptopConfig, run_laptop};

fn main() -> io::Result<()> {
    let address = std::env::args()
        .nth(1)
        .and_then(|a| a.parse().ok())
        .ok_or_else(|| io::Error::other("usage: fake-laptop 127.0.0.1:PORT"))?;
    let report = run_laptop(&LaptopConfig::new(address))?;
    println!("done frames={:?}", report.frames);
    Ok(())
}
