//! Disk health without a driver: NVMe SMART / Health log (log page 2) through IOCTL_STORAGE_QUERY_PROPERTY, ATA
//! SMART attributes through SMART_RCV_DRIVE_DATA (needs administrator rights, so the background service reads it),
//! and the drive temperature property as the minimum. Each drive is \\.\PhysicalDriveN, matching the "N ..." disk
//! instance names of the Performance page.

use crate::util::{wide, Json, Owned};
use windows::Win32::Storage::FileSystem::{CreateFileW, FILE_SHARE_READ, FILE_SHARE_WRITE, OPEN_EXISTING};
use windows::Win32::System::IO::DeviceIoControl;
use windows_core::PCWSTR;

const IOCTL_STORAGE_QUERY_PROPERTY: u32 = 0x002D1400;
const SMART_RCV_DRIVE_DATA: u32 = 0x0007C088;
const GENERIC_READ: u32 = 0x8000_0000;
const GENERIC_WRITE: u32 = 0x4000_0000;

#[derive(Default)]
pub struct Health {
    pub number: u32,
    pub model: String,
    pub bus: &'static str,
    pub ssd: Option<bool>,
    pub temperature: Option<i32>,
    pub used_percent: Option<u32>,
    pub spare_percent: Option<u32>,
    pub power_on_hours: Option<u64>,
    pub power_cycles: Option<u64>,
    pub unsafe_shutdowns: Option<u64>,
    pub media_errors: Option<u64>,
    pub reallocated: Option<u64>,
    pub pending: Option<u64>,
    pub bytes_read: Option<u64>,
    pub bytes_written: Option<u64>,
    pub critical_warning: Option<u8>,
    pub source: &'static str,
}

impl Health {
    /// Good, Warning or Bad from what the drive reports.
    pub fn status(&self) -> &'static str {
        if self.critical_warning.is_some_and(|flags| flags & 0x0D != 0) || self.spare_percent.is_some_and(|spare| spare < 10) {
            return "Bad";
        }
        if self.critical_warning.is_some_and(|flags| flags != 0)
            || self.used_percent.is_some_and(|used| used >= 90)
            || self.media_errors.is_some_and(|errors| errors > 0)
            || self.reallocated.is_some_and(|count| count > 0)
            || self.pending.is_some_and(|count| count > 0)
        {
            return "Warning";
        }
        if self.source == "temperature" || self.source.is_empty() { "Unknown" } else { "Good" }
    }

    fn write(&self, json: &mut Json) {
        json.begin_object();
        json.int("n", self.number as i64);
        json.str("model", &self.model);
        json.str("bus", self.bus);
        if let Some(ssd) = self.ssd {
            json.str("kind", if ssd { "SSD" } else { "HDD" });
        }
        let mut int = |key: &str, value: Option<u64>| {
            if let Some(value) = value {
                json.int(key, value.min(i64::MAX as u64) as i64);
            }
        };
        int("t", self.temperature.map(|t| t.max(0) as u64));
        int("used", self.used_percent.map(u64::from));
        int("spare", self.spare_percent.map(u64::from));
        int("hours", self.power_on_hours);
        int("cycles", self.power_cycles);
        int("unsafe", self.unsafe_shutdowns);
        int("media", self.media_errors);
        int("realloc", self.reallocated);
        int("pending", self.pending);
        int("read", self.bytes_read);
        int("written", self.bytes_written);
        json.str("health", self.status());
        json.str("src", self.source);
        json.end_object();
    }
}

fn open(number: u32, access: u32) -> Option<Owned> {
    let path = wide(&format!("\\\\.\\PhysicalDrive{number}"));
    let handle = unsafe { CreateFileW(PCWSTR(path.as_ptr()), access, FILE_SHARE_READ | FILE_SHARE_WRITE, None, OPEN_EXISTING, Default::default(), None) }.ok()?;
    Owned::new(handle)
}

fn control(device: &Owned, code: u32, input: &[u8], output: &mut [u8]) -> Option<usize> {
    let mut returned = 0u32;
    unsafe {
        DeviceIoControl(device.0, code, Some(input.as_ptr().cast()), input.len() as u32, Some(output.as_mut_ptr().cast()), output.len() as u32, Some(&mut returned), None)
    }
    .ok()?;
    Some(returned as usize)
}

fn u32_at(bytes: &[u8], at: usize) -> u32 {
    bytes.get(at..at + 4).map_or(0, |b| u32::from_le_bytes([b[0], b[1], b[2], b[3]]))
}

fn u64_at(bytes: &[u8], at: usize) -> u64 {
    bytes.get(at..at + 8).map_or(0, |b| u64::from_le_bytes([b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7]]))
}

fn text_at(bytes: &[u8], offset: u32) -> String {
    let start = offset as usize;
    if start == 0 || start >= bytes.len() {
        return String::new();
    }
    let end = bytes[start..].iter().position(|&b| b == 0).map_or(bytes.len(), |p| start + p);
    String::from_utf8_lossy(&bytes[start..end]).trim().to_owned()
}

fn property(device: &Owned, id: u32, output: &mut [u8]) -> Option<usize> {
    let mut query = [0u8; 12];
    query[0..4].copy_from_slice(&id.to_le_bytes());
    control(device, IOCTL_STORAGE_QUERY_PROPERTY, &query, output)
}

/// What the drive reports about itself; `admin` also tries ATA SMART (administrator rights needed).
pub fn read(number: u32, admin: bool) -> Option<Health> {
    let device = open(number, 0)?;
    let mut health = Health { number, ..Default::default() };
    let mut descriptor = vec![0u8; 1024];
    if property(&device, 0, &mut descriptor).is_some() {
        let vendor = text_at(&descriptor, u32_at(&descriptor, 12));
        let product = text_at(&descriptor, u32_at(&descriptor, 16));
        health.model = if vendor.is_empty() || product.starts_with(&vendor) { product } else { format!("{vendor} {product}") };
        health.bus = match u32_at(&descriptor, 28) {
            17 => "NVMe",
            11 => "SATA",
            7 => "USB",
            3 | 8 => "ATA",
            10 => "SAS",
            1 | 2 => "SCSI",
            15 => "Virtual",
            _ => "Other",
        };
    }
    // StorageDeviceSeekPenaltyProperty (7): no seek penalty means a solid-state drive.
    let mut seek = [0u8; 12];
    if property(&device, 7, &mut seek).is_some() {
        health.ssd = Some(seek[8] == 0);
    }
    // StorageDeviceTemperatureProperty (52).
    let mut temperature = vec![0u8; 512];
    if property(&device, 52, &mut temperature).is_some() && u16::from_le_bytes([temperature[12], temperature[13]]) > 0 {
        let celsius = i16::from_le_bytes([temperature[26], temperature[27]]) as i32;
        if (-40..150).contains(&celsius) {
            health.temperature = Some(celsius);
            health.source = "temperature";
        }
    }
    if health.bus == "NVMe" && read_nvme(&device, &mut health) {
        health.source = "NVMe health log";
    } else if admin && health.bus != "NVMe" {
        if let Some(writable) = open(number, GENERIC_READ | GENERIC_WRITE) {
            if read_ata(&writable, &mut health) {
                health.source = "SMART";
            }
        }
    }
    Some(health)
}

fn read_nvme(device: &Owned, health: &mut Health) -> bool {
    // STORAGE_PROPERTY_QUERY header (8) + STORAGE_PROTOCOL_SPECIFIC_DATA (40) + the 512-byte log.
    let mut buffer = vec![0u8; 8 + 40 + 512];
    buffer[0..4].copy_from_slice(&50u32.to_le_bytes()); // StorageDeviceProtocolSpecificProperty
    let fields: [u32; 6] = [3, 2, 2, 0, 40, 512]; // NVMe, log page, log 2 (SMART / Health), sub 0, data offset, length
    for (index, value) in fields.iter().enumerate() {
        buffer[8 + index * 4..12 + index * 4].copy_from_slice(&value.to_le_bytes());
    }
    let input = buffer.clone();
    if control(device, IOCTL_STORAGE_QUERY_PROPERTY, &input, &mut buffer).is_none() {
        return false;
    }
    // STORAGE_PROTOCOL_DATA_DESCRIPTOR: Version, Size, then the protocol data whose offset is relative to it.
    let offset = 8 + u32_at(&buffer, 8 + 16) as usize;
    let Some(log) = buffer.get(offset..offset + 512) else { return false };
    let kelvin = u16::from_le_bytes([log[1], log[2]]) as i32;
    health.critical_warning = Some(log[0]);
    if kelvin > 200 {
        health.temperature = Some(kelvin - 273);
    }
    health.spare_percent = Some(log[3] as u32);
    health.used_percent = Some(log[5] as u32);
    // Data units are thousands of 512-byte blocks.
    health.bytes_read = Some(u64_at(log, 32).saturating_mul(512_000));
    health.bytes_written = Some(u64_at(log, 48).saturating_mul(512_000));
    health.power_cycles = Some(u64_at(log, 112));
    health.power_on_hours = Some(u64_at(log, 128));
    health.unsafe_shutdowns = Some(u64_at(log, 144));
    health.media_errors = Some(u64_at(log, 160));
    true
}

fn read_ata(device: &Owned, health: &mut Health) -> bool {
    // SENDCMDINPARAMS (packed): buffer size, IDE registers (READ ATTRIBUTES), drive number, reserved.
    let mut input = vec![0u8; 33];
    input[0..4].copy_from_slice(&512u32.to_le_bytes());
    input[4..12].copy_from_slice(&[0xD0, 1, 1, 0x4F, 0xC2, 0xA0, 0xB0, 0]);
    let mut output = vec![0u8; 16 + 512];
    if control(device, SMART_RCV_DRIVE_DATA, &input, &mut output).is_none() {
        return false;
    }
    let data = &output[16..];
    let mut found = false;
    for index in 0..30 {
        let at = 2 + index * 12;
        let id = data[at];
        if id == 0 {
            continue;
        }
        found = true;
        let current = data[at + 3] as u32;
        let raw = u64::from_le_bytes([data[at + 5], data[at + 6], data[at + 7], data[at + 8], data[at + 9], data[at + 10], 0, 0]);
        match id {
            5 => health.reallocated = Some(raw),
            9 => health.power_on_hours = Some(raw & 0xFFFF_FFFF),
            12 => health.power_cycles = Some(raw),
            190 | 194 => {
                let celsius = (raw & 0xFF) as i32;
                if (1..120).contains(&celsius) {
                    health.temperature = Some(celsius);
                }
            }
            197 => health.pending = Some(raw),
            198 => health.media_errors = Some(raw),
            // SSD life left (231) or media wearout indicator (233/177): the normalised value counts down from 100.
            231 | 233 | 177 if current <= 100 => health.used_percent = Some(100 - current),
            241 => health.bytes_written = Some(raw.saturating_mul(512)),
            242 => health.bytes_read = Some(raw.saturating_mul(512)),
            _ => {}
        }
    }
    found
}

pub fn write_all(json: &mut Json, admin: bool) {
    json.array("dh");
    let mut misses = 0;
    for number in 0..32u32 {
        match read(number, admin) {
            Some(health) => {
                misses = 0;
                health.write(json);
            }
            None => {
                misses += 1;
                if misses > 4 {
                    break;
                }
            }
        }
    }
    json.end_array();
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn health_status_follows_the_drive() {
        let mut health = Health { source: "NVMe health log", critical_warning: Some(0), used_percent: Some(3), spare_percent: Some(100), media_errors: Some(0), ..Default::default() };
        assert_eq!(health.status(), "Good");
        health.used_percent = Some(95);
        assert_eq!(health.status(), "Warning");
        health.critical_warning = Some(0x04);
        assert_eq!(health.status(), "Bad");
        let only_temperature = Health { source: "temperature", temperature: Some(40), ..Default::default() };
        assert_eq!(only_temperature.status(), "Unknown");
    }
}
