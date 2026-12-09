//! Fylr's optional background service (see src/service.rs): privileged Task Manager work without UAC prompts.
fn main() {
    std::process::exit(fylrtm::service::main());
}
