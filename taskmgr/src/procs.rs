//! Every process in one NtQuerySystemInformation(SystemProcessInformation) call: ids, parents, threads, handles,
//! CPU times, memory, I/O and base priority come from that one buffer, so no process has to be opened for them.
//! Only what the buffer lacks (image path, efficiency mode, memory priority, account) uses a cached
//! PROCESS_QUERY_LIMITED_INFORMATION handle, which Windows grants for protected processes too; a process that
//! refuses even that still gets its path from SystemProcessIdInformation.

use crate::util::{self, from_wide, read, Aligned, Json, Owned};
use std::collections::{HashMap, HashSet};
use std::time::Instant;
use windows::Wdk::System::SystemInformation::{NtQuerySystemInformation, SYSTEM_INFORMATION_CLASS};
use windows::Win32::Foundation::{HANDLE, HWND, LPARAM};
use windows_core::BOOL;
use windows::Win32::Graphics::Dwm::{DwmGetWindowAttribute, DWMWA_CLOAKED};
use windows::Win32::Security::{
    GetTokenInformation, LookupAccountSidW, TokenElevation, TokenUser, SID_NAME_USE, TOKEN_ELEVATION, TOKEN_QUERY,
};
use windows::Win32::Storage::FileSystem::QueryDosDeviceW;
use windows::Win32::System::Threading::{
    GetProcessInformation, OpenProcess, OpenProcessToken, ProcessMemoryPriority, ProcessPowerThrottling,
    QueryFullProcessImageNameW, MEMORY_PRIORITY_INFORMATION, PROCESS_NAME_WIN32, PROCESS_POWER_THROTTLING_STATE,
    PROCESS_QUERY_LIMITED_INFORMATION,
};
use windows::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GetWindow, GetWindowLongW, GetWindowTextLengthW, GetWindowTextW, GetWindowThreadProcessId,
    IsHungAppWindow, IsWindowVisible, GWL_EXSTYLE, GW_OWNER, WS_EX_TOOLWINDOW,
};
use windows_core::{PCWSTR, PWSTR};

const SYSTEM_PROCESS_INFORMATION: SYSTEM_INFORMATION_CLASS = SYSTEM_INFORMATION_CLASS(5);
const SYSTEM_PROCESS_ID_INFORMATION: SYSTEM_INFORMATION_CLASS = SYSTEM_INFORMATION_CLASS(88);
const STATUS_INFO_LENGTH_MISMATCH: i32 = 0xC0000004u32 as i32;

// SYSTEM_PROCESS_INFORMATION (x64) field offsets.
const P_NEXT: usize = 0;
const P_THREADS: usize = 4;
const P_PRIVATE_WS: usize = 8;
const P_CREATE: usize = 32;
const P_USER: usize = 40;
const P_KERNEL: usize = 48;
const P_NAME_LENGTH: usize = 56;
const P_NAME_BUFFER: usize = 64;
const P_BASE_PRIORITY: usize = 72;
const P_PID: usize = 80;
const P_PARENT: usize = 88;
const P_HANDLES: usize = 96;
const P_WORKING_SET: usize = 144;
const P_PRIVATE_PAGES: usize = 200;
const P_READ_BYTES: usize = 232;
const P_WRITE_BYTES: usize = 240;
const P_OTHER_BYTES: usize = 248;
const P_PEAK_VIRTUAL: usize = 112;
const P_VIRTUAL: usize = 120;
const P_PAGE_FAULTS: usize = 128;
const P_PEAK_WORKING_SET: usize = 136;
const P_PEAK_PAGEFILE: usize = 192;
const P_SIZE: usize = 256;
const T_CONTEXT_SWITCHES: usize = 64;
const LEAK_SPACING_SECONDS: u64 = 30;
const LEAK_SAMPLES: usize = 20;
// SYSTEM_THREAD_INFORMATION (x64).
const T_SIZE: usize = 80;
const T_STATE: usize = 68;
const T_WAIT_REASON: usize = 72;

struct Previous {
    created: i64,
    cpu: i64,
    io: (u64, u64, u64),
    at: Instant,
}

struct Known {
    created: i64,
    handle: Option<Owned>,
    path: Option<String>,
    user: Option<String>,
    elevated: bool,
    identity_read: bool,
    session_checked: bool,
}

struct Window {
    handle: isize,
    title: String,
    hung: bool,
}

/// Handle counts sampled every 30 s, for the possible-leak flag.
struct Trend {
    created: i64,
    handles: Vec<u32>,
    children: Vec<u32>,
    at: Instant,
}

pub struct Processes {
    trends: HashMap<u32, Trend>,
    buffer: Aligned,
    previous: HashMap<u32, Previous>,
    known: HashMap<u32, Known>,
    accounts: HashMap<Vec<u8>, Option<String>>,
    descriptions: HashMap<String, Option<String>>,
    devices: Vec<(String, String)>,
    devices_read: Option<Instant>,
    windows_directory: String,
    icons: HashMap<String, String>,
    logical: f64,
}

pub struct Row {
    pub pid: u32,
    pub created: i64,
}

impl Processes {
    pub fn new() -> Self {
        let windows_directory = util::expand_environment("%SystemRoot%");
        Self {
            trends: HashMap::new(),
            buffer: Aligned::new(1024 * 1024),
            previous: HashMap::new(),
            known: HashMap::new(),
            accounts: HashMap::new(),
            descriptions: HashMap::new(),
            devices: Vec::new(),
            devices_read: None,
            icons: HashMap::new(),
            windows_directory: windows_directory.to_lowercase(),
            logical: crate::system::logical_processors() as f64,
        }
    }

    /// Fills `self.buffer` with the process list; the number of valid bytes, or None.
    fn query(&mut self) -> Option<usize> {
        query_processes(&mut self.buffer)
    }

    pub fn sample(&mut self, json: &mut Json, quick: bool) {
        let now = Instant::now();
        let windows = read_windows();
        let Some(valid) = self.query() else {
            json.array("p");
            json.end_array();
            return;
        };
        let bytes = self.buffer.bytes()[..valid].to_vec();
        let mut seen = HashSet::new();
        let mut rows = Vec::with_capacity(400);
        let mut offset = 0usize;
        loop {
            if offset + P_SIZE > bytes.len() {
                break;
            }
            let entry = &bytes[offset..];
            let pid = read::<usize>(entry, P_PID) as u32;
            seen.insert(pid);
            rows.push(self.row(entry, pid, now, quick, &windows));
            let next = read::<u32>(entry, P_NEXT) as usize;
            if next == 0 {
                break;
            }
            offset += next;
        }
        if !quick && rows.iter().any(|row| row.pid != 0 && row.user.is_none() && self.known.get(&row.pid).is_some_and(|known| !known.session_checked)) {
            let mut names = crate::lists::service_accounts();
            for (pid, name) in session_accounts(&mut self.accounts) {
                names.entry(pid).or_insert(name);
            }
            let windows_directory = self.windows_directory.clone();
            let unknown: Vec<&Process> = rows.iter().filter(|row| row.user.is_none() && !names.contains_key(&row.pid)).collect();
            for row in unknown {
                // Kernel processes and Windows' own session-0 programs (csrss, wininit, services, lsass) run as SYSTEM.
                let kernel = row.pid == 4 || (row.path.is_none() && row.parent == 4);
                let windows_session0 = row.session == 0 && row.path.as_deref().is_some_and(|path| path.to_lowercase().starts_with(&windows_directory));
                if kernel || windows_session0 {
                    names.insert(row.pid, "NT AUTHORITY\\SYSTEM".to_owned());
                }
            }
            for row in rows.iter_mut().filter(|row| row.pid != 0 && row.user.is_none()) {
                if let Some(known) = self.known.get_mut(&row.pid) {
                    known.session_checked = true;
                    if let Some(name) = names.get(&row.pid) {
                        known.user = Some(name.clone());
                        row.user = Some(name.clone());
                    }
                }
            }
        }
        self.previous.retain(|pid, _| seen.contains(pid));
        self.trends.retain(|pid, _| seen.contains(pid));
        self.known.retain(|pid, _| seen.contains(pid));
        classify(&mut rows, &self.windows_directory);
        self.flag_children_and_leftovers(&mut rows);
        json.array("p");
        for row in &rows {
            row.write(json);
        }
        json.end_array();
    }

    fn row(&mut self, entry: &[u8], pid: u32, now: Instant, quick: bool, windows: &HashMap<u32, Window>) -> Process {
        let threads = read::<u32>(entry, P_THREADS);
        let created = read::<i64>(entry, P_CREATE);
        let cpu_ticks = read::<i64>(entry, P_USER) + read::<i64>(entry, P_KERNEL);
        let io = (read::<u64>(entry, P_READ_BYTES), read::<u64>(entry, P_WRITE_BYTES), read::<u64>(entry, P_OTHER_BYTES));
        let name_length = read::<u16>(entry, P_NAME_LENGTH) as usize / 2;
        let name_pointer = read::<usize>(entry, P_NAME_BUFFER) as *const u16;
        // The name points into our own copy's original buffer; read it from that buffer, not the copy.
        let mut name = if name_pointer.is_null() || name_length == 0 {
            String::new()
        } else {
            let base = self.buffer.bytes().as_ptr() as usize;
            let at = name_pointer as usize;
            if at >= base && at + name_length * 2 <= base + self.buffer.len() {
                String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(name_pointer, name_length) })
            } else {
                String::new()
            }
        };
        if pid == 0 {
            name = "System Idle Process".into();
        } else if pid == 4 && name.is_empty() {
            name = "System".into();
        }

        let mut item = Process {
            pid,
            parent: read::<usize>(entry, P_PARENT) as u32,
            threads,
            handles: read::<u32>(entry, P_HANDLES),
            session: read::<u32>(entry, P_HANDLES + 4),
            name,
            created,
            private: read::<u64>(entry, P_PRIVATE_WS),
            commit: read::<usize>(entry, P_PRIVATE_PAGES) as u64,
            read_total: io.0,
            write_total: io.1,
            priority: match read::<i32>(entry, P_BASE_PRIORITY) {
                24.. => "Realtime",
                13..=23 => "High",
                10..=12 => "Above normal",
                7..=9 => "Normal",
                5..=6 => "Below normal",
                1..=4 => "Low",
                _ => "Normal",
            },
            peak_working_set: read::<usize>(entry, P_PEAK_WORKING_SET) as u64,
            working_set: read::<usize>(entry, P_WORKING_SET) as u64,
            peak_commit: read::<usize>(entry, P_PEAK_PAGEFILE) as u64,
            virtual_size: read::<usize>(entry, P_VIRTUAL) as u64,
            peak_virtual: read::<usize>(entry, P_PEAK_VIRTUAL) as u64,
            page_faults: read::<u32>(entry, P_PAGE_FAULTS),
            kernel_time: read::<i64>(entry, P_KERNEL),
            user_time: read::<i64>(entry, P_USER),
            context_switches: (0..threads as usize).map(|index| read::<u32>(entry, P_SIZE + index * T_SIZE + T_CONTEXT_SWITCHES) as u64).sum(),
            ..Process::default()
        };
        item.leak = if self.leak(pid, created, item.handles, now) { "handles" } else { "" };
        if item.private == 0 {
            item.private = read::<usize>(entry, P_WORKING_SET) as u64;
        }
        item.suspended = threads > 0
            && (0..threads as usize).all(|index| {
                let at = P_SIZE + index * T_SIZE;
                read::<u32>(entry, at + T_STATE) == 5 && read::<u32>(entry, at + T_WAIT_REASON) == 5
            });

        match self.previous.get_mut(&pid) {
            Some(last) if last.created == created => {
                let seconds = now.duration_since(last.at).as_secs_f64();
                if seconds > 0.05 {
                    item.cpu = ((cpu_ticks - last.cpu) as f64 / 1e7 / seconds / self.logical * 100.0).clamp(0.0, 100.0);
                    if created != 0 && io.0 >= last.io.0 && io.1 >= last.io.1 && io.2 >= last.io.2 {
                        let read_rate = (io.0 - last.io.0) as f64 / seconds;
                        let write_rate = (io.1 - last.io.1) as f64 / seconds;
                        item.read_rate = Some(read_rate);
                        item.write_rate = Some(write_rate);
                        item.io = read_rate + write_rate + (io.2 - last.io.2) as f64 / seconds;
                    }
                    last.cpu = cpu_ticks;
                    last.io = io;
                    last.at = now;
                }
            }
            _ => {
                self.previous.insert(pid, Previous { created, cpu: cpu_ticks, io, at: now });
            }
        }

        if pid != 0 {
            let stale = self.known.get(&pid).is_none_or(|known| known.created != created);
            if stale {
                let handle = Owned::new(unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }.unwrap_or_default());
                let mut path = handle.as_ref().and_then(|handle| image_path(handle.0));
                if path.is_none() && pid != 4 {
                    path = self.path_by_id(pid);
                }
                self.known.insert(pid, Known { created, handle, path, user: None, elevated: false, identity_read: false, session_checked: false });
            }
            if let Some(known) = self.known.get_mut(&pid) {
                if let Some(handle) = &known.handle {
                    let mut throttling = PROCESS_POWER_THROTTLING_STATE { Version: 1, ..Default::default() };
                    item.efficient = unsafe {
                        GetProcessInformation(
                            handle.0,
                            ProcessPowerThrottling,
                            (&mut throttling as *mut PROCESS_POWER_THROTTLING_STATE).cast(),
                            std::mem::size_of::<PROCESS_POWER_THROTTLING_STATE>() as u32,
                        )
                    }
                    .is_ok()
                        && (throttling.ControlMask & throttling.StateMask & 1) != 0;
                    item.io_priority = crate::actions::io_priority(handle.0);
                    let mut memory = MEMORY_PRIORITY_INFORMATION::default();
                    if unsafe {
                        GetProcessInformation(
                            handle.0,
                            ProcessMemoryPriority,
                            (&mut memory as *mut MEMORY_PRIORITY_INFORMATION).cast(),
                            std::mem::size_of::<MEMORY_PRIORITY_INFORMATION>() as u32,
                        )
                    }
                    .is_ok()
                    {
                        item.memory_priority = memory.MemoryPriority.0;
                    }
                    if !known.identity_read && !quick {
                        known.identity_read = true;
                        let (user, elevated) = read_identity(handle.0, &mut self.accounts);
                        known.user = user;
                        known.elevated = elevated;
                    }
                }
                item.user = known.user.clone();
                item.elevated = known.elevated;
                item.path = known.path.clone();
            }
        }
        if let Some(path) = &item.path {
            if !self.descriptions.contains_key(path) && !quick {
                let text = crate::icons::package_app_name(path).or_else(|| util::version_string(path, "FileDescription"));
                self.descriptions.insert(path.clone(), text);
            }
            item.description = self.descriptions.get(path).cloned().flatten();
            if item.name.is_empty() {
                item.name = path.rsplit('\\').next().unwrap_or(path).to_owned();
            }
        }
        // System, Registry, Memory Compression, Secure System and the idle process have no file of their own: the
        // window shows a Windows stock icon for "::system". Packaged apps use their manifest logo.
        item.icon = Some(match &item.path {
            Some(path) => self.icons.entry(path.clone()).or_insert_with(|| crate::icons::resolve(path)).clone(),
            None => "::system".to_owned(),
        });
        if let Some(window) = windows.get(&pid) {
            item.window = window.handle;
            item.title = Some(window.title.clone());
            item.hung = window.hung;
        }
        item
    }

    /// True when the handle count has kept climbing for at least five minutes (sampled every 30 s): the
    /// signature of a handle leak.
    fn leak(&mut self, pid: u32, created: i64, handles: u32, now: Instant) -> bool {
        if pid <= 4 {
            return false;
        }
        let trend = self.trends.entry(pid).or_insert_with(|| Trend { created, handles: vec![handles], children: Vec::new(), at: now });
        if trend.created != created {
            *trend = Trend { created, handles: vec![handles], children: Vec::new(), at: now };
        } else if now.duration_since(trend.at).as_secs() >= LEAK_SPACING_SECONDS {
            trend.handles.push(handles);
            trend.at = now;
            if trend.handles.len() > LEAK_SAMPLES {
                trend.handles.remove(0);
            }
        }
        leaking(&trend.handles)
    }

    /// Two more leak signatures besides handles: a process whose child count keeps growing (children it never
    /// cleans up), and leftovers: three or more copies of one background program whose parent has exited and that
    /// have been running for ten minutes or more.
    fn flag_children_and_leftovers(&mut self, rows: &mut [Process]) {
        let born: HashMap<u32, i64> = rows.iter().map(|row| (row.pid, row.created)).collect();
        let mut children: HashMap<u32, u32> = HashMap::new();
        for row in rows.iter() {
            if born.get(&row.parent).is_some_and(|parent| *parent <= row.created) {
                *children.entry(row.parent).or_default() += 1;
            }
        }
        for row in rows.iter_mut() {
            let count = children.get(&row.pid).copied().unwrap_or(0);
            if let Some(trend) = self.trends.get_mut(&row.pid) {
                // Sampled at the same 30 s spacing as handles (the handle sample just advanced `at` when due).
                if trend.children.len() < trend.handles.len() {
                    trend.children.push(count);
                    if trend.children.len() > LEAK_SAMPLES {
                        trend.children.remove(0);
                    }
                }
                let samples = &trend.children;
                if row.leak.is_empty() && samples.len() >= 10 && row.pid > 4 {
                    let rising = samples.windows(2).filter(|pair| pair[1] > pair[0]).count();
                    if samples[samples.len() - 1] >= samples[0] + 10 && rising * 2 >= samples.len() - 1 {
                        row.leak = "children";
                    }
                }
            }
        }
        let now = crate::util::now_filetime();
        let mut orphans: HashMap<String, Vec<usize>> = HashMap::new();
        for (index, row) in rows.iter().enumerate() {
            let parent_alive = born.get(&row.parent).is_some_and(|parent| *parent <= row.created);
            let old_enough = row.created > 0 && now - row.created > 10 * 60 * 10_000_000;
            if !parent_alive && old_enough && row.group == "Background processes" && row.pid > 4 {
                if let Some(path) = &row.path {
                    orphans.entry(path.to_lowercase()).or_default().push(index);
                }
            }
        }
        for indexes in orphans.values().filter(|list| list.len() >= 3) {
            for &index in indexes {
                if rows[index].leak.is_empty() {
                    rows[index].leak = "leftover";
                }
            }
        }
    }

    /// The image of a process that cannot be opened, from its process id alone (NT path turned into a drive path).
    fn path_by_id(&mut self, pid: u32) -> Option<String> {
        let mut text = vec![0u16; 1024];
        #[repr(C)]
        struct IdInformation {
            pid: usize,
            length: u16,
            maximum: u16,
            buffer: *mut u16,
        }
        let mut info = IdInformation { pid: pid as usize, length: 0, maximum: (text.len() * 2) as u16, buffer: text.as_mut_ptr() };
        let status = unsafe {
            NtQuerySystemInformation(
                SYSTEM_PROCESS_ID_INFORMATION,
                (&mut info as *mut IdInformation).cast(),
                std::mem::size_of::<IdInformation>() as u32,
                std::ptr::null_mut(),
            )
        };
        if status.0 < 0 || info.length == 0 {
            return None;
        }
        let nt = String::from_utf16_lossy(&text[..(info.length as usize / 2).min(text.len())]);
        self.dos_path(&nt)
    }

    fn dos_path(&mut self, nt: &str) -> Option<String> {
        if self.devices_read.is_none_or(|at| at.elapsed().as_secs() > 60) {
            self.devices_read = Some(Instant::now());
            self.devices.clear();
            for letter in b'A'..=b'Z' {
                let drive = format!("{}:", letter as char);
                let name = util::wide(&drive);
                let mut target = vec![0u16; 512];
                if unsafe { QueryDosDeviceW(PCWSTR(name.as_ptr()), Some(&mut target)) } > 0 {
                    self.devices.push((from_wide(&target), drive));
                }
            }
        }
        let lower = nt.to_lowercase();
        for (device, drive) in &self.devices {
            let device_lower = device.to_lowercase();
            if lower.starts_with(&device_lower) && nt.as_bytes().get(device.len()) == Some(&b'\\') {
                return Some(format!("{drive}{}", &nt[device.len()..]));
            }
        }
        if let Some(rest) = nt.strip_prefix("\\SystemRoot\\") {
            return Some(format!("{}\\{rest}", util::expand_environment("%SystemRoot%")));
        }
        nt.strip_prefix("\\??\\").map(str::to_owned)
    }
}

/// A leak needs ten or more samples, 3000+ more handles than at the start and growth in at least 80% of the steps.
fn leaking(handles: &[u32]) -> bool {
    if handles.len() < 10 {
        return false;
    }
    let (first, last) = (handles[0], handles[handles.len() - 1]);
    let rising = handles.windows(2).filter(|pair| pair[1] > pair[0]).count();
    last >= first.saturating_add(3000) && rising * 10 >= (handles.len() - 1) * 8
}

/// Every process as (pid, creation time): the cheapest possible enumeration, for the network trace.
pub fn identities(buffer: &mut Aligned) -> Vec<Row> {
    let mut rows = Vec::new();
    let Some(valid) = query_processes(buffer) else { return rows };
    let bytes = &buffer.bytes()[..valid];
    let mut offset = 0usize;
    while offset + P_SIZE <= bytes.len() {
        let entry = &bytes[offset..];
        rows.push(Row { pid: read::<usize>(entry, P_PID) as u32, created: read::<i64>(entry, P_CREATE) });
        let next = read::<u32>(entry, P_NEXT) as usize;
        if next == 0 {
            break;
        }
        offset += next;
    }
    rows
}

/// Processes whose image name is `name` (case-insensitive), as (pid, session, creation time).
pub fn named(buffer: &mut Aligned, name: &str) -> Vec<(u32, u32, i64)> {
    let mut rows = Vec::new();
    let Some(valid) = query_processes(buffer) else { return rows };
    let base = buffer.bytes().as_ptr() as usize;
    let length = buffer.len();
    let bytes = &buffer.bytes()[..valid];
    let mut offset = 0usize;
    while offset + P_SIZE <= bytes.len() {
        let entry = &bytes[offset..];
        let units = read::<u16>(entry, P_NAME_LENGTH) as usize / 2;
        let pointer = read::<usize>(entry, P_NAME_BUFFER);
        if units > 0 && pointer >= base && pointer + units * 2 <= base + length {
            let image = String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(pointer as *const u16, units) });
            if image.eq_ignore_ascii_case(name) {
                rows.push((read::<usize>(entry, P_PID) as u32, read::<u32>(entry, P_HANDLES + 4), read::<i64>(entry, P_CREATE)));
            }
        }
        let next = read::<u32>(entry, P_NEXT) as usize;
        if next == 0 {
            break;
        }
        offset += next;
    }
    rows
}

/// Every process as (pid, parent pid, creation time), for ending a process tree.
pub fn parents(buffer: &mut Aligned) -> Vec<(u32, u32, i64)> {
    let mut rows = Vec::new();
    let Some(valid) = query_processes(buffer) else { return rows };
    let bytes = &buffer.bytes()[..valid];
    let mut offset = 0usize;
    while offset + P_SIZE <= bytes.len() {
        let entry = &bytes[offset..];
        rows.push((read::<usize>(entry, P_PID) as u32, read::<usize>(entry, P_PARENT) as u32, read::<i64>(entry, P_CREATE)));
        let next = read::<u32>(entry, P_NEXT) as usize;
        if next == 0 {
            break;
        }
        offset += next;
    }
    rows
}

fn query_processes(buffer: &mut Aligned) -> Option<usize> {
    for _ in 0..8 {
        let mut needed = 0u32;
        let status = unsafe {
            NtQuerySystemInformation(SYSTEM_PROCESS_INFORMATION, buffer.ptr().cast(), buffer.len() as u32, &mut needed)
        };
        if status.0 >= 0 {
            return Some((needed as usize).min(buffer.len()).max(if needed == 0 { buffer.len() } else { 0 }));
        }
        if status.0 != STATUS_INFO_LENGTH_MISMATCH {
            return None;
        }
        buffer.grow((needed as usize).max(buffer.len()) + 256 * 1024);
    }
    None
}

fn image_path(process: HANDLE) -> Option<String> {
    let mut text = vec![0u16; 1024];
    let mut size = text.len() as u32;
    unsafe { QueryFullProcessImageNameW(process, PROCESS_NAME_WIN32, PWSTR(text.as_mut_ptr()), &mut size) }.ok()?;
    Some(String::from_utf16_lossy(&text[..size as usize]))
}

fn read_identity(process: HANDLE, accounts: &mut HashMap<Vec<u8>, Option<String>>) -> (Option<String>, bool) {
    let mut token = HANDLE::default();
    if unsafe { OpenProcessToken(process, TOKEN_QUERY, &mut token) }.is_err() {
        return (None, false);
    }
    let Some(token) = Owned::new(token) else { return (None, false) };
    let mut elevation = TOKEN_ELEVATION::default();
    let mut length = 0u32;
    let elevated = unsafe {
        GetTokenInformation(
            token.0,
            TokenElevation,
            Some((&mut elevation as *mut TOKEN_ELEVATION).cast()),
            std::mem::size_of::<TOKEN_ELEVATION>() as u32,
            &mut length,
        )
    }
    .is_ok()
        && elevation.TokenIsElevated != 0;
    let mut buffer = Aligned::new(256);
    let mut needed = 0u32;
    if unsafe { GetTokenInformation(token.0, TokenUser, Some(buffer.ptr().cast()), buffer.len() as u32, &mut needed) }.is_err() {
        if needed == 0 || needed > 64 * 1024 {
            return (None, elevated);
        }
        buffer.grow(needed as usize);
        if unsafe { GetTokenInformation(token.0, TokenUser, Some(buffer.ptr().cast()), buffer.len() as u32, &mut needed) }.is_err() {
            return (None, elevated);
        }
    }
    // TOKEN_USER starts with the SID pointer.
    let sid = read::<usize>(buffer.bytes(), 0) as *mut core::ffi::c_void;
    if sid.is_null() {
        return (None, elevated);
    }
    (account(sid, accounts), elevated)
}

/// "DOMAIN\user" for a SID, cached by the SID's bytes.
fn account(sid: *mut core::ffi::c_void, accounts: &mut HashMap<Vec<u8>, Option<String>>) -> Option<String> {
    if sid.is_null() || !unsafe { windows::Win32::Security::IsValidSid(windows::Win32::Security::PSID(sid)) }.as_bool() {
        return None;
    }
    let sid_length = unsafe { windows::Win32::Security::GetLengthSid(windows::Win32::Security::PSID(sid)) } as usize;
    let key = unsafe { std::slice::from_raw_parts(sid as *const u8, sid_length.min(68)) }.to_vec();
    if let Some(known) = accounts.get(&key) {
        return known.clone();
    }
    let mut name = vec![0u16; 256];
    let mut domain = vec![0u16; 256];
    let (mut name_length, mut domain_length) = (name.len() as u32, domain.len() as u32);
    let mut kind = SID_NAME_USE::default();
    let account = unsafe {
        LookupAccountSidW(
            PCWSTR::null(),
            windows::Win32::Security::PSID(sid),
            Some(PWSTR(name.as_mut_ptr())),
            &mut name_length,
            Some(PWSTR(domain.as_mut_ptr())),
            &mut domain_length,
            &mut kind,
        )
    }
    .ok()
    .map(|_| {
        let (name, domain) = (from_wide(&name), from_wide(&domain));
        if domain.is_empty() { name } else { format!("{domain}\\{name}") }
    });
    accounts.insert(key, account.clone());
    account
}

/// Account names of processes whose token cannot be opened without elevation (SYSTEM, services, other users):
/// the Terminal Services process list carries every process's user SID, also for standard users.
fn session_accounts(accounts: &mut HashMap<Vec<u8>, Option<String>>) -> HashMap<u32, String> {
    use windows::Win32::System::RemoteDesktop::{WTSEnumerateProcessesExW, WTSFreeMemoryExW, WTSTypeProcessInfoLevel1, WTS_CURRENT_SERVER_HANDLE, WTS_PROCESS_INFO_EXW};
    let mut found = HashMap::new();
    let mut level = 1u32;
    let mut list = PWSTR::null();
    let mut count = 0u32;
    if unsafe { WTSEnumerateProcessesExW(Some(WTS_CURRENT_SERVER_HANDLE), &mut level, 0xFFFF_FFFE, &mut list, &mut count) }.is_err() || list.is_null() {
        return found;
    }
    let entries = list.0 as *const WTS_PROCESS_INFO_EXW;
    for index in 0..count as usize {
        let entry = unsafe { &*entries.add(index) };
        if let Some(name) = account(entry.pUserSid.0, accounts) {
            found.insert(entry.ProcessId, name);
        }
    }
    let _ = unsafe { WTSFreeMemoryExW(WTSTypeProcessInfoLevel1, list.0 as *const core::ffi::c_void, count) };
    found
}

fn read_windows() -> HashMap<u32, Window> {
    let mut found: HashMap<u32, Window> = HashMap::new();
    unsafe extern "system" fn visit(window: HWND, parameter: LPARAM) -> BOOL {
        let found = &mut *(parameter.0 as *mut HashMap<u32, Window>);
        if !IsWindowVisible(window).as_bool() || GetWindow(window, GW_OWNER).is_ok_and(|owner| !owner.0.is_null()) {
            return true.into();
        }
        if (GetWindowLongW(window, GWL_EXSTYLE) as u32 & WS_EX_TOOLWINDOW.0) != 0 {
            return true.into();
        }
        let mut cloaked = 0u32;
        if DwmGetWindowAttribute(window, DWMWA_CLOAKED, (&mut cloaked as *mut u32).cast(), 4).is_ok() && cloaked != 0 {
            return true.into();
        }
        let length = GetWindowTextLengthW(window);
        if length <= 0 {
            return true.into();
        }
        let mut text = vec![0u16; length as usize + 1];
        let copied = GetWindowTextW(window, &mut text).max(0) as usize;
        let mut pid = 0u32;
        GetWindowThreadProcessId(window, Some(&mut pid));
        found.entry(pid).or_insert_with(|| Window {
            handle: window.0 as isize,
            title: String::from_utf16_lossy(&text[..copied.min(text.len())]),
            hung: IsHungAppWindow(window).as_bool(),
        });
        true.into()
    }
    unsafe {
        let _ = EnumWindows(Some(visit), LPARAM(&mut found as *mut _ as isize));
    }
    found
}

#[derive(Default)]
struct Process {
    pid: u32,
    session: u32,
    parent: u32,
    threads: u32,
    handles: u32,
    name: String,
    path: Option<String>,
    icon: Option<String>,
    description: Option<String>,
    user: Option<String>,
    title: Option<String>,
    window: isize,
    hung: bool,
    elevated: bool,
    efficient: bool,
    suspended: bool,
    memory_priority: u32,
    cpu: f64,
    private: u64,
    commit: u64,
    io: f64,
    read_rate: Option<f64>,
    write_rate: Option<f64>,
    created: i64,
    priority: &'static str,
    read_total: u64,
    write_total: u64,
    group: &'static str,
    group_key: String,
    io_priority: Option<u32>,
    peak_working_set: u64,
    working_set: u64,
    peak_commit: u64,
    virtual_size: u64,
    peak_virtual: u64,
    page_faults: u32,
    kernel_time: i64,
    user_time: i64,
    context_switches: u64,
    leak: &'static str,
}

impl Process {
    fn write(&self, json: &mut Json) {
        json.begin_object();
        json.int("pid", self.pid as i64);
        json.int("ppid", self.parent as i64);
        json.int("th", self.threads as i64);
        json.int("h", self.handles as i64);
        json.str("n", &self.name);
        json.opt_str("path", self.path.as_deref());
        json.opt_str("icon", self.icon.as_deref());
        json.opt_str("desc", self.description.as_deref());
        json.opt_str("user", self.user.as_deref());
        json.opt_str("title", self.title.as_deref());
        if self.window != 0 {
            json.int("win", self.window as i64);
        }
        json.bool("hung", self.hung);
        json.bool("elev", self.elevated);
        json.bool("eff", self.efficient);
        json.bool("susp", self.suspended);
        json.int("mp", self.memory_priority as i64);
        json.num("cpu", self.cpu);
        json.int("priv", self.private as i64);
        json.int("commit", self.commit as i64);
        json.num("io", self.io);
        json.opt_num("rd", self.read_rate);
        json.opt_num("wr", self.write_rate);
        json.int("st", self.created);
        json.str("prio", self.priority);
        json.int("rb", self.read_total as i64);
        json.int("wb", self.write_total as i64);
        json.str("grp", self.group);
        json.str("gk", &self.group_key);
        json.int("ses", self.session as i64);
        if let Some(priority) = self.io_priority {
            json.int("iop", priority as i64);
        }
        json.int("ws", self.working_set as i64);
        json.int("pws", self.peak_working_set as i64);
        json.int("pcm", self.peak_commit as i64);
        json.int("vm", self.virtual_size as i64);
        json.int("pvm", self.peak_virtual as i64);
        json.int("pf", self.page_faults as i64);
        json.int("kt", self.kernel_time);
        json.int("ut", self.user_time);
        json.int("cs", self.context_switches as i64);
        if !self.leak.is_empty() {
            json.str("leak", self.leak);
        }
        json.end_object();
    }
}

/// Apps are what you can see, Windows processes belong to the system, everything else runs in the background.
/// Several processes of one app (a browser's helpers) share a group so they can be shown as one row.
fn classify(all: &mut [Process], windows_directory: &str) {
    let key = |item: &Process| item.path.as_deref().unwrap_or(&item.name).to_lowercase();
    let apps: HashSet<String> = all.iter().filter(|item| item.window != 0 && item.pid > 4).map(key).collect();
    for item in all.iter_mut() {
        let group_key = key(item);
        item.group = if (item.window != 0 && item.pid > 4) || apps.contains(&group_key) {
            "Apps"
        } else if item.pid <= 4
            || (item.path.is_none() && item.parent == 4)
            || item.path.as_deref().is_some_and(|path| {
                let path = path.to_lowercase();
                path.starts_with(windows_directory) && !path.contains("\\systemapps\\") && !path.contains("\\winsxs\\")
            })
        {
            "Windows processes"
        } else {
            "Background processes"
        };
        item.group_key = group_key;
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn leak_needs_steady_growth() {
        let rising: Vec<u32> = (0..12).map(|step| 1000 + step * 400).collect();
        assert!(super::leaking(&rising));
        let flat = vec![5000u32; 12];
        assert!(!super::leaking(&flat));
        let spike: Vec<u32> = (0..12).map(|step| if step == 11 { 9000 } else { 1000 }).collect();
        assert!(!super::leaking(&spike));
        assert!(!super::leaking(&rising[..5]));
    }
}
