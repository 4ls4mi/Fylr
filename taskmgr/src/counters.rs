//! Disks and GPUs through Windows performance counters (PDH): one open query per area, so each sample is a single
//! collect plus formatted reads, with rates computed by PDH from the previous collect.

use crate::util::{from_pwstr, wide, Json};
use std::collections::HashMap;
use windows::Win32::Graphics::Dxgi::{CreateDXGIFactory1, IDXGIAdapter1, IDXGIFactory1, DXGI_ADAPTER_FLAG_SOFTWARE};
use windows::Win32::System::Performance::{
    PdhAddEnglishCounterW, PdhCloseQuery, PdhCollectQueryData, PdhGetFormattedCounterArrayW, PdhOpenQueryW,
    PDH_FMT, PDH_FMT_COUNTERVALUE_ITEM_W, PDH_FMT_DOUBLE, PDH_FMT_LARGE, PDH_HCOUNTER, PDH_HQUERY,
};
use windows_core::PCWSTR;

const PDH_MORE_DATA: u32 = 0x800007D2;
const PDH_FMT_NOCAP100: PDH_FMT = PDH_FMT(0x8000);

pub(crate) struct Query {
    query: PDH_HQUERY,
    counters: Vec<PDH_HCOUNTER>,
}

unsafe impl Send for Query {}

impl Query {
    pub(crate) fn open(paths: &[&str]) -> Option<Self> {
        let mut query = PDH_HQUERY::default();
        if unsafe { PdhOpenQueryW(PCWSTR::null(), 0, &mut query) } != 0 {
            return None;
        }
        let mut counters = Vec::new();
        for path in paths {
            let text = wide(path);
            let mut counter = PDH_HCOUNTER::default();
            let status = unsafe { PdhAddEnglishCounterW(query, PCWSTR(text.as_ptr()), 0, &mut counter) };
            counters.push(if status == 0 { counter } else { PDH_HCOUNTER::default() });
        }
        unsafe { PdhCollectQueryData(query) };
        Some(Self { query, counters })
    }

    pub(crate) fn collect(&self) -> bool {
        unsafe { PdhCollectQueryData(self.query) == 0 }
    }

    /// (instance, value) pairs of counter `index`.
    pub(crate) fn values(&self, index: usize, format: PDH_FMT) -> Vec<(String, f64)> {
        let Some(&counter) = self.counters.get(index) else { return Vec::new() };
        if counter.is_invalid() {
            return Vec::new();
        }
        let (mut size, mut count) = (0u32, 0u32);
        let status = unsafe { PdhGetFormattedCounterArrayW(counter, format, &mut size, &mut count, None) };
        if status != PDH_MORE_DATA || size == 0 {
            return Vec::new();
        }
        let mut buffer = vec![0u64; (size as usize).div_ceil(8) + 1];
        let items = buffer.as_mut_ptr().cast::<PDH_FMT_COUNTERVALUE_ITEM_W>();
        if unsafe { PdhGetFormattedCounterArrayW(counter, format, &mut size, &mut count, Some(items)) } != 0 {
            return Vec::new();
        }
        let mut result = Vec::with_capacity(count as usize);
        for index in 0..count as usize {
            let item = unsafe { &*items.add(index) };
            let name = unsafe { from_pwstr(item.szName.0) };
            let value = if item.FmtValue.CStatus > 1 {
                0.0
            } else if format == PDH_FMT_LARGE {
                unsafe { item.FmtValue.Anonymous.largeValue as f64 }
            } else {
                unsafe { item.FmtValue.Anonymous.doubleValue }
            };
            result.push((name, if value.is_finite() { value } else { 0.0 }));
        }
        result
    }
}

impl Drop for Query {
    fn drop(&mut self) {
        unsafe { PdhCloseQuery(self.query) };
    }
}

pub struct Disks {
    query: Option<Query>,
}

impl Disks {
    pub fn new() -> Self {
        Self { query: None }
    }

    pub fn sample(&mut self, json: &mut Json) {
        if self.query.is_none() {
            self.query = Query::open(&[
                "\\PhysicalDisk(*)\\% Disk Time",
                "\\PhysicalDisk(*)\\Disk Read Bytes/sec",
                "\\PhysicalDisk(*)\\Disk Write Bytes/sec",
                "\\PhysicalDisk(*)\\Avg. Disk sec/Transfer",
            ]);
        }
        json.array("d");
        if let Some(query) = &self.query {
            if query.collect() {
                let format = PDH_FMT(PDH_FMT_DOUBLE.0 | PDH_FMT_NOCAP100.0);
                let active = query.values(0, format);
                let lookup = |index: usize| -> HashMap<String, f64> { query.values(index, format).into_iter().collect() };
                let (reads, writes, response) = (lookup(1), lookup(2), lookup(3));
                let mut disks: Vec<_> = active.into_iter().filter(|(name, _)| name != "_Total").collect();
                disks.sort_by_key(|(name, _)| name.to_lowercase());
                for (name, value) in disks {
                    json.begin_object();
                    json.str("i", &name);
                    json.str("l", name.split_once(' ').map_or(name.as_str(), |(_, label)| label));
                    json.num("a", value.clamp(0.0, 100.0));
                    json.num("r", reads.get(&name).copied().unwrap_or(0.0));
                    json.num("w", writes.get(&name).copied().unwrap_or(0.0));
                    json.num("ms", response.get(&name).copied().unwrap_or(0.0) * 1000.0);
                    json.end_object();
                }
            }
        }
        json.end_array();
    }
}

#[derive(Clone)]
pub struct Adapter {
    pub key: String,
    pub name: String,
    pub dedicated: u64,
}

/// Real graphics adapters (DXGI), so software and remote adapters do not show up as extra GPUs.
pub fn adapters() -> Vec<Adapter> {
    let mut list = Vec::new();
    let Ok(factory) = (unsafe { CreateDXGIFactory1::<IDXGIFactory1>() }) else { return list };
    let mut index = 0u32;
    while let Ok(adapter) = unsafe { factory.EnumAdapters1(index) } {
        index += 1;
        let adapter: IDXGIAdapter1 = adapter;
        let Ok(description) = (unsafe { adapter.GetDesc1() }) else { continue };
        // Vendor 0x1414 is Microsoft's own (Basic Render, remote display).
        if (description.Flags & DXGI_ADAPTER_FLAG_SOFTWARE.0 as u32) != 0 || description.VendorId == 0x1414 {
            continue;
        }
        list.push(Adapter {
            key: format!("0x{:08X}0x{:08X}", description.AdapterLuid.HighPart as u32, description.AdapterLuid.LowPart),
            name: crate::util::from_wide(&description.Description).trim().to_owned(),
            dedicated: description.DedicatedVideoMemory as u64,
        });
        if index > 64 {
            break;
        }
    }
    list
}

/// Neural processors (NPUs) Windows knows through DXCore; their load comes from the same GPU Engine counters.
pub fn npus() -> Vec<Adapter> {
    use windows::Win32::Graphics::DXCore::{DXCoreCreateAdapterFactory, DriverDescription, IDXCoreAdapter, IDXCoreAdapterFactory, IDXCoreAdapterList, InstanceLuid};
    const NPU: windows_core::GUID = windows_core::GUID::from_u128(0xd46140c4_add7_451b_9e56_06fe8c3b58ed);
    let mut list = Vec::new();
    let Ok(factory) = (unsafe { DXCoreCreateAdapterFactory::<IDXCoreAdapterFactory>() }) else { return list };
    let Ok(adapters) = (unsafe { factory.CreateAdapterList::<IDXCoreAdapterList>(&[NPU]) }) else { return list };
    for index in 0..unsafe { adapters.GetAdapterCount() }.min(16) {
        let Ok(adapter) = (unsafe { adapters.GetAdapter::<IDXCoreAdapter>(index) }) else { continue };
        let mut luid = [0u32; 2];
        if unsafe { adapter.GetProperty(InstanceLuid, 8, luid.as_mut_ptr().cast()) }.is_err() {
            continue;
        }
        let size = unsafe { adapter.GetPropertySize(DriverDescription) }.unwrap_or(0).min(1024);
        let mut name = vec![0u8; size.max(1)];
        let _ = unsafe { adapter.GetProperty(DriverDescription, name.len(), name.as_mut_ptr().cast()) };
        let end = name.iter().position(|&byte| byte == 0).unwrap_or(name.len());
        list.push(Adapter {
            key: format!("0x{:08X}0x{:08X}", luid[1], luid[0]),
            name: String::from_utf8_lossy(&name[..end]).trim().to_owned(),
            dedicated: 0,
        });
    }
    list
}

pub struct Gpu {
    query: Option<Query>,
    adapters: Option<Vec<Adapter>>,
    npus: Option<Vec<Adapter>>,
}

impl Gpu {
    pub fn new() -> Self {
        Self { query: None, adapters: None, npus: None }
    }

    pub fn adapters(&mut self) -> Vec<Adapter> {
        self.adapters.get_or_insert_with(adapters).clone()
    }

    pub fn write_adapters(&mut self, json: &mut Json) {
        json.array("a");
        for adapter in self.adapters() {
            json.begin_object();
            json.str("k", &adapter.key);
            json.str("n", &adapter.name);
            json.int("m", adapter.dedicated as i64);
            json.end_object();
        }
        json.end_array();
    }

    pub fn sample(&mut self, json: &mut Json) {
        if self.query.is_none() {
            self.query = Query::open(&["\\GPU Engine(*)\\Utilization Percentage", "\\GPU Adapter Memory(*)\\Dedicated Usage"]);
        }
        let mut by_process: HashMap<u32, f64> = HashMap::new();
        let mut engines: HashMap<(String, String), f64> = HashMap::new();
        let mut memory: Vec<(String, f64)> = Vec::new();
        if let Some(query) = &self.query {
            if query.collect() {
                for (instance, value) in query.values(0, PDH_FMT(PDH_FMT_DOUBLE.0 | PDH_FMT_NOCAP100.0)) {
                    // pid_1234_luid_0x00000000_0x0000F123_phys_0_eng_0_engtype_3D
                    let parts: Vec<&str> = instance.split('_').collect();
                    let find = |name: &str| parts.iter().position(|part| *part == name);
                    if let Some(pid) = find("pid").and_then(|at| parts.get(at + 1)).and_then(|text| text.parse::<u32>().ok()) {
                        *by_process.entry(pid).or_default() += value;
                    }
                    if let (Some(luid), Some(kind)) = (find("luid"), find("engtype")) {
                        if let (Some(high), Some(low)) = (parts.get(luid + 1), parts.get(luid + 2)) {
                            let key = (format!("{high}{low}").to_uppercase().replace("0X", "0x"), parts[kind + 1..].join("_"));
                            *engines.entry(key).or_default() += value;
                        }
                    }
                }
                memory = query.values(1, PDH_FMT_LARGE);
            }
        }
        let used = |key: &str| -> f64 {
            // key 0xHHHHHHHH0xLLLLLLLL -> luid_0xHHHHHHHH_0xLLLLLLLL
            let part = if key.len() > 10 { format!("luid_{}_{}", &key[..10], &key[10..]).to_lowercase() } else { key.to_lowercase() };
            memory.iter().filter(|(name, _)| name.to_lowercase().contains(&part)).map(|(_, value)| *value).fold(0.0, f64::max)
        };
        let summarize = |luid: &str| -> (f64, f64) {
            let mine = engines.iter().filter(|((key, _), _)| key.eq_ignore_ascii_case(luid));
            let mut utilization = 0f64;
            let mut three_d = 0f64;
            for ((_, kind), value) in mine {
                utilization = utilization.max(*value);
                if kind.to_lowercase().starts_with("3d") {
                    three_d = three_d.max(*value);
                }
            }
            (utilization.clamp(0.0, 100.0), three_d.clamp(0.0, 100.0))
        };
        json.array("g");
        let real = self.adapters();
        if !real.is_empty() {
            // One entry per physical graphics card, even while it is idle.
            for card in &real {
                let (utilization, three_d) = summarize(&card.key);
                json.begin_object();
                json.str("id", &card.key);
                json.num("u", utilization);
                json.num("e3", three_d);
                json.num("m", used(&card.key));
                json.str("n", &card.name);
                json.int("tm", card.dedicated as i64);
                json.end_object();
            }
        } else {
            let mut luids: Vec<String> = engines.keys().map(|(luid, _)| luid.clone()).collect();
            luids.sort();
            luids.dedup();
            let mut rows: Vec<(String, f64, f64)> = luids.into_iter().map(|luid| {
                let (u, e) = summarize(&luid);
                (luid, u, e)
            }).collect();
            rows.sort_by(|a, b| b.1.total_cmp(&a.1));
            for (luid, utilization, three_d) in rows {
                json.begin_object();
                json.str("id", &luid);
                json.num("u", utilization);
                json.num("e3", three_d);
                json.num("m", used(&luid));
                json.end_object();
            }
        }
        json.end_array();
        json.array("npu");
        for npu in self.npus.get_or_insert_with(npus).clone() {
            let (utilization, _) = summarize(&npu.key);
            json.begin_object();
            json.str("id", &npu.key);
            json.str("n", &npu.name);
            json.num("u", utilization);
            json.end_object();
        }
        json.end_array();
        json.array("gp");
        for (pid, value) in by_process {
            json.begin_array();
            json.item_num(pid as f64);
            json.item_num(value.clamp(0.0, 100.0));
            json.end_array();
        }
        json.end_array();
    }
}
