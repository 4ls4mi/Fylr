//! Turning paths chosen in Fylr back into the shell objects a program expects from a file dialog.

use std::ffi::c_void;

use windows::core::{implement, Result, PCWSTR};
use windows::Win32::Foundation::{E_INVALIDARG, E_POINTER};
use windows::Win32::Storage::FileSystem::{FILE_ATTRIBUTE_NORMAL, WIN32_FIND_DATAW};
use windows::Win32::System::Com::{CoTaskMemFree, CreateBindCtx, IBindCtx};
use windows::Win32::UI::Shell::{
    IFileSystemBindData, IFileSystemBindData_Impl, IShellItem, IShellItemArray, SHCreateItemFromParsingName,
    SHCreateShellItemArrayFromIDLists, SHParseDisplayName, STR_FILE_SYS_BIND_DATA,
};
use windows::Win32::UI::Shell::Common::ITEMIDLIST;

fn wide(value: &str) -> Vec<u16> {
    value.encode_utf16().chain(std::iter::once(0)).collect()
}

/// Lets the shell build an item for a file that does not exist yet (a Save dialog's new file name).
#[implement(IFileSystemBindData)]
struct NewFileData;

impl IFileSystemBindData_Impl for NewFileData_Impl {
    fn SetFindData(&self, _pfd: *const WIN32_FIND_DATAW) -> Result<()> {
        Ok(())
    }

    fn GetFindData(&self, pfd: *mut WIN32_FIND_DATAW) -> Result<()> {
        if pfd.is_null() {
            return Err(E_POINTER.into());
        }
        unsafe {
            let mut data: WIN32_FIND_DATAW = std::mem::zeroed();
            data.dwFileAttributes = FILE_ATTRIBUTE_NORMAL.0;
            pfd.write(data);
        }
        Ok(())
    }
}

pub fn item(path: &str) -> Result<IShellItem> {
    let name = wide(path);
    unsafe {
        if std::path::Path::new(path).exists() {
            return SHCreateItemFromParsingName(PCWSTR(name.as_ptr()), None::<&IBindCtx>);
        }
        let context = CreateBindCtx(0)?;
        let data: IFileSystemBindData = NewFileData.into();
        context.RegisterObjectParam(STR_FILE_SYS_BIND_DATA, &data)?;
        SHCreateItemFromParsingName(PCWSTR(name.as_ptr()), &context)
    }
}

pub fn parent(path: &str) -> Result<IShellItem> {
    match std::path::Path::new(path).parent().and_then(|p| p.to_str()) {
        Some(folder) if !folder.is_empty() => item(folder),
        _ => Err(E_INVALIDARG.into()),
    }
}

pub fn array(paths: &[String]) -> Result<IShellItemArray> {
    let mut lists: Vec<*mut ITEMIDLIST> = Vec::new();
    let outcome = unsafe {
        let mut failed = None;
        for path in paths {
            let name = wide(path);
            let mut list: *mut ITEMIDLIST = std::ptr::null_mut();
            match SHParseDisplayName(PCWSTR(name.as_ptr()), None, &mut list, 0, None) {
                Ok(()) if !list.is_null() => lists.push(list),
                Ok(()) => { failed = Some(E_POINTER.into()); break; }
                Err(error) => { failed = Some(error); break; }
            }
        }
        match failed {
            Some(error) => Err(error),
            None => {
                let pointers: Vec<*const ITEMIDLIST> = lists.iter().map(|l| *l as *const ITEMIDLIST).collect();
                SHCreateShellItemArrayFromIDLists(&pointers)
            }
        }
    };
    for list in lists {
        unsafe { CoTaskMemFree(Some(list as *const c_void)) };
    }
    outcome
}
