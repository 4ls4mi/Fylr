//! Per-process network rates for every process from a private real-time ETW session on the
//! Microsoft-Windows-Kernel-Network provider (TCP and UDP, IPv4 and IPv6 send/receive events). No capture files, no
//! endpoint logging, no drivers.
//!
//! Starting the session needs administrator rights (or membership of Performance Log Users). Without them the
//! status is `DENIED`; Fylr then offers its existing fallback: a separately elevated Fylr helper
//! (`--process-network-telemetry`, see ElevatedProcessNetwork.cs) runs this same tracker and sends only aggregate
//! per-process rates back over a local pipe.

use crate::util::wide;
use std::collections::HashMap;
use std::sync::atomic::{AtomicI32, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Instant;
use windows::Win32::Foundation::ERROR_ACCESS_DENIED;
use windows::Win32::System::Diagnostics::Etw::{
    CloseTrace, ControlTraceW, EnableTraceEx2, OpenTraceW, ProcessTrace, StartTraceW, CONTROLTRACE_HANDLE,
    EVENT_CONTROL_CODE_ENABLE_PROVIDER, EVENT_RECORD, EVENT_TRACE_CONTROL_QUERY, EVENT_TRACE_CONTROL_STOP,
    EVENT_TRACE_LOGFILEW, EVENT_TRACE_PROPERTIES, EVENT_TRACE_REAL_TIME_MODE, PROCESSTRACE_HANDLE,
    PROCESS_TRACE_MODE_EVENT_RECORD, PROCESS_TRACE_MODE_REAL_TIME, WNODE_FLAG_TRACED_GUID,
};
use windows_core::{GUID, PCWSTR, PWSTR};

const KERNEL_NETWORK: GUID = GUID::from_u128(0x7dd42a49_5329_4832_8dfd_43d979153a88);
const KEYWORDS: u64 = 0x10 | 0x20; // IPv4 and IPv6
const INVALID_TRACE: u64 = u64::MAX;

pub const WAITING: i32 = 0;
pub const READY: i32 = 1;
pub const DENIED: i32 = 2;
pub const UNAVAILABLE: i32 = 3;
pub const LOST_SAMPLES: i32 = 4;

/// Send (10, 26, 42, 58) and receive (11, 27, 43, 59) events of IPv4/IPv6 TCP and UDP, version 0 layout only.
pub fn direction(provider: &GUID, id: u16, version: u8) -> Option<bool> {
    let download = matches!(id, 11 | 27 | 43 | 59);
    (*provider == KERNEL_NETWORK && version == 0 && (download || matches!(id, 10 | 26 | 42 | 58))).then_some(download)
}

struct Counter {
    started: i64,
    download: u64,
    upload: u64,
}

/// Bytes per process between samples, turned into per-second rates once at least a second has passed.
#[derive(Default)]
pub struct Intervals {
    counters: HashMap<u32, Counter>,
    rates: HashMap<u32, (i64, f64, f64)>,
    previous: Option<Instant>,
    loss: (u32, u32),
    status: i32,
}

impl Intervals {
    pub fn record(&mut self, pid: u32, timestamp: i64, bytes: u32, download: bool) {
        let Some(counter) = self.counters.get_mut(&pid) else { return };
        if timestamp < counter.started {
            return;
        }
        if download {
            counter.download += bytes as u64;
        } else {
            counter.upload += bytes as u64;
        }
    }

    /// Advances the window for the running processes `(pid, created)`; returns the status.
    pub fn sample(&mut self, processes: &[(u32, i64)], now: Instant, lost: (u32, u32)) -> i32 {
        let elapsed = self.previous.map_or(0.0, |before| now.duration_since(before).as_secs_f64());
        let lost_any = self.loss != lost;
        if self.previous.is_none() || elapsed >= 1.0 || lost_any {
            let mut counters = HashMap::with_capacity(processes.len());
            let mut rates = HashMap::with_capacity(processes.len());
            for &(pid, started) in processes {
                if pid == 0 || started <= 0 {
                    continue;
                }
                if !lost_any && elapsed >= 1.0 {
                    if let Some(count) = self.counters.get(&pid).filter(|count| count.started == started) {
                        rates.insert(pid, (started, count.download as f64 / elapsed, count.upload as f64 / elapsed));
                    }
                }
                counters.insert(pid, Counter { started, download: 0, upload: 0 });
            }
            self.status = if self.previous.is_none() { WAITING } else if lost_any { LOST_SAMPLES } else { READY };
            self.counters = counters;
            self.rates = rates;
            self.previous = Some(now);
            self.loss = lost;
        }
        self.status
    }

    pub fn rate(&self, pid: u32, started: i64) -> Option<(f64, f64)> {
        self.rates.get(&pid).filter(|rate| rate.0 == started).map(|rate| (rate.1, rate.2))
    }
}

struct Shared {
    intervals: Mutex<Intervals>,
    status: AtomicI32,
}

pub struct Tracker {
    shared: Arc<Shared>,
    name: String,
    session: Mutex<(u64, u64)>, // control handle, consumer handle
}

fn properties(name: &str) -> Vec<u64> {
    let size = std::mem::size_of::<EVENT_TRACE_PROPERTIES>();
    let length = size + (name.len() + 1) * 2;
    let mut buffer = vec![0u64; length.div_ceil(8)];
    let props = buffer.as_mut_ptr().cast::<EVENT_TRACE_PROPERTIES>();
    unsafe {
        (*props).Wnode.BufferSize = length as u32;
        (*props).Wnode.ClientContext = 1;
        (*props).Wnode.Flags = WNODE_FLAG_TRACED_GUID;
        (*props).BufferSize = 64;
        (*props).FlushTimer = 1;
        (*props).LogFileMode = EVENT_TRACE_REAL_TIME_MODE;
        (*props).LoggerNameOffset = size as u32;
    }
    buffer
}

unsafe extern "system" fn on_record(record: *mut EVENT_RECORD) {
    let Some(record) = record.as_ref() else { return };
    let header = &record.EventHeader;
    let Some(download) = direction(&header.ProviderId, header.EventDescriptor.Id, header.EventDescriptor.Version) else { return };
    // The manifest puts PID and size first on these events; the header PID can belong to a worker thread.
    if record.UserData.is_null() || record.UserDataLength < 8 || record.UserContext.is_null() {
        return;
    }
    let pid = std::ptr::read_unaligned(record.UserData as *const u32);
    let size = std::ptr::read_unaligned((record.UserData as *const u32).add(1));
    if pid == 0 || size == 0 {
        return;
    }
    let shared = &*(record.UserContext as *const Shared);
    if let Ok(mut intervals) = shared.intervals.lock() {
        intervals.record(pid, header.TimeStamp, size, download);
    }
}

impl Tracker {
    pub fn start() -> Arc<Self> {
        let name = format!("Fylr.ProcessNetwork.{}.{:x}", std::process::id(), crate::util::now_filetime());
        let tracker = Arc::new(Self {
            shared: Arc::new(Shared { intervals: Mutex::new(Intervals::default()), status: AtomicI32::new(WAITING) }),
            name,
            session: Mutex::new((0, 0)),
        });
        let worker = tracker.clone();
        let spawned = std::thread::Builder::new().name("Fylr network telemetry".into()).spawn(move || worker.run());
        if spawned.is_err() {
            tracker.shared.status.store(UNAVAILABLE, Ordering::SeqCst);
        }
        tracker
    }

    fn fail(&self, error: u32) {
        self.shared.status.store(if error == ERROR_ACCESS_DENIED.0 { DENIED } else { UNAVAILABLE }, Ordering::SeqCst);
    }

    fn run(self: Arc<Self>) {
        let name = wide(&self.name);
        let consumer;
        {
            let Ok(mut session) = self.session.lock() else { return };
            if self.shared.status.load(Ordering::SeqCst) == UNAVAILABLE {
                return; // stopped before it started
            }
            let mut props = properties(&self.name);
            let mut handle = CONTROLTRACE_HANDLE::default();
            let error = unsafe { StartTraceW(&mut handle, PCWSTR(name.as_ptr()), props.as_mut_ptr().cast()) };
            if error.0 != 0 {
                self.fail(error.0);
                return;
            }
            session.0 = handle.Value;
            let error = unsafe {
                EnableTraceEx2(handle, &KERNEL_NETWORK, EVENT_CONTROL_CODE_ENABLE_PROVIDER.0, 4, KEYWORDS, 0, 0, None)
            };
            if error.0 != 0 {
                self.fail(error.0);
                self.close(&mut session);
                return;
            }
            let mut logger = name.clone();
            let mut settings = EVENT_TRACE_LOGFILEW { LoggerName: PWSTR(logger.as_mut_ptr()), ..Default::default() };
            settings.Anonymous1.ProcessTraceMode = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD;
            settings.Anonymous2.EventRecordCallback = Some(on_record);
            settings.Context = Arc::as_ptr(&self.shared) as *mut core::ffi::c_void;
            let trace = unsafe { OpenTraceW(&mut settings) };
            if trace.Value == INVALID_TRACE {
                self.fail(unsafe { windows::Win32::Foundation::GetLastError() }.0);
                self.close(&mut session);
                return;
            }
            session.1 = trace.Value;
            consumer = trace;
            self.shared.status.store(READY, Ordering::SeqCst);
        }
        // Blocks until the session stops; `self` (and the shared counters the callback uses) stay alive meanwhile.
        let _ = unsafe { ProcessTrace(&[consumer], None, None) };
        let status = self.shared.status.load(Ordering::SeqCst);
        if status != DENIED {
            self.shared.status.store(UNAVAILABLE, Ordering::SeqCst);
        }
        if let Ok(mut session) = self.session.lock() {
            self.close(&mut session);
        }
    }

    fn close(&self, session: &mut (u64, u64)) {
        if session.1 != 0 {
            let _ = unsafe { CloseTrace(PROCESSTRACE_HANDLE { Value: session.1 }) };
            session.1 = 0;
        }
        if session.0 != 0 {
            let mut props = properties(&self.name);
            let _ = unsafe { ControlTraceW(CONTROLTRACE_HANDLE { Value: session.0 }, PCWSTR::null(), props.as_mut_ptr().cast(), EVENT_TRACE_CONTROL_STOP) };
            session.0 = 0;
        }
    }

    pub fn stop(&self) {
        if let Ok(mut session) = self.session.lock() {
            self.shared.status.store(UNAVAILABLE, Ordering::SeqCst);
            self.close(&mut session);
        }
    }

    /// Samples the window for `processes` and returns (status, rate lookup).
    pub fn sample<R>(&self, processes: &[(u32, i64)], read: impl FnOnce(i32, &Intervals) -> R) -> R {
        let status = self.shared.status.load(Ordering::SeqCst);
        let empty = Intervals::default();
        if status != READY {
            return read(status, &empty);
        }
        let lost = {
            let Ok(session) = self.session.lock() else { return read(UNAVAILABLE, &empty) };
            let mut props = properties(&self.name);
            let error = unsafe { ControlTraceW(CONTROLTRACE_HANDLE { Value: session.0 }, PCWSTR::null(), props.as_mut_ptr().cast(), EVENT_TRACE_CONTROL_QUERY) };
            if error.0 != 0 {
                return read(if error.0 == ERROR_ACCESS_DENIED.0 { DENIED } else { UNAVAILABLE }, &empty);
            }
            let props = props.as_ptr().cast::<EVENT_TRACE_PROPERTIES>();
            unsafe { ((*props).EventsLost, (*props).RealTimeBuffersLost) }
        };
        let Ok(mut intervals) = self.shared.intervals.lock() else { return read(UNAVAILABLE, &empty) };
        let status = intervals.sample(processes, Instant::now(), lost);
        read(status, &intervals)
    }
}

impl Drop for Tracker {
    fn drop(&mut self) {
        self.stop();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    #[test]
    fn classifies_send_and_receive_events() {
        assert!([10u16, 26, 42, 58].iter().all(|&id| direction(&KERNEL_NETWORK, id, 0) == Some(false)));
        assert!([11u16, 27, 43, 59].iter().all(|&id| direction(&KERNEL_NETWORK, id, 0) == Some(true)));
        assert_eq!(direction(&KERNEL_NETWORK, 14, 0), None);
        assert_eq!(direction(&KERNEL_NETWORK, 10, 1), None);
        assert_eq!(direction(&GUID::zeroed(), 10, 0), None);
    }

    #[test]
    fn rates_need_a_full_second_and_matching_identity() {
        let mut intervals = Intervals::default();
        let start = Instant::now();
        let processes = [(42u32, 1000i64), (43, 1000), (44, 0)];
        assert_eq!(intervals.sample(&processes, start, (0, 0)), WAITING);
        intervals.record(42, 2000, 2400, true);
        intervals.record(42, 2000, 1200, false);
        intervals.record(42, 999, 10000, false); // before the process started: someone else's traffic
        intervals.record(44, 2000, 10000, true); // unknown identity
        assert_eq!(intervals.sample(&processes, start + Duration::from_secs(2), (0, 0)), READY);
        assert_eq!(intervals.rate(42, 1000), Some((1200.0, 600.0)));
        assert_eq!(intervals.rate(43, 1000), Some((0.0, 0.0)));
        assert_eq!(intervals.rate(44, 0), None);
        assert_eq!(intervals.rate(42, 1001), None);
        assert_eq!(intervals.sample(&processes, start + Duration::from_secs(4), (1, 0)), LOST_SAMPLES);
        assert_eq!(intervals.rate(42, 1000), None);
    }

    #[test]
    fn reused_pids_and_lost_data_never_borrow_rates() {
        let mut intervals = Intervals::default();
        let start = Instant::now();
        intervals.sample(&[(42, 1000)], start, (0, 0));
        intervals.record(42, 2000, 9000, true);
        let reused = [(42u32, 3000i64)];
        assert_eq!(intervals.sample(&reused, start + Duration::from_secs(1), (0, 0)), READY);
        assert_eq!(intervals.rate(42, 3000), None); // a reused PID does not inherit the previous process's rate
        intervals.record(42, 2000, 9000, true); // late event older than the new process
        intervals.record(42, 3200, 700, false);
        intervals.sample(&reused, start + Duration::from_secs(2), (0, 0));
        assert_eq!(intervals.rate(42, 3000), Some((0.0, 700.0)));
        intervals.record(42, 3300, 8000, true);
        assert_eq!(intervals.sample(&reused, start + Duration::from_secs(3), (1, 0)), LOST_SAMPLES);
        assert_eq!(intervals.rate(42, 3000), None);
        intervals.record(42, 3400, 1234, true);
        assert_eq!(intervals.sample(&reused, start + Duration::from_secs(4), (1, 0)), READY);
        assert_eq!(intervals.rate(42, 3000), Some((1234.0, 0.0)));
    }
}
