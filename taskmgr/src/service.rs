//! fylrtm-svc: Fylr's optional background service, so the Task Manager needs no UAC prompts.
//!
//! It runs as LocalSystem and does only privileged Task Manager work, through a fixed, validated command set:
//! per-process network rates (Kernel-Network ETW), ending / changing elevated processes, service start, stop,
//! delete and startup type, closing TCP connections and restarting Explorer. It never runs a command line, path or
//! library it is sent.
//!
//! Safety rules:
//! - The pipe's DACL allows only SYSTEM, Administrators and the user who installed the service (no Everyone, no
//!   network logons), and remote clients are rejected (PIPE_REJECT_REMOTE_CLIENTS).
//! - A client must be Fylr's own executable in the folder recorded at install time (Fylr.exe or Fylr.Desktop.exe).
//! - The service binary is copied to Program Files (writable only by administrators) before it is registered.
//! - Critical Windows processes (System, csrss, lsass, wininit, smss, services and anything Windows marks
//!   critical) are never ended, suspended or reprioritised; Windows' own services (image under %SystemRoot%) are
//!   never deleted.
//!
//! `--console` runs the same pipe server in the foreground under the current account (for development); `--install
//! <user SID> <Fylr folder>` and `--uninstall` must run elevated.

use crate::util::{expand_environment, from_pwstr, wide, Aligned, Owned};
use crate::{actions, etw, lists, net, procs};
use std::io::{Read, Write};
use std::os::windows::io::FromRawHandle;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use windows::Win32::Foundation::{HANDLE, HLOCAL, LocalFree};
use windows::Win32::Security::Authorization::{ConvertSidToStringSidW, ConvertStringSecurityDescriptorToSecurityDescriptorW};
use windows::Win32::Security::{PSECURITY_DESCRIPTOR, SECURITY_ATTRIBUTES};
use windows::Win32::Storage::FileSystem::{FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_ACCESS_DUPLEX};
use windows::Win32::System::Pipes::{
    ConnectNamedPipe, CreateNamedPipeW, GetNamedPipeClientProcessId, PIPE_READMODE_BYTE, PIPE_REJECT_REMOTE_CLIENTS, PIPE_TYPE_BYTE, PIPE_WAIT,
};
use windows_core::PCWSTR;

pub const PIPE: &str = r"\\.\pipe\Fylr.TaskManager.Service";
pub const SERVICE_NAME: &str = "FylrTaskManager";
const PARAMETERS: &str = r"SYSTEM\CurrentControlSet\Services\FylrTaskManager\Parameters";
const MAX_REQUEST: usize = 4096;
const VERSION: &str = "1";

/// One request: a fixed verb and validated arguments.
#[derive(Debug, PartialEq, Eq)]
pub enum Command {
    Ping,
    End { pid: u32, created: i64 },
    EndTree { pid: u32, created: i64 },
    Priority { pid: u32, created: i64, level: u32 },
    Affinity { pid: u32, created: i64, mask: u64 },
    Suspend { pid: u32, created: i64, on: bool },
    Efficiency { pid: u32, created: i64, on: bool },
    IoPriority { pid: u32, created: i64, level: u32 },
    MemoryPriority { pid: u32, created: i64, level: u32 },
    ServiceStart(String),
    ServiceStop(String),
    ServiceDelete(String),
    ServiceStartup { name: String, mode: &'static str },
    CloseTcp { local: u32, local_port: u16, remote: u32, remote_port: u16 },
    RestartExplorer,
    NetRates,
    DiskHealth,
}

fn number<T: std::str::FromStr>(text: Option<&str>) -> Result<T, &'static str> {
    text.ok_or("missing argument")?.parse().map_err(|_| "bad number")
}

fn process(parts: &mut std::str::Split<'_, char>) -> Result<(u32, i64), &'static str> {
    let pid: u32 = number(parts.next())?;
    let created: i64 = number(parts.next())?;
    if pid <= 4 || created <= 0 {
        return Err("not a changeable process");
    }
    Ok((pid, created))
}

/// A Windows service name: letters, digits and a few separators only, as the Service Control Manager allows.
fn service_name(text: Option<&str>) -> Result<String, &'static str> {
    let name = text.ok_or("missing service")?;
    let valid = !name.is_empty() && name.len() <= 256 && name.chars().all(|c| c.is_ascii_alphanumeric() || "_-.$ ".contains(c));
    valid.then(|| name.to_owned()).ok_or("bad service name")
}

/// Parses one tab-separated request line; anything unknown or malformed is refused.
pub fn parse(line: &str) -> Result<Command, &'static str> {
    if line.len() > MAX_REQUEST || line.contains(['\0', '\r', '\n']) {
        return Err("bad request");
    }
    let mut parts = line.split('\t');
    let verb = parts.next().unwrap_or_default();
    let command = match verb {
        "ping" => Command::Ping,
        "end" => process(&mut parts).map(|(pid, created)| Command::End { pid, created })?,
        "end-tree" => process(&mut parts).map(|(pid, created)| Command::EndTree { pid, created })?,
        "priority" => {
            let (pid, created) = process(&mut parts)?;
            let level: u32 = number(parts.next())?;
            if level > 5 {
                return Err("bad level");
            }
            Command::Priority { pid, created, level }
        }
        "affinity" => {
            let (pid, created) = process(&mut parts)?;
            let mask: u64 = number(parts.next())?;
            if mask == 0 {
                return Err("bad mask");
            }
            Command::Affinity { pid, created, mask }
        }
        "suspend" | "efficiency" => {
            let (pid, created) = process(&mut parts)?;
            let on = match parts.next() {
                Some("1") => true,
                Some("0") => false,
                _ => return Err("bad switch"),
            };
            if verb == "suspend" { Command::Suspend { pid, created, on } } else { Command::Efficiency { pid, created, on } }
        }
        "io-priority" | "memory-priority" => {
            let (pid, created) = process(&mut parts)?;
            let level: u32 = number(parts.next())?;
            if verb == "io-priority" {
                if level > 2 {
                    return Err("bad level");
                }
                Command::IoPriority { pid, created, level }
            } else {
                if !(1..=5).contains(&level) {
                    return Err("bad level");
                }
                Command::MemoryPriority { pid, created, level }
            }
        }
        "service-start" => Command::ServiceStart(service_name(parts.next())?),
        "service-stop" => Command::ServiceStop(service_name(parts.next())?),
        "service-delete" => Command::ServiceDelete(service_name(parts.next())?),
        "service-startup" => {
            let name = service_name(parts.next())?;
            let mode = match parts.next() {
                Some("auto") => "auto",
                Some("delayed-auto") => "delayed-auto",
                Some("demand") => "demand",
                Some("disabled") => "disabled",
                _ => return Err("bad startup type"),
            };
            Command::ServiceStartup { name, mode }
        }
        "close-tcp" => Command::CloseTcp {
            local: number(parts.next())?,
            local_port: number(parts.next())?,
            remote: number(parts.next())?,
            remote_port: number(parts.next())?,
        },
        "restart-explorer" => Command::RestartExplorer,
        "net-rates" => Command::NetRates,
        "disk-health" => Command::DiskHealth,
        _ => return Err("unknown command"),
    };
    if parts.next().is_some() {
        return Err("too many arguments");
    }
    Ok(command)
}

/// The pipe's security: SYSTEM and Administrators full access, the installing user read/write, nobody else; a
/// protected DACL so nothing is inherited. `user` must be a SID string ("S-1-5-21-…").
pub fn pipe_sddl(user: &str) -> Option<String> {
    let valid = user.starts_with("S-1-") && user.len() <= 184 && user[4..].chars().all(|c| c.is_ascii_digit() || c == '-');
    valid.then(|| format!("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;{user})"))
}

/// Processes the service never touches: Windows' core processes and anything Windows flags as critical.
fn critical(pid: u32) -> bool {
    use windows::Win32::System::Threading::{OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION};
    windows_link::link!("ntdll.dll" "system" fn NtQueryInformationProcess(process: HANDLE, class: u32, information: *mut core::ffi::c_void, length: u32, returned: *mut u32) -> i32);
    if pid <= 4 {
        return true;
    }
    let Ok(handle) = (unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }) else { return false };
    let Some(handle) = Owned::new(handle) else { return false };
    let mut text = vec![0u16; 1024];
    let mut size = text.len() as u32;
    if unsafe { windows::Win32::System::Threading::QueryFullProcessImageNameW(handle.0, Default::default(), windows_core::PWSTR(text.as_mut_ptr()), &mut size) }.is_ok() {
        let path = String::from_utf16_lossy(&text[..size as usize]).to_lowercase();
        let system32 = format!("{}\\system32\\", expand_environment("%SystemRoot%").to_lowercase());
        if ["csrss.exe", "lsass.exe", "wininit.exe", "smss.exe", "services.exe", "winlogon.exe", "lsaiso.exe"]
            .iter()
            .any(|name| path == format!("{system32}{name}"))
        {
            return true;
        }
    }
    // ProcessBreakOnTermination (29): ending such a process stops Windows.
    let mut flag = 0u32;
    let status = unsafe { NtQueryInformationProcess(handle.0, 29, (&mut flag as *mut u32).cast(), 4, std::ptr::null_mut()) };
    status >= 0 && flag != 0
}

/// Windows' own services (their program lies under %SystemRoot%) can be stopped but not deleted.
fn windows_service(name: &str) -> bool {
    let image = lists::service_image(name).unwrap_or_default().to_lowercase();
    let root = expand_environment("%SystemRoot%").to_lowercase();
    image.is_empty() || image.contains(&root) || image.contains("%systemroot%") || image.starts_with("system32\\") || image.contains("\\systemroot\\")
}

struct State {
    network: Arc<etw::Tracker>,
    buffer: std::sync::Mutex<Aligned>,
}

fn execute(command: Command, state: &State) -> (i32, String) {
    let process_change = |pid: u32, change: &dyn Fn() -> i32| -> (i32, String) {
        if critical(pid) { (actions::DENIED, "critical process".into()) } else { (change(), String::new()) }
    };
    match command {
        Command::Ping => (0, VERSION.into()),
        Command::End { pid, created } => process_change(pid, &|| actions::end(pid, created)),
        Command::EndTree { pid, created } => process_change(pid, &|| actions::end_tree(pid, created)),
        Command::Priority { pid, created, level } => process_change(pid, &|| actions::set_priority(pid, created, level)),
        Command::Affinity { pid, created, mask } => process_change(pid, &|| actions::set_affinity(pid, created, mask)),
        Command::Suspend { pid, created, on } => process_change(pid, &|| actions::suspend(pid, created, on)),
        Command::Efficiency { pid, created, on } => process_change(pid, &|| actions::set_efficiency(pid, created, on, true)),
        Command::IoPriority { pid, created, level } => process_change(pid, &|| actions::set_io_priority(pid, created, level)),
        Command::MemoryPriority { pid, created, level } => process_change(pid, &|| actions::set_memory_priority(pid, created, level)),
        Command::ServiceStart(name) => (lists::control_service(&name, true), String::new()),
        Command::ServiceStop(name) => (lists::control_service(&name, false), String::new()),
        Command::ServiceDelete(name) => {
            if windows_service(&name) { (5, "Windows services cannot be deleted".into()) } else { (lists::delete_service(&name), String::new()) }
        }
        Command::ServiceStartup { name, mode } => (lists::set_service_startup(&name, mode), String::new()),
        Command::CloseTcp { local, local_port, remote, remote_port } => (net::close_tcp(local, local_port, remote, remote_port), String::new()),
        Command::RestartExplorer => (actions::restart_explorer_for_user(), String::new()),
        Command::DiskHealth => {
            let mut json = crate::util::Json::new();
            json.begin_object();
            crate::health::write_all(&mut json, true);
            json.end_object();
            (0, json.out)
        }
        Command::NetRates => {
            let processes: Vec<(u32, i64)> = match state.buffer.lock() {
                Ok(mut buffer) => procs::identities(&mut buffer).into_iter().filter(|row| row.pid > 0).map(|row| (row.pid, row.created)).collect(),
                Err(_) => return (etw::UNAVAILABLE, String::new()),
            };
            state.network.sample(&processes, |status, intervals| {
                let mut text = String::new();
                if status == etw::READY {
                    for &(pid, created) in &processes {
                        if let Some((down, up)) = intervals.rate(pid, created) {
                            text.push_str(&format!("{pid},{created},{down:.0},{up:.0};"));
                        }
                    }
                }
                (status, text)
            })
        }
    }
}

/// The folder whose Fylr executables may connect (recorded at install; in console mode, this program's own folder).
fn allowed_folder(console: bool) -> Option<String> {
    if console {
        return std::env::current_exe().ok()?.parent().map(|folder| folder.to_string_lossy().to_lowercase());
    }
    lists::registry_text(PARAMETERS, "ClientFolder").map(|folder| folder.trim_end_matches('\\').to_lowercase())
}

fn client_allowed(pipe: HANDLE, folder: &str) -> bool {
    use windows::Win32::System::Threading::{OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION};
    let mut pid = 0u32;
    if unsafe { GetNamedPipeClientProcessId(pipe, &mut pid) }.is_err() || pid == 0 {
        return false;
    }
    let Ok(handle) = (unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }) else { return false };
    let Some(handle) = Owned::new(handle) else { return false };
    let mut text = vec![0u16; 1024];
    let mut size = text.len() as u32;
    if unsafe { QueryFullProcessImageNameW(handle.0, Default::default(), windows_core::PWSTR(text.as_mut_ptr()), &mut size) }.is_err() {
        return false;
    }
    client_path_allowed(&String::from_utf16_lossy(&text[..size as usize]), folder)
}

/// True when `image` is Fylr.exe or Fylr.Desktop.exe directly inside `folder` (compared case-insensitively).
pub fn client_path_allowed(image: &str, folder: &str) -> bool {
    let image = image.to_lowercase();
    let folder = folder.trim_end_matches('\\').to_lowercase();
    ["fylr.exe", "fylr.desktop.exe"].iter().any(|name| image == format!("{folder}\\{name}"))
}

/// Serves requests until `stop` is set. One connection at a time; each carries one request line.
pub fn serve(console: bool, stop: Arc<AtomicBool>) -> Result<(), String> {
    let user = if console { current_user_sid().ok_or("cannot read the current user")? } else {
        lists::registry_text(PARAMETERS, "AllowedUser").ok_or("the service has no allowed user")?
    };
    let sddl = pipe_sddl(&user).ok_or("bad allowed user")?;
    let folder = allowed_folder(console).ok_or("the service has no Fylr folder")?;
    let text = wide(&sddl);
    let mut descriptor = PSECURITY_DESCRIPTOR::default();
    unsafe { ConvertStringSecurityDescriptorToSecurityDescriptorW(PCWSTR(text.as_ptr()), 1, &mut descriptor, None) }.map_err(|e| e.to_string())?;
    let attributes = SECURITY_ATTRIBUTES { nLength: std::mem::size_of::<SECURITY_ATTRIBUTES>() as u32, lpSecurityDescriptor: descriptor.0, bInheritHandle: false.into() };
    let state = State { network: etw::Tracker::start(), buffer: std::sync::Mutex::new(Aligned::new(1024 * 1024)) };
    let name = wide(PIPE);
    let mut first = true;
    while !stop.load(Ordering::SeqCst) {
        let mode = if first { PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE } else { PIPE_ACCESS_DUPLEX };
        let pipe = unsafe {
            CreateNamedPipeW(PCWSTR(name.as_ptr()), mode, PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS, 4, 64 * 1024, 8 * 1024, 2000, Some(&attributes))
        };
        if pipe.is_invalid() {
            // Another server already owns the name (a second copy, or a squatter): refuse to run.
            unsafe { let _ = LocalFree(Some(HLOCAL(descriptor.0))); }
            state.network.stop();
            return Err("the pipe name is already in use".into());
        }
        first = false;
        let connected = unsafe { ConnectNamedPipe(pipe, None) }.is_ok() || unsafe { windows::Win32::Foundation::GetLastError() }.0 == 535;
        let mut file = unsafe { std::fs::File::from_raw_handle(pipe.0 as _) };
        if !connected || stop.load(Ordering::SeqCst) {
            continue;
        }
        if !client_allowed(pipe, &folder) {
            let _ = file.write_all(b"5\tnot a Fylr client\n");
            continue;
        }
        let mut request = Vec::with_capacity(256);
        let mut chunk = [0u8; 512];
        while request.len() <= MAX_REQUEST && !request.contains(&b'\n') {
            match file.read(&mut chunk) {
                Ok(0) | Err(_) => break,
                Ok(count) => request.extend_from_slice(&chunk[..count]),
            }
        }
        let line = String::from_utf8_lossy(&request);
        let line = line.split('\n').next().unwrap_or_default();
        let (code, payload) = match parse(line) {
            Ok(command) => execute(command, &state),
            Err(reason) => (87, reason.to_owned()),
        };
        let _ = file.write_all(format!("{code}\t{payload}\n").as_bytes());
        let _ = file.flush();
    }
    state.network.stop();
    unsafe { let _ = LocalFree(Some(HLOCAL(descriptor.0))); }
    Ok(())
}

fn current_user_sid() -> Option<String> {
    use windows::Win32::Security::{GetTokenInformation, TokenUser, TOKEN_QUERY, PSID};
    use windows::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};
    let mut token = HANDLE::default();
    unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) }.ok()?;
    let token = Owned::new(token)?;
    let mut buffer = Aligned::new(256);
    let mut needed = 0u32;
    unsafe { GetTokenInformation(token.0, TokenUser, Some(buffer.ptr().cast()), buffer.len() as u32, &mut needed) }.ok()?;
    let sid = crate::util::read::<usize>(buffer.bytes(), 0) as *mut core::ffi::c_void;
    let mut text = windows_core::PWSTR::null();
    unsafe { ConvertSidToStringSidW(PSID(sid), &mut text) }.ok()?;
    let result = unsafe { from_pwstr(text.0) };
    unsafe { let _ = LocalFree(Some(HLOCAL(text.0.cast()))); }
    Some(result)
}

// ---- Windows service plumbing ----

static STOP: std::sync::OnceLock<Arc<AtomicBool>> = std::sync::OnceLock::new();
static STATUS: std::sync::atomic::AtomicIsize = std::sync::atomic::AtomicIsize::new(0);

fn report(state: u32) {
    use windows::Win32::System::Services::{SetServiceStatus, SERVICE_ACCEPT_STOP, SERVICE_ACCEPT_SHUTDOWN, SERVICE_STATUS, SERVICE_STATUS_CURRENT_STATE, SERVICE_STATUS_HANDLE, SERVICE_WIN32_OWN_PROCESS};
    let handle = SERVICE_STATUS_HANDLE(STATUS.load(Ordering::SeqCst) as *mut core::ffi::c_void);
    let status = SERVICE_STATUS {
        dwServiceType: SERVICE_WIN32_OWN_PROCESS,
        dwCurrentState: SERVICE_STATUS_CURRENT_STATE(state),
        dwControlsAccepted: if state == 4 { SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN } else { 0 },
        dwWaitHint: 3000,
        ..Default::default()
    };
    unsafe { let _ = SetServiceStatus(handle, &status); }
}

unsafe extern "system" fn control(code: u32, _: u32, _: *mut core::ffi::c_void, _: *mut core::ffi::c_void) -> u32 {
    // SERVICE_CONTROL_STOP 1, SHUTDOWN 5
    if code == 1 || code == 5 {
        report(3);
        if let Some(stop) = STOP.get() {
            stop.store(true, Ordering::SeqCst);
        }
        // Wake the blocking ConnectNamedPipe with a throwaway connection.
        let name = wide(PIPE);
        let _ = windows::Win32::Storage::FileSystem::CreateFileW(
            PCWSTR(name.as_ptr()), 0, Default::default(), None, windows::Win32::Storage::FileSystem::OPEN_EXISTING, Default::default(), None,
        ).map(|handle| windows::Win32::Foundation::CloseHandle(handle));
    }
    0
}

unsafe extern "system" fn service_main(_: u32, _: *mut windows_core::PWSTR) {
    use windows::Win32::System::Services::RegisterServiceCtrlHandlerExW;
    let name = wide(SERVICE_NAME);
    let Ok(handle) = RegisterServiceCtrlHandlerExW(PCWSTR(name.as_ptr()), Some(control), None) else { return };
    STATUS.store(handle.0 as isize, Ordering::SeqCst);
    report(2);
    let stop = STOP.get_or_init(|| Arc::new(AtomicBool::new(false))).clone();
    report(4);
    let _ = serve(false, stop);
    report(1);
}

/// The executable's entry point. Returns the process exit code.
pub fn main() -> i32 {
    use windows::Win32::System::Services::{StartServiceCtrlDispatcherW, SERVICE_TABLE_ENTRYW};
    let args: Vec<String> = std::env::args().collect();
    match args.get(1).map(String::as_str) {
        Some("--console") => {
            let stop = Arc::new(AtomicBool::new(false));
            println!("Fylr Task Manager service (console) on {PIPE}");
            match serve(true, stop) {
                Ok(()) => 0,
                Err(error) => { eprintln!("{error}"); 1 }
            }
        }
        Some("--install") => match (args.get(2), args.get(3)) {
            (Some(user), Some(folder)) => install(user, folder),
            _ => 87,
        },
        Some("--uninstall") => uninstall(),
        _ => {
            let mut name = wide(SERVICE_NAME);
            let table = [
                SERVICE_TABLE_ENTRYW { lpServiceName: windows_core::PWSTR(name.as_mut_ptr()), lpServiceProc: Some(service_main) },
                SERVICE_TABLE_ENTRYW::default(),
            ];
            match unsafe { StartServiceCtrlDispatcherW(table.as_ptr()) } { Ok(()) => 0, Err(_) => 1063 }
        }
    }
}

/// Copies this program to Program Files\Fylr (administrators only), registers it as an automatic LocalSystem
/// service limited to `user` and Fylr in `folder`, and starts it. Needs elevation.
fn install(user: &str, folder: &str) -> i32 {
    if pipe_sddl(user).is_none() || !std::path::Path::new(folder).join("Fylr.exe").is_file() && !std::path::Path::new(folder).join("Fylr.Desktop.exe").is_file() {
        return 87;
    }
    let Ok(source) = std::env::current_exe() else { return 2 };
    let target_folder = std::path::PathBuf::from(expand_environment("%ProgramFiles%")).join("Fylr");
    let target = target_folder.join("fylrtm-svc.exe");
    let _ = uninstall();
    if std::fs::create_dir_all(&target_folder).is_err() || (source != target && std::fs::copy(&source, &target).is_err()) {
        return 5;
    }
    lists::install_service(SERVICE_NAME, "Fylr Task Manager service", &format!("\"{}\"", target.display()), PARAMETERS, user, folder)
}

fn uninstall() -> i32 {
    let result = lists::remove_service(SERVICE_NAME);
    let target = std::path::PathBuf::from(expand_environment("%ProgramFiles%")).join("Fylr").join("fylrtm-svc.exe");
    let _ = std::fs::remove_file(&target);
    result
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_only_the_fixed_command_set() {
        assert_eq!(parse("ping"), Ok(Command::Ping));
        assert_eq!(parse("end\t1234\t5678"), Ok(Command::End { pid: 1234, created: 5678 }));
        assert_eq!(parse("priority\t1234\t5678\t4"), Ok(Command::Priority { pid: 1234, created: 5678, level: 4 }));
        assert_eq!(parse("service-startup\tSpooler\tdemand"), Ok(Command::ServiceStartup { name: "Spooler".into(), mode: "demand" }));
        assert!(parse("end\t4\t5678").is_err(), "System is never a target");
        assert!(parse("end\t1234\t0").is_err(), "an identity is required");
        assert!(parse("priority\t1234\t5678\t9").is_err());
        assert!(parse("service-stop\tbad\\name").is_err());
        assert!(parse("service-stop\tcmd.exe /c calc").is_err());
        assert!(parse("service-startup\tSpooler\tboot").is_err());
        assert!(parse("run\tC:\\evil.exe").is_err());
        assert!(parse("end\t1234\t5678\textra").is_err());
        assert!(parse("ping\nend\t1\t2").is_err());
        assert!(parse(&"a".repeat(5000)).is_err());
    }

    #[test]
    fn pipe_dacl_allows_only_system_admins_and_the_user() {
        let sddl = pipe_sddl("S-1-5-21-1-2-3-1001").unwrap();
        assert_eq!(sddl, "D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;S-1-5-21-1-2-3-1001)");
        assert!(!sddl.contains(";WD)") && !sddl.contains(";NU)") && !sddl.contains(";AU)"));
        assert!(pipe_sddl("WD").is_none());
        assert!(pipe_sddl("S-1-1-0)(A;;GA;;;WD").is_none());
        assert!(pipe_sddl("").is_none());
    }

    #[test]
    fn only_fylr_in_its_folder_is_a_client() {
        let folder = r"C:\Users\me\AppData\Local\Programs\Fylr";
        assert!(client_path_allowed(r"C:\Users\me\AppData\Local\Programs\Fylr\Fylr.exe", folder));
        assert!(client_path_allowed(r"c:\users\me\appdata\local\programs\fylr\FYLR.DESKTOP.EXE", folder));
        assert!(!client_path_allowed(r"C:\Users\me\AppData\Local\Programs\Fylr\sub\Fylr.exe", folder));
        assert!(!client_path_allowed(r"C:\Temp\Fylr.exe", folder));
        assert!(!client_path_allowed(r"C:\Users\me\AppData\Local\Programs\Fylr\powershell.exe", folder));
    }
}
