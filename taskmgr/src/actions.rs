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
