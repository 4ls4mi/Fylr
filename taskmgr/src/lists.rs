//! Services, sessions (users) and startup apps.

use crate::util::{expand_environment, from_pwstr, from_wide, version_string, wide, Json};
use windows::Win32::Foundation::ERROR_MORE_DATA;
use windows::Win32::System::Registry::{
    RegCloseKey, RegEnumValueW, RegGetValueW, RegOpenKeyExW, HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ,
    REG_ROUTINE_FLAGS, REG_VALUE_TYPE, RRF_NOEXPAND, RRF_RT_ANY,
};
use windows::Win32::System::RemoteDesktop::{
    WTSDomainName, WTSEnumerateSessionsW, WTSFreeMemory, WTSQuerySessionInformationW, WTSUserName, WTS_CURRENT_SERVER_HANDLE,
    WTS_INFO_CLASS, WTS_SESSION_INFOW,
};
use windows::Win32::System::Services::{
    CloseServiceHandle, ControlService, EnumServicesStatusExW, OpenSCManagerW, OpenServiceW, StartServiceW,
    ENUM_SERVICE_STATUS_PROCESSW, SC_ENUM_PROCESS_INFO, SC_MANAGER_CONNECT, SC_MANAGER_ENUMERATE_SERVICE,
    SERVICE_CONTROL_STOP, SERVICE_START, SERVICE_STATE_ALL, SERVICE_STATUS, SERVICE_STOP, SERVICE_WIN32,
};
use windows::Win32::UI::Shell::{FOLDERID_CommonStartup, FOLDERID_Startup, SHGetKnownFolderPath, SHLoadIndirectString, KF_FLAG_DEFAULT};
use windows_core::PCWSTR;

/// A registry value as bytes, or None.
fn registry_value(root: HKEY, key: &str, name: &str, flags: REG_ROUTINE_FLAGS) -> Option<(REG_VALUE_TYPE, Vec<u8>)> {
    let (key, name) = (wide(key), wide(name));
    let mut kind = REG_VALUE_TYPE::default();
    let mut size = 0u32;
    let flags = REG_ROUTINE_FLAGS(RRF_RT_ANY.0 | flags.0);
    let status = unsafe { RegGetValueW(root, PCWSTR(key.as_ptr()), PCWSTR(name.as_ptr()), flags, Some(&mut kind), None, Some(&mut size)) };
    if status.is_err() || size == 0 || size > 1 << 20 {
        return None;
    }
    let mut data = vec![0u8; size as usize + 2];
    let mut size = data.len() as u32;
    let status = unsafe {
        RegGetValueW(root, PCWSTR(key.as_ptr()), PCWSTR(name.as_ptr()), flags, Some(&mut kind), Some(data.as_mut_ptr().cast()), Some(&mut size))
    };
    if status.is_err() {
        return None;
    }
    data.truncate(size as usize);
    Some((kind, data))
}

fn text_of(data: &[u8]) -> String {
    let units: Vec<u16> = data.chunks_exact(2).map(|pair| u16::from_le_bytes([pair[0], pair[1]])).collect();
    from_wide(&units)
}

fn dword_of(data: &[u8]) -> Option<u32> {
    (data.len() >= 4).then(|| u32::from_le_bytes([data[0], data[1], data[2], data[3]]))
}

fn indirect(value: &str) -> String {
    if !value.starts_with('@') {
        return value.to_owned();
    }
    let source = wide(&expand_environment(value));
    let mut buffer = vec![0u16; 1024];
    match unsafe { SHLoadIndirectString(PCWSTR(source.as_ptr()), &mut buffer, None) } {
        Ok(()) => from_wide(&buffer),
        Err(_) => String::new(),
    }
}

pub fn services(json: &mut Json) {
    json.array("sv");
    let Ok(manager) = (unsafe { OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_ENUMERATE_SERVICE) }) else {
        json.end_array();
        return;
    };
    let mut needed = 0u32;
    let mut returned = 0u32;
    let mut resume = 0u32;
    let _ = unsafe {
        EnumServicesStatusExW(manager, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_STATE_ALL, None, &mut needed, &mut returned, Some(&mut resume), PCWSTR::null())
    };
    let mut rows: Vec<(String, String, u32, u32)> = Vec::new();
    if needed > 0 {
        let mut buffer = vec![0u64; (needed as usize + 8192) / 8];
        let bytes = unsafe { std::slice::from_raw_parts_mut(buffer.as_mut_ptr().cast::<u8>(), buffer.len() * 8) };
        resume = 0;
        if unsafe {
            EnumServicesStatusExW(manager, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_STATE_ALL, Some(bytes), &mut needed, &mut returned, Some(&mut resume), PCWSTR::null())
        }
        .is_ok()
        {
            let entries = buffer.as_ptr().cast::<ENUM_SERVICE_STATUS_PROCESSW>();
            for index in 0..returned as usize {
                let entry = unsafe { &*entries.add(index) };
                let name = unsafe { from_pwstr(entry.lpServiceName.0) };
                let display = unsafe { from_pwstr(entry.lpDisplayName.0) };
                rows.push((name, display, entry.ServiceStatusProcess.dwCurrentState.0, entry.ServiceStatusProcess.dwProcessId));
            }
        }
    }
    let _ = unsafe { CloseServiceHandle(manager) };
    rows.sort_by_key(|row| row.1.to_lowercase());
    for (name, display, state, pid) in rows {
        let key = format!("SYSTEM\\CurrentControlSet\\Services\\{name}");
        let value = |field: &str| registry_value(HKEY_LOCAL_MACHINE, &key, field, RRF_NOEXPAND);
        let description = value("Description").map(|(_, data)| indirect(&text_of(&data))).unwrap_or_default();
        let image = value("ImagePath").map(|(_, data)| text_of(&data));
        let start = value("Start").and_then(|(_, data)| dword_of(&data)).unwrap_or(3);
        let delayed = value("DelayedAutostart").and_then(|(_, data)| dword_of(&data)) == Some(1);
        json.begin_object();
        json.str("n", &name);
        json.str("d", if display.is_empty() { &name } else { &display });
        json.str("s", match state { 4 => "Running", 1 => "Stopped", 2 => "Starting", 3 => "Stopping", 7 => "Paused", _ => "Pending" });
        json.str("t", match start { 2 if delayed => "Automatic (delayed)", 2 => "Automatic", 3 => "Manual", 4 => "Disabled", _ => "Boot or system" });
        json.int("pid", pid as i64);
        json.str("desc", &description);
        json.opt_str("img", image.as_deref());
        json.end_object();
    }
    json.end_array();
}

/// The account each running service process runs as, from the service configuration (readable without elevation).
pub fn service_accounts() -> std::collections::HashMap<u32, String> {
    let mut found = std::collections::HashMap::new();
    let Ok(manager) = (unsafe { OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_ENUMERATE_SERVICE) }) else { return found };
    let (mut needed, mut returned, mut resume) = (0u32, 0u32, 0u32);
    let _ = unsafe {
        EnumServicesStatusExW(manager, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, windows::Win32::System::Services::SERVICE_ACTIVE, None, &mut needed, &mut returned, Some(&mut resume), PCWSTR::null())
    };
    if needed > 0 {
        let mut buffer = vec![0u64; (needed as usize + 8192) / 8];
        let bytes = unsafe { std::slice::from_raw_parts_mut(buffer.as_mut_ptr().cast::<u8>(), buffer.len() * 8) };
        resume = 0;
        if unsafe {
            EnumServicesStatusExW(manager, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, windows::Win32::System::Services::SERVICE_ACTIVE, Some(bytes), &mut needed, &mut returned, Some(&mut resume), PCWSTR::null())
        }
        .is_ok()
        {
            let entries = buffer.as_ptr().cast::<ENUM_SERVICE_STATUS_PROCESSW>();
            for index in 0..returned as usize {
                let entry = unsafe { &*entries.add(index) };
                let pid = entry.ServiceStatusProcess.dwProcessId;
                if pid == 0 || found.contains_key(&pid) {
                    continue;
                }
                let name = unsafe { from_pwstr(entry.lpServiceName.0) };
                let key = format!("SYSTEM\\CurrentControlSet\\Services\\{name}");
                if let Some((_, data)) = registry_value(HKEY_LOCAL_MACHINE, &key, "ObjectName", RRF_NOEXPAND) {
                    let account = text_of(&data);
                    let account = match account.to_lowercase().as_str() {
                        "localsystem" => "NT AUTHORITY\\SYSTEM".to_owned(),
                        "nt authority\\localservice" => "NT AUTHORITY\\LOCAL SERVICE".to_owned(),
                        "nt authority\\networkservice" => "NT AUTHORITY\\NETWORK SERVICE".to_owned(),
                        _ => account,
                    };
                    if !account.is_empty() {
                        found.insert(pid, account);
                    }
                }
            }
        }
    }
    let _ = unsafe { CloseServiceHandle(manager) };
    found
}

/// Starts (`start` true) or stops a service. 0 on success, otherwise the Windows error code (5 = needs elevation).
pub fn control_service(name: &str, start: bool) -> i32 {
    let code = |error: windows_core::Error| (error.code().0 & 0xFFFF) as i32;
    let manager = match unsafe { OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_CONNECT) } {
        Ok(manager) => manager,
        Err(error) => return code(error),
    };
    let text = wide(name);
    let result = match unsafe { OpenServiceW(manager, PCWSTR(text.as_ptr()), if start { SERVICE_START } else { SERVICE_STOP }) } {
        Ok(service) => {
            let result = if start {
                unsafe { StartServiceW(service, None) }.map_or_else(code, |_| 0)
            } else {
                let mut status = SERVICE_STATUS::default();
                unsafe { ControlService(service, SERVICE_CONTROL_STOP, &mut status) }.map_or_else(code, |_| 0)
            };
            let _ = unsafe { CloseServiceHandle(service) };
            result
        }
        Err(error) => code(error),
    };
    let _ = unsafe { CloseServiceHandle(manager) };
    result
}

pub fn sessions(json: &mut Json) {
    json.array("u");
    let mut list: *mut WTS_SESSION_INFOW = std::ptr::null_mut();
    let mut count = 0u32;
    if unsafe { WTSEnumerateSessionsW(Some(WTS_CURRENT_SERVER_HANDLE), 0, 1, &mut list, &mut count) }.is_ok() && !list.is_null() {
        let query = |id: u32, class: WTS_INFO_CLASS| -> String {
            let mut buffer = windows_core::PWSTR::null();
            let mut bytes = 0u32;
            if unsafe { WTSQuerySessionInformationW(Some(WTS_CURRENT_SERVER_HANDLE), id, class, &mut buffer, &mut bytes) }.is_err() {
                return String::new();
            }
            let text = unsafe { from_pwstr(buffer.0) };
            unsafe { WTSFreeMemory(buffer.0.cast()) };
            text
        };
        for index in 0..count as usize {
            let session = unsafe { &*list.add(index) };
            let id = session.SessionId;
            let user = query(id, WTSUserName);
            if user.is_empty() {
                continue;
            }
            let domain = query(id, WTSDomainName);
            json.begin_object();
            json.int("id", id as i64);
            json.str("u", &if domain.is_empty() { user } else { format!("{domain}\\{user}") });
            json.str("s", match session.State.0 { 0 => "Active", 1 => "Connected", 4 => "Disconnected", 5 => "Shadowing", 7 => "Idle", 8 => "Listening", _ => "Other" });
            json.str("w", &unsafe { from_pwstr(session.pWinStationName.0) });
            json.end_object();
        }
        unsafe { WTSFreeMemory(list.cast()) };
    }
    json.end_array();
}

const RUN_KEY: &str = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
const RUN_WOW: &str = "SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Run";
const APPROVED_ROOT: &str = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved";

fn approved(root: HKEY, area: &str, name: &str) -> bool {
    match registry_value(root, &format!("{APPROVED_ROOT}\\{area}"), name, REG_ROUTINE_FLAGS(0)) {
        Some((_, data)) if !data.is_empty() => data[0] & 1 == 0,
        _ => true,
    }
}

/// The program a startup command runs, if it exists.
pub fn executable_of(command: &str) -> Option<String> {
    let command = expand_environment(command.trim());
    let path = if let Some(rest) = command.strip_prefix('"') {
        rest.split('"').next().unwrap_or(rest).to_owned()
    } else {
        match command.to_lowercase().find(".exe") {
            Some(at) if at > 0 => command[..at + 4].to_owned(),
            _ => command.clone(),
        }
    };
    std::path::Path::new(&path).is_file().then_some(path)
}

struct Startup {
    name: String,
    command: String,
    location: &'static str,
    publisher: String,
    enabled: bool,
    kind: &'static str,
    hive: &'static str,
    approval_key: &'static str,
    approval_name: String,
    file: Option<String>,
}

fn registry_values(root: HKEY, path: &str) -> Vec<(String, String)> {
    let mut values = Vec::new();
    let mut key = HKEY::default();
    let text = wide(path);
    if unsafe { RegOpenKeyExW(root, PCWSTR(text.as_ptr()), None, KEY_READ, &mut key) }.is_err() {
        return values;
    }
    for index in 0..4096u32 {
        let mut name = vec![0u16; 16384];
        let mut name_length = name.len() as u32;
        let mut data = vec![0u8; 8192];
        let mut data_length = data.len() as u32;
        let mut kind = 0u32;
        let status = unsafe {
            RegEnumValueW(key, index, Some(windows_core::PWSTR(name.as_mut_ptr())), &mut name_length, None, Some(&mut kind), Some(data.as_mut_ptr()), Some(&mut data_length))
        };
        if status == ERROR_MORE_DATA {
            continue;
        }
        if status.is_err() {
            break;
        }
        // REG_SZ (1) or REG_EXPAND_SZ (2), kept unexpanded like the registry stores them.
        if kind == 1 || kind == 2 {
            values.push((String::from_utf16_lossy(&name[..name_length as usize]), text_of(&data[..data_length as usize])));
        }
    }
    let _ = unsafe { RegCloseKey(key) };
    values
}

fn known_folder(id: &windows_core::GUID) -> Option<String> {
    let path = unsafe { SHGetKnownFolderPath(id, KF_FLAG_DEFAULT, None) }.ok()?;
    let text = unsafe { from_pwstr(path.0) };
    unsafe { windows::Win32::System::Com::CoTaskMemFree(Some(path.0.cast())) };
    Some(text)
}

pub fn startup(json: &mut Json) {
    let mut items: Vec<Startup> = Vec::new();
    let registry = |items: &mut Vec<Startup>, root: HKEY, hive: &'static str, path: &str, area: &'static str, location: &'static str| {
        for (name, command) in registry_values(root, path) {
            if command.is_empty() {
                continue;
            }
            let file = executable_of(&command);
            items.push(Startup {
                enabled: approved(root, area, &name),
                publisher: file.as_deref().and_then(|file| version_string(file, "CompanyName")).unwrap_or_default(),
                approval_name: name.clone(),
                name,
                command,
                location,
                kind: "Registry",
                hive,
                approval_key: area,
                file,
            });
        }
    };
    registry(&mut items, HKEY_CURRENT_USER, "HKCU", RUN_KEY, "Run", "Registry · current user");
    registry(&mut items, HKEY_LOCAL_MACHINE, "HKLM", RUN_KEY, "Run", "Registry · all users");
    registry(&mut items, HKEY_LOCAL_MACHINE, "HKLM", RUN_WOW, "Run32", "Registry · all users (32-bit)");
    for (folder, root, hive, location) in [
        (known_folder(&FOLDERID_Startup), HKEY_CURRENT_USER, "HKCU", "Startup folder · current user"),
        (known_folder(&FOLDERID_CommonStartup), HKEY_LOCAL_MACHINE, "HKLM", "Startup folder · all users"),
    ] {
        let Some(folder) = folder else { continue };
        let Ok(entries) = std::fs::read_dir(&folder) else { continue };
        for entry in entries.flatten() {
            let path = entry.path();
            if !path.is_file() {
                continue;
            }
            let file_name = entry.file_name().to_string_lossy().into_owned();
            if file_name.eq_ignore_ascii_case("desktop.ini") {
                continue;
            }
            let full = path.to_string_lossy().into_owned();
            items.push(Startup {
                name: path.file_stem().map(|stem| stem.to_string_lossy().into_owned()).unwrap_or_else(|| file_name.clone()),
                command: full.clone(),
                location,
                publisher: String::new(),
                enabled: approved(root, "StartupFolder", &file_name),
                kind: "Folder",
                hive,
                approval_key: "StartupFolder",
                approval_name: file_name,
                file: Some(full),
            });
        }
    }
    store_startup_tasks(&mut items);
    items.sort_by_key(|item| item.name.to_lowercase());
    json.array("st");
    for item in items {
        json.begin_object();
        json.str("n", &item.name);
        json.str("c", &item.command);
        json.str("l", item.location);
        json.str("p", &item.publisher);
        json.bool("e", item.enabled);
        json.str("k", item.kind);
        json.str("h", item.hive);
        json.str("ak", item.approval_key);
        json.str("an", &item.approval_name);
        json.opt_str("f", item.file.as_deref());
        json.end_object();
    }
    json.end_array();
}

/// 0 signs the session off, 1 disconnects it.
pub fn session_action(id: u32, action: u32) -> bool {
    use windows::Win32::System::RemoteDesktop::{WTSDisconnectSession, WTSLogoffSession};
    unsafe {
        if action == 0 {
            WTSLogoffSession(Some(WTS_CURRENT_SERVER_HANDLE), id, false).is_ok()
        } else {
            WTSDisconnectSession(Some(WTS_CURRENT_SERVER_HANDLE), id, false).is_ok()
        }
    }
}

const AE_DEBUG: &str = "SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\AeDebug";

/// The just-in-time debugger Windows has registered (AeDebug), if any.
pub fn debugger() -> Option<String> {
    registry_value(HKEY_LOCAL_MACHINE, AE_DEBUG, "Debugger", REG_ROUTINE_FLAGS(0)).map(|(_, data)| text_of(&data)).filter(|text| !text.trim().is_empty())
}

/// Attaches the registered debugger to `pid`, the way Windows' own Task Manager does ("Debug").
/// 0 started, 2 no debugger registered, otherwise the Windows error.
pub fn debug(pid: u32) -> i32 {
    use windows::Win32::System::Threading::{CreateProcessW, PROCESS_INFORMATION, STARTUPINFOW, PROCESS_CREATION_FLAGS};
    let Some(template) = debugger() else { return 2 };
    // The template uses printf-style placeholders: the first %ld is the process id, the second the event handle.
    let mut command = String::new();
    let mut numbers = 0;
    let mut rest = template.as_str();
    while let Some(at) = rest.find('%') {
        command.push_str(&rest[..at]);
        let tail = &rest[at..];
        let (token, value) = if tail.starts_with("%ld") {
            numbers += 1;
            ("%ld", if numbers == 1 { pid.to_string() } else { "0".into() })
        } else if tail.starts_with("%d") {
            numbers += 1;
            ("%d", if numbers == 1 { pid.to_string() } else { "0".into() })
        } else if tail.starts_with("%p") {
            ("%p", "0".into())
        } else {
            ("%", "%".into())
        };
        command.push_str(&value);
        rest = &tail[token.len()..];
    }
    command.push_str(rest);
    let mut line = wide(&expand_environment(&command));
    let startup = STARTUPINFOW { cb: std::mem::size_of::<STARTUPINFOW>() as u32, ..Default::default() };
    let mut info = PROCESS_INFORMATION::default();
    match unsafe { CreateProcessW(PCWSTR::null(), Some(windows_core::PWSTR(line.as_mut_ptr())), None, None, false, PROCESS_CREATION_FLAGS(0), None, PCWSTR::null(), &startup, &mut info) } {
        Ok(()) => {
            unsafe {
                let _ = windows::Win32::Foundation::CloseHandle(info.hThread);
                let _ = windows::Win32::Foundation::CloseHandle(info.hProcess);
            }
            0
        }
        Err(error) => (error.code().0 & 0xFFFF) as i32,
    }
}

/// A REG_SZ value under HKLM, or None.
pub fn registry_text(key: &str, name: &str) -> Option<String> {
    registry_value(HKEY_LOCAL_MACHINE, key, name, RRF_NOEXPAND).map(|(_, data)| text_of(&data)).filter(|text| !text.is_empty())
}

/// A service's program (ImagePath), unexpanded.
pub fn service_image(name: &str) -> Option<String> {
    registry_text(&format!("SYSTEM\\CurrentControlSet\\Services\\{name}"), "ImagePath")
}

fn with_service(name: &str, access: u32, work: impl FnOnce(windows::Win32::System::Services::SC_HANDLE) -> windows_core::Result<()>) -> i32 {
    let code = |error: windows_core::Error| (error.code().0 & 0xFFFF) as i32;
    let manager = match unsafe { OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_CONNECT) } {
        Ok(manager) => manager,
        Err(error) => return code(error),
    };
    let text = wide(name);
    let result = match unsafe { OpenServiceW(manager, PCWSTR(text.as_ptr()), access) } {
        Ok(service) => {
            let result = work(service).map_or_else(code, |_| 0);
            let _ = unsafe { CloseServiceHandle(service) };
            result
        }
        Err(error) => code(error),
    };
    let _ = unsafe { CloseServiceHandle(manager) };
    result
}

/// Deletes a service (it is removed once it stops). 0, or the Windows error.
pub fn delete_service(name: &str) -> i32 {
    const DELETE: u32 = 0x10000;
    with_service(name, DELETE, |service| unsafe { windows::Win32::System::Services::DeleteService(service) })
}

/// Sets a service's startup type: auto, delayed-auto, demand or disabled. 0, or the Windows error.
pub fn set_service_startup(name: &str, mode: &str) -> i32 {
    use windows::Win32::System::Services::{
        ChangeServiceConfig2W, ChangeServiceConfigW, ENUM_SERVICE_TYPE, SERVICE_AUTO_START, SERVICE_CHANGE_CONFIG, SERVICE_CONFIG_DELAYED_AUTO_START_INFO,
        SERVICE_DELAYED_AUTO_START_INFO, SERVICE_DEMAND_START, SERVICE_DISABLED, SERVICE_ERROR, SERVICE_NO_CHANGE,
    };
    let start = match mode {
        "auto" | "delayed-auto" => SERVICE_AUTO_START,
        "demand" => SERVICE_DEMAND_START,
        "disabled" => SERVICE_DISABLED,
        _ => return 87,
    };
    with_service(name, SERVICE_CHANGE_CONFIG, |service| unsafe {
        ChangeServiceConfigW(service, ENUM_SERVICE_TYPE(SERVICE_NO_CHANGE), start, SERVICE_ERROR(SERVICE_NO_CHANGE), PCWSTR::null(), PCWSTR::null(), None, PCWSTR::null(), PCWSTR::null(), PCWSTR::null(), PCWSTR::null())?;
        if mode == "auto" || mode == "delayed-auto" {
            let info = SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart: (mode == "delayed-auto").into() };
            ChangeServiceConfig2W(service, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, Some((&info as *const SERVICE_DELAYED_AUTO_START_INFO).cast()))?;
        }
        Ok(())
    })
}

/// Registers and starts the background service, recording who may use it. 0, or the Windows error.
pub fn install_service(name: &str, display: &str, command: &str, parameters: &str, user: &str, folder: &str) -> i32 {
    use windows::Win32::System::Registry::{RegCreateKeyExW, RegSetValueExW, KEY_WRITE, REG_OPTION_NON_VOLATILE, REG_SZ};
    use windows::Win32::System::Services::{CreateServiceW, SC_MANAGER_CREATE_SERVICE, SERVICE_ALL_ACCESS, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL, SERVICE_WIN32_OWN_PROCESS};
    let code = |error: windows_core::Error| (error.code().0 & 0xFFFF) as i32;
    let manager = match unsafe { OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_CREATE_SERVICE) } {
        Ok(manager) => manager,
        Err(error) => return code(error),
    };
    let (name_w, display_w, command_w) = (wide(name), wide(display), wide(command));
    let service = unsafe {
        CreateServiceW(manager, PCWSTR(name_w.as_ptr()), PCWSTR(display_w.as_ptr()), SERVICE_ALL_ACCESS, SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START,
            SERVICE_ERROR_NORMAL, PCWSTR(command_w.as_ptr()), PCWSTR::null(), None, PCWSTR::null(), PCWSTR::null(), PCWSTR::null())
    };
    let service = match service {
        Ok(service) => service,
        Err(error) => {
            let _ = unsafe { CloseServiceHandle(manager) };
            return code(error);
        }
    };
    let mut key = HKEY::default();
    let path = wide(parameters);
    let mut result = 0;
    if unsafe { RegCreateKeyExW(HKEY_LOCAL_MACHINE, PCWSTR(path.as_ptr()), None, PCWSTR::null(), REG_OPTION_NON_VOLATILE, KEY_WRITE, None, &mut key, None) }.is_ok() {
        for (value, text) in [("AllowedUser", user), ("ClientFolder", folder)] {
            let (value_w, data) = (wide(value), wide(text));
            let bytes = unsafe { std::slice::from_raw_parts(data.as_ptr().cast::<u8>(), data.len() * 2) };
            if unsafe { RegSetValueExW(key, PCWSTR(value_w.as_ptr()), None, REG_SZ, Some(bytes)) }.is_err() {
                result = 5;
            }
        }
        let _ = unsafe { RegCloseKey(key) };
    } else {
        result = 5;
    }
    if result == 0 {
        result = unsafe { StartServiceW(service, None) }.map_or_else(code, |_| 0);
    }
    let _ = unsafe { CloseServiceHandle(service) };
    let _ = unsafe { CloseServiceHandle(manager) };
    result
}

/// Stops and deletes the background service. 0 (also when it was not installed), or the Windows error.
pub fn remove_service(name: &str) -> i32 {
    const DELETE: u32 = 0x10000;
    let result = with_service(name, SERVICE_STOP | DELETE, |service| unsafe {
        let mut status = SERVICE_STATUS::default();
        let _ = ControlService(service, SERVICE_CONTROL_STOP, &mut status);
        windows::Win32::System::Services::DeleteService(service)
    });
    if result == 1060 { 0 } else { result } // ERROR_SERVICE_DOES_NOT_EXIST
}

const STORE_TASKS: &str = "Software\\Classes\\Local Settings\\Software\\Microsoft\\Windows\\CurrentVersion\\AppModel\\SystemAppData";

fn subkeys(root: HKEY, path: &str) -> Vec<String> {
    use windows::Win32::System::Registry::RegEnumKeyExW;
    let mut names = Vec::new();
    let mut key = HKEY::default();
    let text = wide(path);
    if unsafe { RegOpenKeyExW(root, PCWSTR(text.as_ptr()), None, KEY_READ, &mut key) }.is_err() {
        return names;
    }
    for index in 0..4096u32 {
        let mut name = vec![0u16; 512];
        let mut length = name.len() as u32;
        if unsafe { RegEnumKeyExW(key, index, Some(windows_core::PWSTR(name.as_mut_ptr())), &mut length, None, None, None, None) }.is_err() {
            break;
        }
        names.push(String::from_utf16_lossy(&name[..length as usize]));
    }
    let _ = unsafe { RegCloseKey(key) };
    names
}

/// Store (MSIX) apps' startup tasks: Windows keeps each task's state under the user's SystemAppData key
/// (0 disabled, 1 disabled by you, 2 enabled, 3 disabled by policy, 4 enabled by policy).
fn store_startup_tasks(items: &mut Vec<Startup>) {
    for family in subkeys(HKEY_CURRENT_USER, STORE_TASKS) {
        let family_path = format!("{STORE_TASKS}\\{family}");
        for task in subkeys(HKEY_CURRENT_USER, &family_path) {
            let task_path = format!("{family_path}\\{task}");
            let Some(state) = registry_value(HKEY_CURRENT_USER, &task_path, "State", REG_ROUTINE_FLAGS(0)).and_then(|(_, data)| dword_of(&data)) else { continue };
            let label = crate::icons::family_app_name(&family).unwrap_or_else(|| family.split('_').next().unwrap_or(&family).to_owned());
            items.push(Startup {
                name: label,
                command: format!("{family}!{task}"),
                location: "Store app",
                publisher: String::new(),
                enabled: state == 2 || state == 4,
                kind: "Store app",
                hive: "HKCU",
                approval_key: "StoreTask",
                approval_name: format!("{family}\\{task}"),
                file: None,
            });
        }
    }
}

/// Turns a Store app's startup task on (2) or off (1, "disabled by you"). `task` is "Family\\TaskId". 0 or the error.
pub fn set_store_startup(task: &str, enabled: bool) -> i32 {
    use windows::Win32::System::Registry::{RegSetKeyValueW, REG_DWORD};
    if task.contains("..") || task.matches('\\').count() != 1 || task.contains('/') {
        return 87;
    }
    let path = wide(&format!("{STORE_TASKS}\\{task}"));
    let name = wide("State");
    let value: u32 = if enabled { 2 } else { 1 };
    let current = registry_value(HKEY_CURRENT_USER, &format!("{STORE_TASKS}\\{task}"), "State", REG_ROUTINE_FLAGS(0)).and_then(|(_, data)| dword_of(&data));
    if matches!(current, Some(3) | Some(4)) || current.is_none() {
        return 5; // set by policy, or no such task
    }
    unsafe { RegSetKeyValueW(HKEY_CURRENT_USER, PCWSTR(path.as_ptr()), PCWSTR(name.as_ptr()), REG_DWORD.0, Some((&value as *const u32).cast()), 4) }.0 as i32
}

const PACKAGE_REPOSITORY: &str = "Software\\Classes\\Local Settings\\Software\\Microsoft\\Windows\\CurrentVersion\\AppModel\\Repository\\Packages";

/// The install folder of the user's package `name`…`publisher` (newest version first found).
pub fn package_root_folder(name: &str, publisher: &str) -> Option<String> {
    subkeys(HKEY_CURRENT_USER, PACKAGE_REPOSITORY)
        .into_iter()
        .filter(|full| full.starts_with(&format!("{name}_")) && full.ends_with(&format!("_{publisher}")) && !full.contains("_neutral_"))
        .chain(std::iter::once(String::new()))
        .find_map(|full| {
            if full.is_empty() {
                return None;
            }
            registry_value(HKEY_CURRENT_USER, &format!("{PACKAGE_REPOSITORY}\\{full}"), "PackageRootFolder", REG_ROUTINE_FLAGS(0)).map(|(_, data)| text_of(&data))
        })
}
