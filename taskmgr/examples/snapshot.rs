//! Prints a snapshot from the engine and times each area: `cargo run --release --example snapshot`.
use std::time::Instant;
fn main() {
    let engine = fylrtm::Engine::new();
    let _ = engine.query(fylrtm::PROCESSES, 0);
    let _ = engine.query(fylrtm::GPU, 0);
    let _ = engine.query(fylrtm::DISKS, 0);
    let _ = engine.query(fylrtm::SYSTEM, 0);
    let _ = engine.query(fylrtm::NETWORK, 0);
    std::thread::sleep(std::time::Duration::from_millis(1000));
    for (name, section) in [("processes", fylrtm::PROCESSES), ("system", fylrtm::SYSTEM), ("disks", fylrtm::DISKS), ("gpu", fylrtm::GPU),
        ("network", fylrtm::NETWORK), ("connections", fylrtm::CONNECTIONS), ("services", fylrtm::SERVICES), ("sessions", fylrtm::SESSIONS), ("startup", fylrtm::STARTUP)] {
        let mut times = Vec::new();
        let mut text = String::new();
        for _ in 0..5 {
            let start = Instant::now();
            text = engine.query(section, 0);
            times.push(start.elapsed().as_secs_f64() * 1000.0);
            std::thread::sleep(std::time::Duration::from_millis(200));
        }
        times.sort_by(f64::total_cmp);
        println!("{name}: median {:.2} ms, {} bytes", times[2], text.len());
        if section != fylrtm::PROCESSES { println!("  {}", &text[..text.len().min(300)]); }
        else {
            let count = text.matches("\"pid\":").count();
            let with_path = text.matches("\"path\":").count();
            println!("  processes {count}, with path {with_path}, with user {}, system icons {}, logos {}", text.matches("\"user\":").count(), text.matches("::system").count(), text.matches(".png\"").count());
            for chunk in text.split("{\"pid\"").filter(|c| c.contains(".png\"") || c.contains("NT AUTHORITY")).take(3) { println!("  {{\"pid\"{}", &chunk[..chunk.len().min(330)]); }
            for chunk in text.split("{\"pid\"").skip(1).take(6) { println!("  {{\"pid\"{}", &chunk[..chunk.len().min(260)]); }
        }
    }
    let network = fylrtm::fylrtm_net_start();
    std::thread::sleep(std::time::Duration::from_millis(1500));
    let mut rows = vec![fylrtm::NetRate { pid: 0, created: 0, down: 0.0, up: 0.0 }; 4096];
    let mut written = 0;
    for _ in 0..3 {
        let status = unsafe { fylrtm::fylrtm_net_capture(network, rows.as_mut_ptr(), 4096, &mut written) };
        println!("net status {status}, rates {written}");
        std::thread::sleep(std::time::Duration::from_millis(1100));
    }
    for row in rows.iter().take(written as usize).filter(|r| r.down + r.up > 0.0).take(5) { println!("  pid {} down {:.0} up {:.0}", row.pid, row.down, row.up); }
    unsafe { fylrtm::fylrtm_net_stop(network) };
}
