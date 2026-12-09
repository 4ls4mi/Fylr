//! fylrtm.dll: Fylr's Task Manager engine behind a small C ABI.
//!
//! Data: `fylrtm_query(handle, section, flags, buffer, capacity)` samples one area and writes compact UTF-8 JSON.
//! It returns the byte count, or the negated size needed when `capacity` is too small; the result is then kept and
//! `fylrtm_last(buffer, capacity)` copies it on the same thread without sampling again (so rates stay correct).
//! Actions return 0 changed, 1 the process has exited, 2 denied.
//!
//! Approach after Argus (github.com/Ray-lea/Argus, AGPL-3.0): one SystemProcessInformation snapshot per refresh,
//! limited-information handles cached per process, NT image paths for processes that cannot be opened, and a
//! private Kernel-Network ETW session for per-process traffic. The code here is Fylr's own, not copied from Argus.

mod actions;
mod counters;
mod etw;
mod health;
mod sensors;
mod icons;
mod lists;
mod net;
mod procs;
pub mod service;
mod system;
mod util;

use std::cell::RefCell;
use std::sync::{Arc, Mutex};
use util::Json;

pub const PROCESSES: u32 = 1;
pub const SYSTEM: u32 = 2;
pub const DISKS: u32 = 3;
pub const GPU: u32 = 4;
pub const NETWORK: u32 = 5;
pub const CONNECTIONS: u32 = 6;
pub const SERVICES: u32 = 7;
pub const SESSIONS: u32 = 8;
pub const STARTUP: u32 = 9;
pub const ADAPTERS: u32 = 10;
/// CPU, memory and total network for the tray and taskbar readouts, from samplers of their own.
pub const VITALS: u32 = 11;
/// Disk health (NVMe health log, temperature; ATA SMART needs administrator rights, flag bit 0 asks for it).
pub const DISK_HEALTH: u32 = 12;
/// Thermal zones, NVIDIA GPUs (NVML) and batteries.
pub const SENSORS: u32 = 13;

pub struct Engine {
    processes: Mutex<procs::Processes>,
    system: Mutex<system::System>,
    disks: Mutex<counters::Disks>,
    gpu: Mutex<counters::Gpu>,
    nics: Mutex<net::Nics>,
    meter: Mutex<system::System>,
    meter_nics: Mutex<net::Nics>,
    sensors: Mutex<sensors::Sensors>,
}

impl Engine {
    pub fn new() -> Self {
        Self {
            processes: Mutex::new(procs::Processes::new()),
            system: Mutex::new(system::System::new()),
            disks: Mutex::new(counters::Disks::new()),
            gpu: Mutex::new(counters::Gpu::new()),
            nics: Mutex::new(net::Nics::new()),
            meter: Mutex::new(system::System::new()),
            meter_nics: Mutex::new(net::Nics::new()),
            sensors: Mutex::new(sensors::Sensors::new()),
        }
    }

    /// One area as JSON. flags bit 0: quick process list / include virtual adapters.
    pub fn query(&self, section: u32, flags: u32) -> String {
        let mut json = Json::new();
        json.begin_object();
        match section {
            PROCESSES => {
                if let Ok(mut processes) = self.processes.lock() {
                    processes.sample(&mut json, flags & 1 != 0);
                }
            }
            SYSTEM => {
                if let Ok(mut system) = self.system.lock() {
                    system.sample(&mut json);
                }
            }
            DISKS => {
                if let Ok(mut disks) = self.disks.lock() {
                    disks.sample(&mut json);
                }
            }
            GPU => {
                if let Ok(mut gpu) = self.gpu.lock() {
                    gpu.sample(&mut json);
                }
            }
            ADAPTERS => {
                if let Ok(mut gpu) = self.gpu.lock() {
                    gpu.write_adapters(&mut json);
                }
            }
            NETWORK => {
                if let Ok(mut nics) = self.nics.lock() {
                    nics.sample(&mut json, flags & 1 != 0);
                }
            }
            CONNECTIONS => net::connections(&mut json),
            DISK_HEALTH => health::write_all(&mut json, flags & 1 != 0),
            SENSORS => {
                if let Ok(mut sensors) = self.sensors.lock() {
                    sensors.sample(&mut json);
                }
            }
            VITALS => {
                if let Ok(mut meter) = self.meter.lock() {
                    json.num("cpu", meter.cpu());
                }
                let mut status = windows::Win32::System::SystemInformation::MEMORYSTATUSEX {
                    dwLength: std::mem::size_of::<windows::Win32::System::SystemInformation::MEMORYSTATUSEX>() as u32,
                    ..Default::default()
                };
                if unsafe { windows::Win32::System::SystemInformation::GlobalMemoryStatusEx(&mut status) }.is_ok() {
                    json.num("mem", status.dwMemoryLoad as f64);
                    json.int("mu", (status.ullTotalPhys - status.ullAvailPhys) as i64);
                }
                if let Ok(mut nics) = self.meter_nics.lock() {
                    let mut inner = Json::new();
                    inner.begin_object();
                    nics.sample(&mut inner, false);
                    inner.end_object();
                    let total = |key: &str| -> f64 {
                        inner.out.split(&format!("\"{key}\":")).skip(1).filter_map(|rest| rest.split([',', '}']).next()?.parse::<f64>().ok()).sum()
                    };
                    json.num("down", total("r"));
                    json.num("up", total("s"));
                }
            }
            SERVICES => lists::services(&mut json),
            SESSIONS => lists::sessions(&mut json),
            STARTUP => lists::startup(&mut json),
            _ => {}
        }
        json.end_object();
        json.out
    }
}

impl Default for Engine {
    fn default() -> Self {
        Self::new()
    }
}

thread_local! {
    static LAST: RefCell<Vec<u8>> = const { RefCell::new(Vec::new()) };
}

fn deliver(bytes: &[u8], buffer: *mut u8, capacity: i32) -> i32 {
    let length = bytes.len().min(i32::MAX as usize);
    if buffer.is_null() || capacity < 0 || (capacity as usize) < length {
        return -(length as i32);
    }
    unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), buffer, length) };
    length as i32
}

/// # Safety
/// Returns an engine handle for the other calls; free it with `fylrtm_close`.
#[no_mangle]
pub extern "C" fn fylrtm_open() -> *mut Engine {
    Box::into_raw(Box::new(Engine::new()))
}

/// # Safety
/// `engine` must come from `fylrtm_open` and not be used afterwards.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_close(engine: *mut Engine) {
    if !engine.is_null() {
        drop(Box::from_raw(engine));
    }
}

/// # Safety
/// `engine` from `fylrtm_open`; `buffer` writable for `capacity` bytes (or null to ask for the size).
#[no_mangle]
pub unsafe extern "C" fn fylrtm_query(engine: *const Engine, section: u32, flags: u32, buffer: *mut u8, capacity: i32) -> i32 {
    let Some(engine) = engine.as_ref() else { return 0 };
    let text = engine.query(section, flags).into_bytes();
    let result = deliver(&text, buffer, capacity);
    LAST.with(|last| *last.borrow_mut() = if result < 0 { text } else { Vec::new() });
    result
}

/// # Safety
/// `buffer` writable for `capacity` bytes. Copies the result a previous `fylrtm_query` on this thread could not fit.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_last(buffer: *mut u8, capacity: i32) -> i32 {
    LAST.with(|last| {
        let mut last = last.borrow_mut();
        let result = deliver(&last, buffer, capacity);
        if result >= 0 {
            last.clear();
        }
        result
    })
}

/// Whole-machine CPU percent from a sampler of its own (the tray meter), independent of the Task Manager page.
/// # Safety
/// `engine` from `fylrtm_open`.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_cpu(engine: *const Engine) -> f64 {
    engine.as_ref().and_then(|engine| engine.meter.lock().ok().map(|mut meter| meter.cpu())).unwrap_or(0.0)
}

// ---- Process and window actions ----

#[no_mangle]
pub extern "C" fn fylrtm_end(pid: u32, created: i64) -> i32 {
    actions::end(pid, created)
}

#[no_mangle]
pub extern "C" fn fylrtm_end_tree(pid: u32, created: i64) -> i32 {
    actions::end_tree(pid, created)
}

/// level: 0 low, 1 below normal, 2 normal, 3 above normal, 4 high, 5 realtime.
#[no_mangle]
pub extern "C" fn fylrtm_set_priority(pid: u32, created: i64, level: u32) -> i32 {
    actions::set_priority(pid, created, level)
}

#[no_mangle]
pub extern "C" fn fylrtm_set_efficiency(pid: u32, created: i64, on: i32, change_priority: i32) -> i32 {
    actions::set_efficiency(pid, created, on != 0, change_priority != 0)
}

#[no_mangle]
pub extern "C" fn fylrtm_set_memory_priority(pid: u32, created: i64, priority: u32) -> i32 {
    actions::set_memory_priority(pid, created, priority)
}

#[no_mangle]
pub extern "C" fn fylrtm_suspend(pid: u32, created: i64, suspend: i32) -> i32 {
    actions::suspend(pid, created, suspend != 0)
}

/// # Safety
/// `process` and `system` must be writable.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_get_affinity(pid: u32, process: *mut u64, system: *mut u64) -> i32 {
    if process.is_null() || system.is_null() {
        return 0;
    }
    actions::affinity(pid, &mut *process, &mut *system) as i32
}

#[no_mangle]
pub extern "C" fn fylrtm_set_affinity(pid: u32, created: i64, mask: u64) -> i32 {
    actions::set_affinity(pid, created, mask)
}

/// action: 0 activate, 1 restore, 2 minimize, 3 maximize, 4 close.
#[no_mangle]
pub extern "C" fn fylrtm_window(pid: u32, created: i64, window: isize, action: u32) -> i32 {
    actions::window(pid, created, window, action)
}

#[no_mangle]
pub extern "C" fn fylrtm_window_at_cursor() -> u32 {
    actions::window_at_cursor()
}

/// # Safety
/// `path` must be a NUL-terminated UTF-16 string.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_dump(pid: u32, path: *const u16) -> i32 {
    if path.is_null() {
        return 0;
    }
    actions::dump(pid, &util::from_pwstr(path)) as i32
}

/// Starts (`start` 1) or stops a service: 0, or the Windows error code (5 means it needs elevation).
/// # Safety
/// `name` must be a NUL-terminated UTF-16 string.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_service(name: *const u16, start: i32) -> i32 {
    if name.is_null() {
        return 87;
    }
    lists::control_service(&util::from_pwstr(name), start != 0)
}

/// level: 0 very low, 1 low, 2 normal.
#[no_mangle]
pub extern "C" fn fylrtm_set_io_priority(pid: u32, created: i64, level: u32) -> i32 {
    actions::set_io_priority(pid, created, level)
}

/// The process id of the desktop shell (the Explorer that owns the desktop and taskbar), or 0.
#[no_mangle]
pub extern "C" fn fylrtm_shell_pid() -> u32 {
    actions::shell_pid()
}

#[no_mangle]
pub extern "C" fn fylrtm_restart_explorer() -> i32 {
    actions::restart_explorer()
}

/// Command line and architecture of one process, as JSON ({"cmd":…,"arch":…}); same size protocol as fylrtm_query.
/// # Safety
/// `buffer` writable for `capacity` bytes.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_details(pid: u32, buffer: *mut u8, capacity: i32) -> i32 {
    let mut json = Json::new();
    actions::details(pid, &mut json);
    let text = json.out.into_bytes();
    let result = deliver(&text, buffer, capacity);
    LAST.with(|last| *last.borrow_mut() = if result < 0 { text } else { Vec::new() });
    result
}

/// Closes an IPv4 TCP connection (needs elevation): 0, or the Windows error.
#[no_mangle]
pub extern "C" fn fylrtm_close_tcp(local_address: u32, local_port: u16, remote_address: u32, remote_port: u16) -> i32 {
    net::close_tcp(local_address, local_port, remote_address, remote_port)
}

/// Signs a session off (`action` 0) or disconnects it (1). Returns 1 on success.
#[no_mangle]
pub extern "C" fn fylrtm_session(id: u32, action: u32) -> i32 {
    lists::session_action(id, action) as i32
}

/// Attaches the registered just-in-time debugger: 0 started, 2 none registered, else the Windows error.
#[no_mangle]
pub extern "C" fn fylrtm_debug(pid: u32) -> i32 {
    lists::debug(pid)
}

/// The registered debugger command (AeDebug), or 0 bytes when none; same size protocol as fylrtm_query.
/// # Safety
/// `buffer` writable for `capacity` bytes.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_debugger(buffer: *mut u8, capacity: i32) -> i32 {
    deliver(lists::debugger().unwrap_or_default().as_bytes(), buffer, capacity)
}

/// Runs a command line without administrator rights (as the desktop shell's user): 0, or the Windows error.
/// # Safety
/// `command` must be a NUL-terminated UTF-16 string.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_run_unelevated(command: *const u16) -> i32 {
    if command.is_null() {
        return 87;
    }
    actions::run_unelevated(&util::from_pwstr(command))
}

#[no_mangle]
pub extern "C" fn fylrtm_is_elevated() -> i32 {
    actions::elevated() as i32
}

/// Turns a Store app's startup task on or off; `task` is "Family\\TaskId". 0, or the Windows error.
/// # Safety
/// `task` must be a NUL-terminated UTF-16 string.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_store_startup(task: *const u16, enabled: i32) -> i32 {
    if task.is_null() {
        return 87;
    }
    lists::set_store_startup(&util::from_pwstr(task), enabled != 0)
}

// ---- Per-process network rates (ETW) ----

pub struct Network(Arc<etw::Tracker>, Mutex<util::Aligned>);

#[no_mangle]
pub extern "C" fn fylrtm_net_start() -> *mut Network {
    Box::into_raw(Box::new(Network(etw::Tracker::start(), Mutex::new(util::Aligned::new(1024 * 1024)))))
}

/// # Safety
/// `network` from `fylrtm_net_start`, not used afterwards.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_net_stop(network: *mut Network) {
    if !network.is_null() {
        let network = Box::from_raw(network);
        network.0.stop();
    }
}

/// Rates for the given processes. `down`/`up` receive bytes per second, or NaN where there is no rate yet.
/// Returns the status: 0 waiting, 1 ready, 2 denied, 3 unavailable, 4 lost samples.
/// # Safety
/// All arrays must hold `count` elements.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_net_sample(
    network: *const Network,
    pids: *const u32,
    created: *const i64,
    count: i32,
    down: *mut f64,
    up: *mut f64,
) -> i32 {
    let Some(network) = network.as_ref() else { return etw::UNAVAILABLE };
    if count < 0 || (count > 0 && (pids.is_null() || created.is_null() || down.is_null() || up.is_null())) {
        return etw::UNAVAILABLE;
    }
    let count = count as usize;
    let processes: Vec<(u32, i64)> =
        (0..count).map(|index| (*pids.add(index), *created.add(index))).collect();
    network.0.sample(&processes, |status, intervals| {
        for (index, &(pid, born)) in processes.iter().enumerate() {
            let rate = if status == etw::READY { intervals.rate(pid, born) } else { None };
            *down.add(index) = rate.map_or(f64::NAN, |rate| rate.0);
            *up.add(index) = rate.map_or(f64::NAN, |rate| rate.1);
        }
        status
    })
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct NetRate {
    pub pid: i32,
    pub created: i64,
    pub down: f64,
    pub up: f64,
}

/// Rates for every running process (the elevated helper's view). Writes up to `capacity` rows and their count.
/// # Safety
/// `rows` writable for `capacity` rows, `written` writable.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_net_capture(network: *const Network, rows: *mut NetRate, capacity: i32, written: *mut i32) -> i32 {
    let Some(network) = network.as_ref() else { return etw::UNAVAILABLE };
    if !written.is_null() {
        *written = 0;
    }
    let processes: Vec<(u32, i64)> = match network.1.lock() {
        Ok(mut buffer) => procs::identities(&mut buffer).into_iter().filter(|row| row.pid > 0).map(|row| (row.pid, row.created)).collect(),
        Err(_) => return etw::UNAVAILABLE,
    };
    network.0.sample(&processes, |status, intervals| {
        if status == etw::READY && !rows.is_null() && capacity > 0 {
            let mut count = 0usize;
            for &(pid, born) in &processes {
                if count >= capacity as usize {
                    break;
                }
                if let Some((down, up)) = intervals.rate(pid, born) {
                    *rows.add(count) = NetRate { pid: pid as i32, created: born, down, up };
                    count += 1;
                }
            }
            if !written.is_null() {
                *written = count as i32;
            }
        }
        status
    })
}

/// 1 when (provider, event id, version) is a Kernel-Network send (`*download` 0) or receive (1) event.
/// # Safety
/// `provider` points at a GUID, `download` is writable.
#[no_mangle]
pub unsafe extern "C" fn fylrtm_net_classify(provider: *const windows_core::GUID, id: u16, version: u8, download: *mut i32) -> i32 {
    let Some(provider) = provider.as_ref() else { return 0 };
    match etw::direction(provider, id, version) {
        Some(value) => {
            if !download.is_null() {
                *download = value as i32;
            }
            1
        }
        None => 0,
    }
}
