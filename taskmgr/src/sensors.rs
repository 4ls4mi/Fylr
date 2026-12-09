//! Sensors Windows exposes without a kernel driver: ACPI thermal zones (performance counters), NVIDIA GPUs through
//! NVML (only the copy the NVIDIA driver installs in System32 is loaded), and batteries through the battery IOCTLs.
//! Per-core CPU temperatures and fan or voltage readings of the motherboard need a driver and stay unavailable.

use crate::counters::Query;
use crate::util::{wide, Json, Owned};
use std::sync::OnceLock;
use windows::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryExW, LOAD_LIBRARY_SEARCH_SYSTEM32};
use windows::Win32::System::Performance::PDH_FMT_DOUBLE;
use windows_core::{PCSTR, PCWSTR};

pub struct Sensors {
    zones: Option<Query>,
}

type NvmlInit = unsafe extern "C" fn() -> i32;
type NvmlCount = unsafe extern "C" fn(*mut u32) -> i32;
type NvmlHandle = unsafe extern "C" fn(u32, *mut *mut core::ffi::c_void) -> i32;
type NvmlRead = unsafe extern "C" fn(*mut core::ffi::c_void, *mut u32) -> i32;
type NvmlReadKind = unsafe extern "C" fn(*mut core::ffi::c_void, u32, *mut u32) -> i32;
type NvmlName = unsafe extern "C" fn(*mut core::ffi::c_void, *mut u8, u32) -> i32;

struct Nvml {
    count: NvmlCount,
    handle: NvmlHandle,
    temperature: NvmlReadKind,
    power: NvmlRead,
    fan: NvmlRead,
    clock: NvmlReadKind,
    name: NvmlName,
}

unsafe impl Send for Nvml {}
unsafe impl Sync for Nvml {}

fn nvml() -> Option<&'static Nvml> {
    static LIBRARY: OnceLock<Option<Nvml>> = OnceLock::new();
    LIBRARY
        .get_or_init(|| unsafe {
            let name = wide("nvml.dll");
            let module = LoadLibraryExW(PCWSTR(name.as_ptr()), None, LOAD_LIBRARY_SEARCH_SYSTEM32).ok()?;
            let find = |symbol: &[u8]| GetProcAddress(module, PCSTR(symbol.as_ptr()));
            let init: NvmlInit = std::mem::transmute(find(b"nvmlInit_v2\0")?);
            if init() != 0 {
                return None;
            }
            Some(Nvml {
                count: std::mem::transmute(find(b"nvmlDeviceGetCount_v2\0")?),
                handle: std::mem::transmute(find(b"nvmlDeviceGetHandleByIndex_v2\0")?),
                temperature: std::mem::transmute(find(b"nvmlDeviceGetTemperature\0")?),
                power: std::mem::transmute(find(b"nvmlDeviceGetPowerUsage\0")?),
                fan: std::mem::transmute(find(b"nvmlDeviceGetFanSpeed\0")?),
                clock: std::mem::transmute(find(b"nvmlDeviceGetClockInfo\0")?),
                name: std::mem::transmute(find(b"nvmlDeviceGetName\0")?),
            })
        })
        .as_ref()
}

impl Sensors {
    pub fn new() -> Self {
        Self { zones: None }
    }

    pub fn sample(&mut self, json: &mut Json) {
        if self.zones.is_none() {
            self.zones = Query::open(&["\\Thermal Zone Information(*)\\High Precision Temperature", "\\Thermal Zone Information(*)\\Temperature"]);
        }
        json.array("zones");
        if let Some(zones) = &self.zones {
            if zones.collect() {
                let precise = zones.values(0, PDH_FMT_DOUBLE);
                let rough = zones.values(1, PDH_FMT_DOUBLE);
                let readings = if precise.iter().any(|(_, value)| *value > 0.0) {
                    precise.into_iter().map(|(name, tenths)| (name, tenths / 10.0)).collect::<Vec<_>>()
                } else {
                    rough
                };
                for (name, kelvin) in readings {
                    let celsius = kelvin - 273.15;
                    if (-30.0..150.0).contains(&celsius) && kelvin > 0.0 {
                        json.begin_object();
                        json.str("n", name.trim_start_matches("\\_TZ.").trim_start_matches("_TZ."));
                        json.num("c", celsius);
                        json.end_object();
                    }
                }
            }
        }
        json.end_array();

        json.array("nv");
        if let Some(library) = nvml() {
            let mut count = 0u32;
            if unsafe { (library.count)(&mut count) } == 0 {
                for index in 0..count.min(8) {
                    let mut device = std::ptr::null_mut();
                    if unsafe { (library.handle)(index, &mut device) } != 0 {
                        continue;
                    }
                    let mut name = [0u8; 96];
                    let _ = unsafe { (library.name)(device, name.as_mut_ptr(), name.len() as u32) };
                    let end = name.iter().position(|&b| b == 0).unwrap_or(name.len());
                    let (mut celsius, mut milliwatts, mut fan, mut clock) = (0u32, 0u32, 0u32, 0u32);
                    json.begin_object();
                    json.str("n", &String::from_utf8_lossy(&name[..end]));
                    if unsafe { (library.temperature)(device, 0, &mut celsius) } == 0 {
                        json.int("c", celsius as i64);
                    }
                    if unsafe { (library.power)(device, &mut milliwatts) } == 0 {
                        json.num("w", milliwatts as f64 / 1000.0);
                    }
                    if unsafe { (library.fan)(device, &mut fan) } == 0 {
                        json.int("fan", fan as i64);
                    }
                    if unsafe { (library.clock)(device, 0, &mut clock) } == 0 {
                        json.int("mhz", clock as i64);
                    }
                    json.end_object();
                }
            }
        }
        json.end_array();
        batteries(json);
    }
}

/// Every battery's design and full-charge capacity (wear), cycle count and present charge/discharge rate.
fn batteries(json: &mut Json) {
    use windows::Win32::Devices::DeviceAndDriverInstallation::{
        SetupDiDestroyDeviceInfoList, SetupDiEnumDeviceInterfaces, SetupDiGetClassDevsW, SetupDiGetDeviceInterfaceDetailW, DIGCF_DEVICEINTERFACE, DIGCF_PRESENT,
        SP_DEVICE_INTERFACE_DATA, SP_DEVICE_INTERFACE_DETAIL_DATA_W,
    };
    use windows::Win32::Storage::FileSystem::{CreateFileW, FILE_SHARE_READ, FILE_SHARE_WRITE, OPEN_EXISTING};
    use windows::Win32::System::IO::DeviceIoControl;
    const BATTERY: windows_core::GUID = windows_core::GUID::from_u128(0x72631e54_78a4_11d0_bcf7_00aa00b7b32a);
    const QUERY_TAG: u32 = 0x0029_4040;
    const QUERY_INFORMATION: u32 = 0x0029_4044;
    const QUERY_STATUS: u32 = 0x0029_404C;
    json.array("bat");
    let Ok(set) = (unsafe { SetupDiGetClassDevsW(Some(&BATTERY), PCWSTR::null(), None, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE) }) else {
        json.end_array();
        return;
    };
    for index in 0..8u32 {
        let mut interface = SP_DEVICE_INTERFACE_DATA { cbSize: std::mem::size_of::<SP_DEVICE_INTERFACE_DATA>() as u32, ..Default::default() };
        if unsafe { SetupDiEnumDeviceInterfaces(set, None, &BATTERY, index, &mut interface) }.is_err() {
            break;
        }
        let mut detail = vec![0u64; 128];
        let pointer = detail.as_mut_ptr().cast::<SP_DEVICE_INTERFACE_DETAIL_DATA_W>();
        unsafe { (*pointer).cbSize = std::mem::size_of::<SP_DEVICE_INTERFACE_DETAIL_DATA_W>() as u32 };
        if unsafe { SetupDiGetDeviceInterfaceDetailW(set, &interface, Some(pointer), (detail.len() * 8) as u32, None, None) }.is_err() {
            continue;
        }
        let path = unsafe { std::ptr::addr_of!((*pointer).DevicePath) } as *const u16;
        let Ok(handle) = (unsafe { CreateFileW(PCWSTR(path), 0x8000_0000 | 0x4000_0000, FILE_SHARE_READ | FILE_SHARE_WRITE, None, OPEN_EXISTING, Default::default(), None) }) else { continue };
        let Some(device) = Owned::new(handle) else { continue };
        let call = |code: u32, input: &[u8], output: &mut [u8]| -> bool {
            let mut returned = 0u32;
            unsafe { DeviceIoControl(device.0, code, Some(input.as_ptr().cast()), input.len() as u32, Some(output.as_mut_ptr().cast()), output.len() as u32, Some(&mut returned), None) }.is_ok()
        };
        let mut tag = [0u8; 4];
        if !call(QUERY_TAG, &0u32.to_le_bytes(), &mut tag) || tag == [0; 4] {
            continue;
        }
        // BATTERY_QUERY_INFORMATION { tag, level = BatteryInformation (0), at rate }
        let mut query = [0u8; 12];
        query[0..4].copy_from_slice(&tag);
        let mut info = [0u8; 32];
        let le = |bytes: &[u8], at: usize| u32::from_le_bytes([bytes[at], bytes[at + 1], bytes[at + 2], bytes[at + 3]]);
        json.begin_object();
        if call(QUERY_INFORMATION, &query, &mut info) {
            // BATTERY_INFORMATION: Capabilities, Technology + reserved, Chemistry[4], Designed, FullCharged, alerts, bias, cycles
            let (designed, full, cycles) = (le(&info, 12), le(&info, 16), le(&info, 28));
            json.int("design", designed as i64);
            json.int("full", full as i64);
            json.int("cycles", cycles as i64);
            if designed > 0 && full > 0 {
                json.num("health", (full as f64 / designed as f64 * 100.0).min(100.0));
            }
        }
        // BATTERY_WAIT_STATUS { tag, timeout, power state, low, high } -> BATTERY_STATUS { state, capacity, voltage, rate }
        let mut wait = [0u8; 20];
        wait[0..4].copy_from_slice(&tag);
        let mut status = [0u8; 16];
        if call(QUERY_STATUS, &wait, &mut status) {
            json.int("mwh", le(&status, 4) as i64);
            json.int("mv", le(&status, 8) as i64);
            let rate = le(&status, 12) as i32;
            if rate != i32::MIN {
                json.int("rate", rate as i64);
            }
        }
        json.end_object();
    }
    unsafe { let _ = SetupDiDestroyDeviceInfoList(set); }
    json.end_array();
}
