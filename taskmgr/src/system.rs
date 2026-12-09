//! Machine totals: CPU per logical processor, clocks, memory, commit, pools and counts.

use crate::util::{read, Aligned, Json};
use windows::Wdk::System::SystemInformation::{NtQuerySystemInformation, SYSTEM_INFORMATION_CLASS};
use windows::Win32::System::Power::{CallNtPowerInformation, ProcessorInformation};
use windows::Win32::System::ProcessStatus::{GetPerformanceInfo, PERFORMANCE_INFORMATION};
use windows::Win32::System::SystemInformation::{GetSystemInfo, GetTickCount64, GlobalMemoryStatusEx, MEMORYSTATUSEX, SYSTEM_INFO};

const SYSTEM_PROCESSOR_PERFORMANCE: SYSTEM_INFORMATION_CLASS = SYSTEM_INFORMATION_CLASS(8);

pub fn logical_processors() -> u32 {
    let mut info = SYSTEM_INFO::default();
    unsafe { GetSystemInfo(&mut info) };
    info.dwNumberOfProcessors.max(1)
}

pub struct System {
    last: Option<(Vec<i64>, Vec<i64>)>,
    memory: Option<crate::counters::Query>,
}

impl System {
    pub fn new() -> Self {
        Self { last: None, memory: None }
    }

    /// Whole-machine CPU percent only (for the tray meter, which keeps its own sampler).
    pub fn cpu(&mut self) -> f64 {
        let mut json = Json::new();
        json.begin_object();
        self.sample(&mut json);
        json.end_object();
        json.out.split("\"cpu\":").nth(1).and_then(|rest| rest.split(',').next()).and_then(|value| value.parse().ok()).unwrap_or(0.0)
    }

    /// Memory composition like Windows' own graph: modified, standby and free page lists (no privilege needed).
    fn memory_lists(&mut self) -> Option<(f64, f64, f64)> {
        use windows::Win32::System::Performance::PDH_FMT_LARGE;
        if self.memory.is_none() {
            self.memory = crate::counters::Query::open(&[
                "\\Memory\\Modified Page List Bytes",
                "\\Memory\\Standby Cache Core Bytes",
                "\\Memory\\Standby Cache Normal Priority Bytes",
                "\\Memory\\Standby Cache Reserve Bytes",
                "\\Memory\\Free & Zero Page List Bytes",
            ]);
        }
        let query = self.memory.as_ref()?;
        if !query.collect() {
            return None;
        }
        let value = |index: usize| query.values(index, PDH_FMT_LARGE).first().map_or(0.0, |(_, value)| *value);
        Some((value(0), value(1) + value(2) + value(3), value(4)))
    }

    pub fn sample(&mut self, json: &mut Json) {
        let count = logical_processors() as usize;
        let mut cores = vec![0f64; count];
        let mut total = 0f64;
        // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION: idle, kernel (includes idle), user, dpc, interrupt, count = 48 bytes.
        let mut buffer = Aligned::new(48 * count);
        let status = unsafe {
            NtQuerySystemInformation(SYSTEM_PROCESSOR_PERFORMANCE, buffer.ptr().cast(), (48 * count) as u32, std::ptr::null_mut())
        };
        if status.0 >= 0 {
            let bytes = buffer.bytes();
            let mut idle = vec![0i64; count];
            let mut busy = vec![0i64; count];
            for index in 0..count {
                let at = index * 48;
                let idle_time = read::<i64>(bytes, at);
                idle[index] = idle_time;
                busy[index] = read::<i64>(bytes, at + 8) + read::<i64>(bytes, at + 16) - idle_time;
            }
            if let Some((last_idle, last_busy)) = &self.last {
                if last_idle.len() == count {
                    let (mut used, mut all) = (0f64, 0f64);
                    for index in 0..count {
                        let di = (idle[index] - last_idle[index]) as f64;
                        let db = (busy[index] - last_busy[index]) as f64;
                        let sum = di + db;
                        cores[index] = if sum > 0.0 { (db * 100.0 / sum).clamp(0.0, 100.0) } else { 0.0 };
                        used += db;
                        all += sum;
                    }
                    total = if all > 0.0 { (used * 100.0 / all).clamp(0.0, 100.0) } else { 0.0 };
                }
            }
            self.last = Some((idle, busy));
        }

        // PROCESSOR_POWER_INFORMATION: Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState.
        let mut power = vec![0u32; 6 * count];
        let mut mhz = vec![0f64; count];
        let mut maximum = 0f64;
        let mut current = 0f64;
        let status = unsafe {
            CallNtPowerInformation(
                ProcessorInformation,
                None,
                0,
                Some(power.as_mut_ptr().cast()),
                (power.len() * 4) as u32,
            )
        };
        if status.0 == 0 {
            for chunk in power.chunks_exact(6) {
                let number = chunk[0] as usize;
                if number < count && chunk[2] > 0 {
                    mhz[number] = chunk[2] as f64;
                }
                maximum = maximum.max(chunk[1] as f64);
            }
            let reported: Vec<f64> = mhz.iter().copied().filter(|clock| *clock > 0.0).collect();
            if !reported.is_empty() {
                current = reported.iter().sum::<f64>() / reported.len() as f64;
            }
        }

        let mut status = MEMORYSTATUSEX { dwLength: std::mem::size_of::<MEMORYSTATUSEX>() as u32, ..Default::default() };
        let _ = unsafe { GlobalMemoryStatusEx(&mut status) };
        let mut info = PERFORMANCE_INFORMATION::default();
        let have = unsafe { GetPerformanceInfo(&mut info, std::mem::size_of::<PERFORMANCE_INFORMATION>() as u32) }.is_ok();
        let page = if have { info.PageSize as i64 } else { 4096 };

        json.object("s");
        json.num("cpu", total);
        json.array("cores");
        for core in &cores {
            json.item_num(*core);
        }
        json.end_array();
        json.array("mhz");
        for clock in &mhz {
            json.item_num(*clock);
        }
        json.end_array();
        json.num("cur", current);
        json.num("base", maximum);
        json.int("lp", count as i64);
        json.int("mt", status.ullTotalPhys as i64);
        json.int("ma", status.ullAvailPhys as i64);
        json.int("mc", if have { info.SystemCache as i64 * page } else { 0 });
        json.int("cu", if have { info.CommitTotal as i64 * page } else { (status.ullTotalPageFile - status.ullAvailPageFile) as i64 });
        json.int("cl", if have { info.CommitLimit as i64 * page } else { status.ullTotalPageFile as i64 });
        json.int("pp", if have { info.KernelPaged as i64 * page } else { 0 });
        json.int("np", if have { info.KernelNonpaged as i64 * page } else { 0 });
        json.int("pc", if have { info.ProcessCount as i64 } else { 0 });
        json.int("tc", if have { info.ThreadCount as i64 } else { 0 });
        json.int("hc", if have { info.HandleCount as i64 } else { 0 });
        json.int("up", unsafe { GetTickCount64() } as i64);
        if let Some((modified, standby, free)) = self.memory_lists() {
            json.num("mod", modified);
            json.num("sb", standby);
            json.num("fr", free);
        }
        let mut power = windows::Win32::System::Power::SYSTEM_POWER_STATUS::default();
        if unsafe { windows::Win32::System::Power::GetSystemPowerStatus(&mut power) }.is_ok() && power.BatteryFlag != 128 && power.BatteryLifePercent <= 100 {
            json.int("bat", power.BatteryLifePercent as i64);
            json.bool("ac", power.ACLineStatus == 1);
            if power.BatteryLifeTime != u32::MAX {
                json.int("batl", power.BatteryLifeTime as i64);
            }
        }
        json.end_object();
    }
}
