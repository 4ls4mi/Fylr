//! Small helpers shared by the samplers: wide strings, owned handles and a minimal JSON writer.

use std::fmt::Write as _;
use windows::Win32::Foundation::{CloseHandle, HANDLE};

pub fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain(std::iter::once(0)).collect()
}

/// Text up to the first NUL.
pub fn from_wide(buffer: &[u16]) -> String {
    let end = buffer.iter().position(|&unit| unit == 0).unwrap_or(buffer.len());
    String::from_utf16_lossy(&buffer[..end])
}

/// # Safety
/// `text` must be null or point at a NUL-terminated UTF-16 string.
pub unsafe fn from_pwstr(text: *const u16) -> String {
    if text.is_null() {
        return String::new();
    }
    let mut length = 0usize;
    while *text.add(length) != 0 {
        length += 1;
    }
    String::from_utf16_lossy(std::slice::from_raw_parts(text, length))
}

pub struct Owned(pub HANDLE);

impl Owned {
    pub fn new(handle: HANDLE) -> Option<Self> {
        (!handle.is_invalid() && !handle.0.is_null()).then_some(Self(handle))
    }
}

impl Drop for Owned {
    fn drop(&mut self) {
        unsafe {
            let _ = CloseHandle(self.0);
        }
    }
}

// Handles are only used under the sampler's lock.
unsafe impl Send for Owned {}

/// A buffer with 8-byte alignment for NT and IP Helper tables.
pub struct Aligned(Vec<u64>);

impl Aligned {
    pub fn new(bytes: usize) -> Self {
        Self(vec![0u64; bytes.div_ceil(8).max(1)])
    }
    pub fn len(&self) -> usize {
        self.0.len() * 8
    }
    pub fn grow(&mut self, bytes: usize) {
        if bytes > self.len() {
            self.0 = vec![0u64; bytes.div_ceil(8) + 1024];
        }
    }
    pub fn ptr(&mut self) -> *mut u8 {
        self.0.as_mut_ptr().cast()
    }
    pub fn bytes(&self) -> &[u8] {
        unsafe { std::slice::from_raw_parts(self.0.as_ptr().cast(), self.len()) }
    }
}

/// Reads a `T` at `offset` without alignment requirements; zero when out of range.
pub fn read<T: Copy + Default>(bytes: &[u8], offset: usize) -> T {
    let size = std::mem::size_of::<T>();
    if offset.checked_add(size).is_none_or(|end| end > bytes.len()) {
        return T::default();
    }
    unsafe { std::ptr::read_unaligned(bytes.as_ptr().add(offset).cast::<T>()) }
}

/// A compact JSON writer: objects are written field by field, commas are tracked per nesting level.
pub struct Json {
    pub out: String,
    first: Vec<bool>,
}

impl Json {
    pub fn new() -> Self {
        Self { out: String::with_capacity(64 * 1024), first: Vec::new() }
    }
    fn separator(&mut self) {
        if let Some(first) = self.first.last_mut() {
            if *first {
                *first = false;
            } else {
                self.out.push(',');
            }
        }
    }
    fn key(&mut self, key: &str) {
        self.separator();
        self.out.push('"');
        self.out.push_str(key);
        self.out.push_str("\":");
    }
    pub fn begin_object(&mut self) {
        self.separator();
        self.out.push('{');
        self.first.push(true);
    }
    pub fn object(&mut self, key: &str) {
        self.key(key);
        self.out.push('{');
        self.first.push(true);
    }
    pub fn end_object(&mut self) {
        self.first.pop();
        self.out.push('}');
    }
    pub fn array(&mut self, key: &str) {
        self.key(key);
        self.out.push('[');
        self.first.push(true);
    }
    pub fn begin_array(&mut self) {
        self.separator();
        self.out.push('[');
        self.first.push(true);
    }
    pub fn end_array(&mut self) {
        self.first.pop();
        self.out.push(']');
    }
    fn escaped(&mut self, value: &str) {
        self.out.push('"');
        for character in value.chars() {
            match character {
                '"' => self.out.push_str("\\\""),
                '\\' => self.out.push_str("\\\\"),
                '\n' => self.out.push_str("\\n"),
                '\r' => self.out.push_str("\\r"),
                '\t' => self.out.push_str("\\t"),
                c if (c as u32) < 0x20 => {
                    let _ = write!(self.out, "\\u{:04x}", c as u32);
                }
                c => self.out.push(c),
            }
        }
        self.out.push('"');
    }
    pub fn str(&mut self, key: &str, value: &str) {
        self.key(key);
        self.escaped(value);
    }
    pub fn opt_str(&mut self, key: &str, value: Option<&str>) {
        if let Some(value) = value {
            self.str(key, value);
        }
    }
    pub fn item_str(&mut self, value: &str) {
        self.separator();
        self.escaped(value);
    }
    pub fn int(&mut self, key: &str, value: i64) {
        self.key(key);
        let _ = write!(self.out, "{value}");
    }
    pub fn item_num(&mut self, value: f64) {
        self.separator();
        self.number(value);
    }
    fn number(&mut self, value: f64) {
        if value.is_finite() {
            let _ = write!(self.out, "{}", (value * 1000.0).round() / 1000.0);
        } else {
            self.out.push('0');
        }
    }
    pub fn num(&mut self, key: &str, value: f64) {
        self.key(key);
        self.number(value);
    }
    pub fn opt_num(&mut self, key: &str, value: Option<f64>) {
        if let Some(value) = value {
            self.num(key, value);
        }
    }
    pub fn bool(&mut self, key: &str, value: bool) {
        if value {
            self.key(key);
            self.out.push_str("true");
        }
    }
}

/// Seconds-precision FILETIME (100 ns since 1601) of "now".
pub fn now_filetime() -> i64 {
    unsafe { windows::Win32::System::SystemInformation::GetSystemTimePreciseAsFileTime() }
        .pipe(|time| ((time.dwHighDateTime as i64) << 32) | time.dwLowDateTime as i64)
}

pub trait Pipe: Sized {
    fn pipe<R>(self, f: impl FnOnce(Self) -> R) -> R {
        f(self)
    }
}
impl<T> Pipe for T {}

/// The file version resource's string `field` (FileDescription, CompanyName) of `path`.
pub fn version_string(path: &str, field: &str) -> Option<String> {
    use windows::Win32::Storage::FileSystem::{GetFileVersionInfoSizeW, GetFileVersionInfoW, VerQueryValueW};
    use windows_core::PCWSTR;
    let file = wide(path);
    let size = unsafe { GetFileVersionInfoSizeW(PCWSTR(file.as_ptr()), None) };
    if size == 0 || size > 16 * 1024 * 1024 {
        return None;
    }
    let mut data = vec![0u8; size as usize];
    unsafe { GetFileVersionInfoW(PCWSTR(file.as_ptr()), None, size, data.as_mut_ptr().cast()) }.ok()?;
    let mut languages: Vec<(u16, u16)> = Vec::new();
    let mut pointer = std::ptr::null_mut();
    let mut length = 0u32;
    let query = wide("\\VarFileInfo\\Translation");
    if unsafe { VerQueryValueW(data.as_ptr().cast(), PCWSTR(query.as_ptr()), &mut pointer, &mut length) }.as_bool()
        && !pointer.is_null()
    {
        let pairs = length as usize / 4;
        for index in 0..pairs {
            let pair = unsafe { std::ptr::read_unaligned((pointer as *const u16).add(index * 2).cast::<[u16; 2]>()) };
            languages.push((pair[0], pair[1]));
        }
    }
    languages.extend([(0x0409, 0x04B0), (0x0409, 0x04E4), (0x0000, 0x04B0)]);
    for (language, codepage) in languages {
        let query = wide(&format!("\\StringFileInfo\\{language:04x}{codepage:04x}\\{field}"));
        let mut pointer = std::ptr::null_mut();
        let mut length = 0u32;
        if unsafe { VerQueryValueW(data.as_ptr().cast(), PCWSTR(query.as_ptr()), &mut pointer, &mut length) }.as_bool()
            && !pointer.is_null()
            && length > 0
        {
            let text = unsafe { std::slice::from_raw_parts(pointer as *const u16, length as usize) };
            let text = from_wide(text).trim().to_owned();
            return (!text.is_empty()).then_some(text);
        }
    }
    None
}

pub fn expand_environment(text: &str) -> String {
    use windows::Win32::System::Environment::ExpandEnvironmentStringsW;
    let source = wide(text);
    let mut buffer = vec![0u16; 2048];
    let length = unsafe { ExpandEnvironmentStringsW(windows_core::PCWSTR(source.as_ptr()), Some(&mut buffer)) };
    if length == 0 || length as usize > buffer.len() {
        return text.to_owned();
    }
    from_wide(&buffer)
}
