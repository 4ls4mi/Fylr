//! The conversation with Fylr: one request, one answer, over a per-user named pipe.
//!
//! Request: lines of `key<TAB>value`, ended by an empty line; `filter<TAB>name<TAB>spec` repeats per file type.
//! Answer: `ok<TAB>filterIndex<TAB>path...`, `cancel`, or `windows` (use the Windows dialog).

use std::ffi::c_void;

use windows::core::PCWSTR;
use windows::Win32::Foundation::{
    CloseHandle, GetLastError, ERROR_IO_PENDING, ERROR_PIPE_BUSY, GENERIC_READ, GENERIC_WRITE, HANDLE, HWND,
    WAIT_OBJECT_0,
};
use windows::Win32::Storage::FileSystem::{
    CreateFileW, ReadFile, WriteFile, FILE_FLAG_OVERLAPPED, FILE_SHARE_NONE, OPEN_EXISTING,
};
use windows::Win32::System::IO::{GetOverlappedResult, OVERLAPPED};
use windows::Win32::System::LibraryLoader::GetModuleFileNameW;
use windows::Win32::System::Pipes::WaitNamedPipeW;
use windows::Win32::System::Threading::{CreateEventW, WaitForSingleObject, INFINITE};
use windows::Win32::UI::Input::KeyboardAndMouse::{EnableWindow, IsWindowEnabled};
use windows::Win32::UI::WindowsAndMessaging::{
    DispatchMessageW, IsWindow, MsgWaitForMultipleObjects, PeekMessageW, SetForegroundWindow, TranslateMessage, MSG,
    PM_REMOVE, QS_ALLINPUT,
};

pub enum Reply {
    /// `confirmed`: Fylr already asked, in its own dialog, whether to replace an existing file.
    Chosen { paths: Vec<String>, filter: Option<u32>, confirmed: bool },
    Cancelled,
    /// Fylr is not running, refused, or the user asked for the Windows dialog.
    Unavailable,
}

pub struct Request(String);

fn clean(value: &str) -> String {
    value.chars().map(|c| if c.is_control() { ' ' } else { c }).collect()
}

impl Request {
    pub fn new(kind: &str) -> Request {
        Request(format!("kind\t{}\n", clean(kind)))
    }

    pub fn field(&mut self, key: &str, value: &str) {
        self.0.push_str(&format!("{}\t{}\n", key, clean(value)));
    }

    pub fn filter(&mut self, name: &str, spec: &str) {
        self.0.push_str(&format!("filter\t{}\t{}\n", clean(name), clean(spec)));
    }

    pub fn finish(mut self) -> String {
        self.0.push('\n');
        self.0
    }
}

fn pipe_name() -> Vec<u16> {
    // FYLR_DIALOG_PIPE lets a test copy of Fylr use its own pipe; normal programs never have it set.
    let user = std::env::var("FYLR_DIALOG_PIPE").or_else(|_| std::env::var("USERNAME")).unwrap_or_default();
    let user: String = user.chars().filter(|c| c.is_alphanumeric() || *c == '_' || *c == '-').collect();
    format!("\\\\.\\pipe\\fylr-file-dialog-{user}\0").encode_utf16().collect()
}

/// Fylr's own windows use Windows file dialogs too; they must reach the real one, not loop back to Fylr.
fn inside_fylr() -> bool {
    let mut buffer = [0u16; 520];
    let length = unsafe { GetModuleFileNameW(None, &mut buffer) } as usize;
    let path = String::from_utf16_lossy(&buffer[..length.min(buffer.len())]);
    path.rsplit('\\').next().map(|name| name.to_ascii_lowercase().starts_with("fylr")).unwrap_or(false)
}

fn connect() -> Option<HANDLE> {
    let name = pipe_name();
    for _ in 0..4 {
        let opened = unsafe {
            CreateFileW(PCWSTR(name.as_ptr()), (GENERIC_READ | GENERIC_WRITE).0, FILE_SHARE_NONE, None, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, None)
        };
        match opened {
            Ok(handle) => return Some(handle),
            Err(_) if unsafe { GetLastError() } == ERROR_PIPE_BUSY => unsafe {
                let _ = WaitNamedPipeW(PCWSTR(name.as_ptr()), 1500);
            },
            Err(_) => return None,
        }
    }
    None
}

/// Waits for `event` while keeping the calling program's windows painting and answering, as a modal dialog would.
fn wait_pumping(event: HANDLE) {
    loop {
        let result = unsafe { MsgWaitForMultipleObjects(Some(&[event]), false, INFINITE, QS_ALLINPUT) };
        if result == WAIT_OBJECT_0 {
            return;
        }
        let mut message = MSG::default();
        unsafe {
            while PeekMessageW(&mut message, None, 0, 0, PM_REMOVE).as_bool() {
                let _ = TranslateMessage(&message);
                DispatchMessageW(&message);
            }
        }
        if result.0 == u32::MAX {
            // The wait itself failed; stop pumping rather than spin.
            unsafe { WaitForSingleObject(event, 50) };
            return;
        }
    }
}

fn write_all(pipe: HANDLE, event: HANDLE, bytes: &[u8]) -> bool {
    let mut overlapped = OVERLAPPED { hEvent: event, ..Default::default() };
    let started = unsafe { WriteFile(pipe, Some(bytes), None, Some(&mut overlapped)) };
    if started.is_err() {
        if unsafe { GetLastError() } != ERROR_IO_PENDING {
            return false;
        }
        wait_pumping(event);
    }
    let mut written = 0u32;
    unsafe { GetOverlappedResult(pipe, &overlapped, &mut written, false) }.is_ok() && written as usize == bytes.len()
}

fn read_line(pipe: HANDLE, event: HANDLE, pending: &mut Vec<u8>) -> Option<String> {
    let mut chunk = vec![0u8; 8192];
    loop {
        if let Some(end) = pending.iter().position(|b| *b == b'\n') {
            let line: Vec<u8> = pending.drain(..=end).collect();
            return Some(String::from_utf8_lossy(&line[..line.len() - 1]).trim_end_matches('\r').to_string());
        }
        let mut overlapped = OVERLAPPED { hEvent: event, ..Default::default() };
        let started = unsafe { ReadFile(pipe, Some(&mut chunk), None, Some(&mut overlapped)) };
        if started.is_err() {
            if unsafe { GetLastError() } != ERROR_IO_PENDING {
                return None;
            }
            wait_pumping(event);
        }
        let mut read = 0u32;
        if unsafe { GetOverlappedResult(pipe, &overlapped, &mut read, false) }.is_err() || read == 0 {
            return None;
        }
        pending.extend_from_slice(&chunk[..read as usize]);
        if pending.len() > 1 << 20 {
            return None;
        }
    }
}

pub fn ask(request: &str, owner: HWND) -> Reply {
    if inside_fylr() {
        return Reply::Unavailable;
    }
    let Some(pipe) = connect() else { return Reply::Unavailable };
    let event = match unsafe { CreateEventW(None, true, false, None) } {
        Ok(event) => event,
        Err(_) => {
            unsafe { let _ = CloseHandle(pipe); }
            return Reply::Unavailable;
        }
    };
    // The dialog is modal to its owner, but disabling the owner while it is the active window makes Windows activate some
    // other program for a moment. So the owner is only disabled once Fylr reports that its picker is on screen and has
    // focus ("shown"), and enabled again before the picker closes ("closing"), so focus always goes picker -> owner.
    let owner_window = if !owner.0.is_null() && unsafe { IsWindow(Some(owner)).as_bool() } { Some(owner) } else { None };
    let mut disabled = false;
    let mut pending: Vec<u8> = Vec::new();
    let mut answer: Option<String> = None;
    if write_all(pipe, event, request.as_bytes()) {
        loop {
            let Some(line) = read_line(pipe, event, &mut pending) else { break };
            match line.as_str() {
                "shown" => {
                    if let Some(window) = owner_window {
                        if !disabled && unsafe { IsWindowEnabled(window).as_bool() } {
                            unsafe { let _ = EnableWindow(window, false); }
                            disabled = true;
                        }
                    }
                }
                "closing" => {
                    if disabled {
                        if let Some(window) = owner_window {
                            unsafe { let _ = EnableWindow(window, true); }
                        }
                        disabled = false;
                    }
                    let _ = write_all(pipe, event, b"k\n");
                }
                _ => {
                    answer = Some(line);
                    break;
                }
            }
        }
    }
    if let Some(window) = owner_window {
        unsafe {
            if disabled {
                let _ = EnableWindow(window, true);
            }
            let _ = SetForegroundWindow(window);
        }
    }
    unsafe {
        let _ = CloseHandle(event);
        let _ = CloseHandle(pipe);
    }
    let _ = std::ptr::null::<c_void>();
    let Some(answer) = answer else { return Reply::Unavailable };
    let mut parts = answer.split('\t');
    match parts.next() {
        Some(kind @ ("ok" | "okc")) => {
            let filter = parts.next().and_then(|v| v.parse::<u32>().ok());
            let paths: Vec<String> = parts.filter(|p| !p.is_empty()).map(str::to_string).collect();
            Reply::Chosen { paths, filter, confirmed: kind == "okc" }
        }
        Some("cancel") => Reply::Cancelled,
        _ => Reply::Unavailable,
    }
}
