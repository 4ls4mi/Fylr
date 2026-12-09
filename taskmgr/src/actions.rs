//! What the Task Manager asks Windows to do to a process or window. Every change that targets a process checks its
//! creation time first, so a PID reused by a new process is never touched by mistake.

use crate::util::{wide, Owned};
use windows::Win32::Foundation::{GetLastError, HANDLE, HWND, LPARAM, WAIT_OBJECT_0, WPARAM};
use windows::Win32::Storage::FileSystem::{CreateFileW, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, FILE_GENERIC_READ, FILE_GENERIC_WRITE, FILE_SHARE_NONE};
use windows::Win32::System::Diagnostics::Debug::{MiniDumpWithFullMemory, MiniDumpWriteDump};
use windows::Win32::System::Threading::{
    GetProcessAffinityMask, GetProcessTimes, OpenProcess, SetPriorityClass, SetProcessAffinityMask, SetProcessInformation,
    TerminateProcess, WaitForSingleObject, ProcessMemoryPriority, ProcessPowerThrottling, MEMORY_PRIORITY,
    MEMORY_PRIORITY_INFORMATION, PROCESS_ACCESS_RIGHTS, PROCESS_CREATION_FLAGS, PROCESS_POWER_THROTTLING_STATE,
    PROCESS_QUERY_INFORMATION, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SET_INFORMATION, PROCESS_SUSPEND_RESUME,
    PROCESS_SYNCHRONIZE, PROCESS_TERMINATE, PROCESS_VM_READ,
};
use windows::Win32::UI::WindowsAndMessaging::{
    GetAncestor, GetCursorPos, GetWindowThreadProcessId, PostMessageW, SetForegroundWindow, ShowWindowAsync, WindowFromPoint,
    GA_ROOT, SW_MAXIMIZE, SW_MINIMIZE, SW_RESTORE, WM_CLOSE,
};
use windows_core::PCWSTR;

windows_link::link!("ntdll.dll" "system" fn NtSuspendProcess(process: HANDLE) -> i32);
windows_link::link!("ntdll.dll" "system" fn NtResumeProcess(process: HANDLE) -> i32);

pub const CHANGED: i32 = 0;
pub const EXITED: i32 = 1;
pub const DENIED: i32 = 2;

/// Opens `pid` for `access`, confirms it is still the process born at `created` (0 skips the check, for callers that
/// only know a PID) and runs `change`.
fn change_current(pid: u32, created: i64, access: PROCESS_ACCESS_RIGHTS, change: impl FnOnce(HANDLE) -> bool) -> i32 {
    if pid <= 4 {
        return DENIED;
    }
    let handle = match unsafe { OpenProcess(access | PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE, false, pid) } {
        Ok(handle) => handle,
        Err(_) => return if unsafe { GetLastError() }.0 == 87 { EXITED } else { DENIED },
    };
    let Some(handle) = Owned::new(handle) else { return DENIED };
    if created != 0 {
        let (mut creation, mut exit, mut kernel, mut user) = Default::default();
        if unsafe { GetProcessTimes(handle.0, &mut creation, &mut exit, &mut kernel, &mut user) }.is_err() {
            return DENIED;
        }
        let actual = ((creation.dwHighDateTime as i64) << 32) | creation.dwLowDateTime as i64;
        if actual != created {
            return EXITED;
        }
    }
    if unsafe { WaitForSingleObject(handle.0, 0) } == WAIT_OBJECT_0 {
        return EXITED;
    }
    if change(handle.0) { CHANGED } else { DENIED }
}

pub fn end(pid: u32, created: i64) -> i32 {
    change_current(pid, created, PROCESS_TERMINATE, |handle| unsafe { TerminateProcess(handle, 1) }.is_ok())
}

/// Ends `pid` and every process descended from it (children first). Returns DENIED if any could not be ended.
pub fn end_tree(pid: u32, created: i64) -> i32 {
    let mut buffer = crate::util::Aligned::new(1024 * 1024);
    let rows = crate::procs::parents(&mut buffer);
    let mut order = Vec::new();
    let mut stack = vec![(pid, created)];
    while let Some((current, born)) = stack.pop() {
        order.push((current, born));
        // A child is born after its parent; older "children" are PID-reuse leftovers.
        for &(child, parent, child_born) in &rows {
            if parent == current && child != current && child_born >= born && !order.iter().any(|(seen, _)| *seen == child) {
                stack.push((child, child_born));
            }
        }
    }
    let mut result = CHANGED;
    for (target, born) in order.into_iter().rev() {
        let status = end(target, born);
        if target == pid && status != CHANGED {
            result = status;
        } else if status == DENIED {
            result = DENIED;
        }
    }
    result
}

pub fn priority_class(name: u32) -> PROCESS_CREATION_FLAGS {
    // 0 low, 1 below normal, 2 normal, 3 above normal, 4 high, 5 realtime
    PROCESS_CREATION_FLAGS(match name {
        0 => 0x40,
        1 => 0x4000,
        3 => 0x8000,
        4 => 0x80,
        5 => 0x100,
        _ => 0x20,
    })
}

pub fn set_priority(pid: u32, created: i64, level: u32) -> i32 {
    change_current(pid, created, PROCESS_SET_INFORMATION, |handle| unsafe { SetPriorityClass(handle, priority_class(level)) }.is_ok())
}

/// Efficiency mode: lowest priority and EcoQoS, the way Windows' own Task Manager does it.
pub fn set_efficiency(pid: u32, created: i64, on: bool, change_priority: bool) -> i32 {
    change_current(pid, created, PROCESS_SET_INFORMATION, |handle| {
        let state = PROCESS_POWER_THROTTLING_STATE { Version: 1, ControlMask: 1, StateMask: on as u32 };
        let throttled = unsafe {
            SetProcessInformation(
                handle,
                ProcessPowerThrottling,
                (&state as *const PROCESS_POWER_THROTTLING_STATE).cast(),
                std::mem::size_of::<PROCESS_POWER_THROTTLING_STATE>() as u32,
            )
        }
        .is_ok();
        let priority = change_priority && unsafe { SetPriorityClass(handle, priority_class(if on { 0 } else { 2 })) }.is_ok();
        throttled || priority
    })
}

pub fn set_memory_priority(pid: u32, created: i64, priority: u32) -> i32 {
    if !(1..=5).contains(&priority) {
        return DENIED;
    }
    change_current(pid, created, PROCESS_SET_INFORMATION, |handle| {
        let info = MEMORY_PRIORITY_INFORMATION { MemoryPriority: MEMORY_PRIORITY(priority) };
        unsafe {
            SetProcessInformation(
                handle,
                ProcessMemoryPriority,
                (&info as *const MEMORY_PRIORITY_INFORMATION).cast(),
                std::mem::size_of::<MEMORY_PRIORITY_INFORMATION>() as u32,
            )
        }
        .is_ok()
    })
}

pub fn suspend(pid: u32, created: i64, on: bool) -> i32 {
    if on && pid == std::process::id() {
        return DENIED;
    }
    change_current(pid, created, PROCESS_SUSPEND_RESUME, |handle| unsafe {
        (if on { NtSuspendProcess(handle) } else { NtResumeProcess(handle) }) >= 0
    })
}

pub fn affinity(pid: u32, process: &mut u64, system: &mut u64) -> bool {
    let Ok(handle) = (unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }) else { return false };
    let Some(handle) = Owned::new(handle) else { return false };
    let (mut mine, mut all) = (0usize, 0usize);
    let ok = unsafe { GetProcessAffinityMask(handle.0, &mut mine, &mut all) }.is_ok();
    *process = mine as u64;
    *system = all as u64;
    ok
}

pub fn set_affinity(pid: u32, created: i64, mask: u64) -> i32 {
    change_current(pid, created, PROCESS_SET_INFORMATION, |handle| unsafe { SetProcessAffinityMask(handle, mask as usize) }.is_ok())
}

pub fn dump(pid: u32, path: &str) -> bool {
    let Ok(handle) = (unsafe { OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid) }) else { return false };
    let Some(handle) = Owned::new(handle) else { return false };
    let file_name = wide(path);
    let Ok(file) = (unsafe {
        CreateFileW(
            PCWSTR(file_name.as_ptr()),
            (FILE_GENERIC_READ | FILE_GENERIC_WRITE).0,
            FILE_SHARE_NONE,
            None,
            CREATE_ALWAYS,
            FILE_ATTRIBUTE_NORMAL,
            None,
        )
    }) else {
        return false;
    };
    let Some(file) = Owned::new(file) else { return false };
    unsafe { MiniDumpWriteDump(handle.0, pid, file.0, MiniDumpWithFullMemory, None, None, None) }.is_ok()
}

/// 0 activate, 1 restore, 2 minimize, 3 maximize, 4 close.
pub fn window(pid: u32, created: i64, window: isize, action: u32) -> i32 {
    if window == 0 {
        return DENIED;
    }
    let window = HWND(window as *mut core::ffi::c_void);
    change_current(pid, created, PROCESS_ACCESS_RIGHTS(0), |_| unsafe {
        let mut owner = 0u32;
        if GetWindowThreadProcessId(window, Some(&mut owner)) == 0 || owner != pid {
            return false;
        }
        match action {
            0 => {
                let _ = ShowWindowAsync(window, SW_RESTORE);
                SetForegroundWindow(window).as_bool()
            }
            1 => ShowWindowAsync(window, SW_RESTORE).as_bool(),
            2 => ShowWindowAsync(window, SW_MINIMIZE).as_bool(),
            3 => ShowWindowAsync(window, SW_MAXIMIZE).as_bool(),
            4 => PostMessageW(Some(window), WM_CLOSE, WPARAM(0), LPARAM(0)).is_ok(),
            _ => false,
        }
    })
}

pub fn window_at_cursor() -> u32 {
    let mut point = Default::default();
    if unsafe { GetCursorPos(&mut point) }.is_err() {
        return 0;
    }
    let window = unsafe { WindowFromPoint(point) };
    if window.0.is_null() {
        return 0;
    }
    let top = unsafe { GetAncestor(window, GA_ROOT) };
    let mut pid = 0u32;
    unsafe { GetWindowThreadProcessId(if top.0.is_null() { window } else { top }, Some(&mut pid)) };
    pid
}

windows_link::link!("ntdll.dll" "system" fn NtQueryInformationProcess(process: HANDLE, class: u32, information: *mut core::ffi::c_void, length: u32, returned: *mut u32) -> i32);
windows_link::link!("ntdll.dll" "system" fn NtSetInformationProcess(process: HANDLE, class: u32, information: *const core::ffi::c_void, length: u32) -> i32);

const PROCESS_IO_PRIORITY: u32 = 33;
const PROCESS_COMMAND_LINE: u32 = 60;

/// I/O priority: 0 very low, 1 low, 2 normal, 3 high.
pub fn io_priority(process: HANDLE) -> Option<u32> {
    let mut value = 0u32;
    let status = unsafe { NtQueryInformationProcess(process, PROCESS_IO_PRIORITY, (&mut value as *mut u32).cast(), 4, std::ptr::null_mut()) };
    (status >= 0).then_some(value)
}

/// Very low, low or normal (high needs a privilege Windows reserves for itself).
pub fn set_io_priority(pid: u32, created: i64, level: u32) -> i32 {
    if level > 2 {
        return DENIED;
    }
    change_current(pid, created, PROCESS_SET_INFORMATION, |handle| unsafe {
        NtSetInformationProcess(handle, PROCESS_IO_PRIORITY, (&level as *const u32).cast(), 4) >= 0
    })
}

/// What the details pane reads on demand: command line and architecture.
pub fn details(pid: u32, json: &mut crate::util::Json) {
    json.begin_object();
    if let Ok(handle) = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) } {
        if let Some(handle) = Owned::new(handle) {
            let mut needed = 0u32;
            unsafe { NtQueryInformationProcess(handle.0, PROCESS_COMMAND_LINE, std::ptr::null_mut(), 0, &mut needed) };
            if needed > 0 && needed < 1 << 20 {
                let mut buffer = crate::util::Aligned::new(needed as usize);
                if unsafe { NtQueryInformationProcess(handle.0, PROCESS_COMMAND_LINE, buffer.ptr().cast(), needed, &mut needed) } >= 0 {
                    // UNICODE_STRING { Length, MaximumLength, Buffer }
                    let bytes = buffer.bytes();
                    let length = crate::util::read::<u16>(bytes, 0) as usize / 2;
                    let pointer = crate::util::read::<usize>(bytes, 8) as *const u16;
                    if !pointer.is_null() && length > 0 {
                        let text = String::from_utf16_lossy(unsafe { std::slice::from_raw_parts(pointer, length) });
                        json.str("cmd", &text);
                    }
                }
            }
            let (mut process, mut native) = (Default::default(), Default::default());
            if unsafe { windows::Win32::System::Threading::IsWow64Process2(handle.0, &mut process, Some(&mut native)) }.is_ok() {
                let machine = if process.0 == 0 { native.0 } else { process.0 };
                json.str("arch", match machine { 0x8664 => "x64", 0xAA64 => "ARM64", 0x14c => "x86", 0x1c4 => "ARM", _ => "" });
            }
        }
    }
    json.end_object();
}

pub fn shell_pid() -> u32 {
    let shell = unsafe { windows::Win32::UI::WindowsAndMessaging::GetShellWindow() };
    let mut pid = 0u32;
    if !shell.0.is_null() {
        unsafe { GetWindowThreadProcessId(shell, Some(&mut pid)) };
    }
    pid
}

/// Restarts Windows Explorer (the desktop shell): ends the shell process and starts it again if Windows does not.
pub fn restart_explorer() -> i32 {
    use windows::Win32::UI::WindowsAndMessaging::GetShellWindow;
    let pid = shell_pid();
    if pid != 0 {
        let ended = change_current(pid, 0, PROCESS_TERMINATE, |handle| unsafe { TerminateProcess(handle, 1) }.is_ok());
        if ended == DENIED {
            return DENIED;
        }
    }
    // Windows restarts the shell by itself (AutoRestartShell); start it ourselves if it has not come back.
    for _ in 0..30 {
        std::thread::sleep(std::time::Duration::from_millis(100));
        if !unsafe { GetShellWindow() }.0.is_null() {
            return CHANGED;
        }
    }
    let explorer = wide(&format!("{}\\explorer.exe", crate::util::expand_environment("%SystemRoot%")));
    let started = unsafe {
        windows::Win32::UI::Shell::ShellExecuteW(None, PCWSTR::null(), PCWSTR(explorer.as_ptr()), PCWSTR::null(), PCWSTR::null(), windows::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL)
    };
    if started.0 as isize > 32 { CHANGED } else { DENIED }
}

/// Starts `command` as the signed-in user without administrator rights, even when Fylr itself runs elevated: the
/// desktop shell becomes the new process's parent, so it inherits the shell's standard token.
/// 0 started, otherwise the Windows error.
pub fn run_unelevated(command: &str) -> i32 {
    use windows::Win32::System::Threading::{
        CreateProcessW, DeleteProcThreadAttributeList, InitializeProcThreadAttributeList, UpdateProcThreadAttribute,
        EXTENDED_STARTUPINFO_PRESENT, LPPROC_THREAD_ATTRIBUTE_LIST, PROCESS_CREATE_PROCESS, PROCESS_INFORMATION,
        PROC_THREAD_ATTRIBUTE_PARENT_PROCESS, STARTUPINFOEXW,
    };
    let code = |error: windows_core::Error| (error.code().0 & 0xFFFF) as i32;
    let shell = shell_pid();
    if shell == 0 {
        return 1168; // ERROR_NOT_FOUND
    }
    let parent = match unsafe { OpenProcess(PROCESS_CREATE_PROCESS, false, shell) } {
        Ok(handle) => handle,
        Err(error) => return code(error),
    };
    let Some(parent) = Owned::new(parent) else { return 6 };
    let mut size = 0usize;
    let _ = unsafe { InitializeProcThreadAttributeList(None, 1, None, &mut size) };
    let mut storage = vec![0u8; size.max(64)];
    let list = LPPROC_THREAD_ATTRIBUTE_LIST(storage.as_mut_ptr().cast());
    if let Err(error) = unsafe { InitializeProcThreadAttributeList(Some(list), 1, None, &mut size) } {
        return code(error);
    }
    let parent_handle = parent.0;
    let result = (|| unsafe {
        UpdateProcThreadAttribute(
            list,
            0,
            PROC_THREAD_ATTRIBUTE_PARENT_PROCESS as usize,
            Some((&parent_handle as *const HANDLE).cast()),
            std::mem::size_of::<HANDLE>(),
            None,
            None,
        )?;
        let mut startup = STARTUPINFOEXW::default();
        startup.StartupInfo.cb = std::mem::size_of::<STARTUPINFOEXW>() as u32;
        startup.lpAttributeList = list;
        let mut line = wide(command);
        let mut info = PROCESS_INFORMATION::default();
        CreateProcessW(PCWSTR::null(), Some(windows_core::PWSTR(line.as_mut_ptr())), None, None, false, EXTENDED_STARTUPINFO_PRESENT, None, PCWSTR::null(), &startup.StartupInfo, &mut info)?;
        let _ = windows::Win32::Foundation::CloseHandle(info.hThread);
        let _ = windows::Win32::Foundation::CloseHandle(info.hProcess);
        Ok::<(), windows_core::Error>(())
    })();
    unsafe { DeleteProcThreadAttributeList(list) };
    result.map_or_else(code, |_| 0)
}

/// 1 when Fylr runs with an elevated (administrator) token.
pub fn elevated() -> bool {
    use windows::Win32::Security::{GetTokenInformation, TokenElevation, TOKEN_ELEVATION, TOKEN_QUERY};
    use windows::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};
    let mut token = HANDLE::default();
    if unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) }.is_err() {
        return false;
    }
    let Some(token) = Owned::new(token) else { return false };
    let mut elevation = TOKEN_ELEVATION::default();
    let mut length = 0u32;
    unsafe { GetTokenInformation(token.0, TokenElevation, Some((&mut elevation as *mut TOKEN_ELEVATION).cast()), 4, &mut length) }.is_ok()
        && elevation.TokenIsElevated != 0
}

/// Restart Explorer from the background service (session 0, where there is no shell window): ends the oldest
/// Explorer of the active console session (the shell) and, if Windows does not bring it back, starts it as that user.
pub fn restart_explorer_for_user() -> i32 {
    use windows::Win32::System::RemoteDesktop::{WTSGetActiveConsoleSessionId, WTSQueryUserToken};
    use windows::Win32::System::Threading::{CreateProcessAsUserW, PROCESS_CREATION_FLAGS, PROCESS_INFORMATION, STARTUPINFOW};
    let session = unsafe { WTSGetActiveConsoleSessionId() };
    if session == u32::MAX {
        return 1168;
    }
    let mut buffer = crate::util::Aligned::new(1024 * 1024);
    let shell = crate::procs::named(&mut buffer, "explorer.exe").into_iter().filter(|row| row.1 == session).min_by_key(|row| row.2);
    if let Some((pid, _, created)) = shell {
        if end(pid, created) == DENIED {
            return DENIED;
        }
    }
    for _ in 0..30 {
        std::thread::sleep(std::time::Duration::from_millis(100));
        if crate::procs::named(&mut buffer, "explorer.exe").iter().any(|row| row.1 == session) {
            return CHANGED;
        }
    }
    let mut token = HANDLE::default();
    if unsafe { WTSQueryUserToken(session, &mut token) }.is_err() {
        return DENIED;
    }
    let Some(token) = Owned::new(token) else { return DENIED };
    let mut line = wide(&format!("{}\\explorer.exe", crate::util::expand_environment("%SystemRoot%")));
    let mut desktop = wide("winsta0\\default");
    let startup = STARTUPINFOW { cb: std::mem::size_of::<STARTUPINFOW>() as u32, lpDesktop: windows_core::PWSTR(desktop.as_mut_ptr()), ..Default::default() };
    let mut info = PROCESS_INFORMATION::default();
    match unsafe { CreateProcessAsUserW(Some(token.0), PCWSTR::null(), Some(windows_core::PWSTR(line.as_mut_ptr())), None, None, false, PROCESS_CREATION_FLAGS(0), None, PCWSTR::null(), &startup, &mut info) } {
        Ok(()) => {
            unsafe {
                let _ = windows::Win32::Foundation::CloseHandle(info.hThread);
                let _ = windows::Win32::Foundation::CloseHandle(info.hProcess);
            }
            CHANGED
        }
        Err(_) => DENIED,
    }
}
