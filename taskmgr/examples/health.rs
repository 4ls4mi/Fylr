//! Prints disk health, sensors and Store startup tasks: `cargo run --release --example health`.
fn main() {
    let engine = fylrtm::Engine::new();
    let start = std::time::Instant::now();
    println!("{}", engine.query(fylrtm::DISK_HEALTH, 0));
    println!("disk health {:.1} ms", start.elapsed().as_secs_f64() * 1000.0);
    let _ = engine.query(fylrtm::SENSORS, 0);
    std::thread::sleep(std::time::Duration::from_millis(500));
    println!("{}", engine.query(fylrtm::SENSORS, 0));
    let startup = engine.query(fylrtm::STARTUP, 0);
    for item in startup.split("{\"n\"").filter(|item| item.contains("Store app")) { println!("store: {{\"n\"{}", &item[..item.len().min(200)]); }
}
