//! Fylr's stand-in for the Windows Open/Save common item dialogs (IFileOpenDialog / IFileSaveDialog).
//!
//! Windows looks the two dialog classes up in the registry. Fylr registers this DLL for them for the current user
//! only, so every program that asks Windows for a file dialog gets this object *before* any window exists.
//! The object wraps the real Windows dialog (created from comdlg32.dll) and forwards everything to it unchanged,
//! except `Show`: that asks Fylr, over a local named pipe, to run its own picker. If Fylr is not running, the
//! user chooses "Use Windows picker", or anything goes wrong, `Show` runs the real dialog instead. The real dialog
//! is never altered, so removing the registry entries restores Windows exactly as it was.

#![allow(non_snake_case, clippy::missing_safety_doc)]

mod ipc;
mod items;

use std::cell::RefCell;
use std::ffi::c_void;

use windows::core::{implement, s, w, IUnknown, IUnknownImpl, Interface, Ref, Result, BOOL, GUID, HRESULT, PCWSTR, PWSTR};
use windows::Win32::Foundation::{
    CLASS_E_CLASSNOTAVAILABLE, CLASS_E_NOAGGREGATION, E_FAIL, E_INVALIDARG, E_POINTER, HWND, S_FALSE,
};
use windows::Win32::System::Com::{CoTaskMemAlloc, IClassFactory, IClassFactory_Impl};
use windows::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
use windows::Win32::System::SystemInformation::GetSystemDirectoryW;
use windows::Win32::UI::Shell::Common::COMDLG_FILTERSPEC;
use windows::Win32::UI::Shell::PropertiesSystem::{IPropertyDescriptionList, IPropertyStore};
use windows::Win32::UI::Shell::{
    IFileDialog, IFileDialog2, IFileDialog2_Impl, IFileDialogEvents, IFileDialog_Impl, IFileOpenDialog,
    IFileOpenDialog_Impl, IFileOperationProgressSink, IFileSaveDialog, IFileSaveDialog_Impl, IModalWindow_Impl,
    IShellItem, IShellItemArray, IShellItemFilter, FDAP, FILEOPENDIALOGOPTIONS, SIGDN_FILESYSPATH,
};
use windows::Win32::UI::WindowsAndMessaging::{MessageBoxW, IDYES, MB_DEFBUTTON2, MB_ICONWARNING, MB_OK, MB_YESNO};

const CLSID_FILE_OPEN_DIALOG: GUID = GUID::from_u128(0xDC1C5A9C_E88A_4DDE_A5A1_60F82A20AEF7);
const CLSID_FILE_SAVE_DIALOG: GUID = GUID::from_u128(0xC0B4E2F3_BA21_4773_8DBA_335EC946EB8B);

const FOS_OVERWRITEPROMPT: u32 = 0x2;
const FOS_FILEMUSTEXIST: u32 = 0x1000;
const FOS_PICKFOLDERS: u32 = 0x20;
const FOS_ALLOWMULTISELECT: u32 = 0x200;
const ERROR_CANCELLED: HRESULT = HRESULT(0x800704C7u32 as i32);

// ---------------------------------------------------------------------------------------------------------------
// What the program has told the dialog so far (kept next to the real dialog, which receives the same calls).

#[derive(Default)]
struct State {
    filters: Vec<(String, String)>,
    filter_index: u32,
    title: Option<String>,
    ok_label: Option<String>,
    file_name: Option<String>,
    default_ext: Option<String>,
    folder: Option<String>,
    default_folder: Option<String>,
    sink: Option<IFileDialogEvents>,
    /// Paths chosen in Fylr's picker; empty until `Show` succeeded through Fylr.
    results: Vec<String>,
    chosen_filter: Option<u32>,
}

struct Core {
    save: bool,
    inner: IFileDialog,
    state: RefCell<State>,
}

fn text(p: &PCWSTR) -> Option<String> {
    if p.is_null() {
        None
    } else {
        unsafe { p.to_string().ok() }
    }
}

fn item_path(item: &IShellItem) -> Option<String> {
    unsafe {
        let name = item.GetDisplayName(SIGDN_FILESYSPATH).ok()?;
        let value = name.to_string().ok();
        windows::Win32::System::Com::CoTaskMemFree(Some(name.0 as *const c_void));
        value
    }
}

fn co_wide(value: &str) -> PWSTR {
    let wide: Vec<u16> = value.encode_utf16().chain(std::iter::once(0)).collect();
    unsafe {
        let memory = CoTaskMemAlloc(wide.len() * 2) as *mut u16;
        if memory.is_null() {
            return PWSTR::null();
        }
        std::ptr::copy_nonoverlapping(wide.as_ptr(), memory, wide.len());
        PWSTR(memory)
    }
}

impl Core {
    fn options(&self) -> u32 {
        unsafe { self.inner.GetOptions().map(|o| o.0).unwrap_or(0) }
    }

    fn request(&self, owner: HWND, file_name: Option<&str>) -> String {
        let options = self.options();
        let state = self.state.borrow();
        let kind = if options & FOS_PICKFOLDERS != 0 {
            "folder"
        } else if self.save {
            "save"
        } else {
            "open"
        };
        let mut request = ipc::Request::new(kind);
        request.field("multi", if options & FOS_ALLOWMULTISELECT != 0 && !self.save { "1" } else { "0" });
        // Fylr asks about replacing an existing file in its own themed dialog and answers "okc" when it did.
        if self.save && options & FOS_OVERWRITEPROMPT != 0 {
            request.field("overwritePrompt", "1");
        }
        request.field("owner", &(owner.0 as isize).to_string());
        if let Some(value) = &state.title {
            request.field("title", value);
        }
        if let Some(value) = &state.ok_label {
            request.field("okLabel", value);
        }
        if let Some(value) = file_name.map(str::to_string).or_else(|| state.file_name.clone()) {
            request.field("fileName", &value);
        }
        if let Some(value) = state.folder.as_ref().or(state.default_folder.as_ref()) {
            request.field("folder", value);
        }
        if let Some(value) = &state.default_ext {
            request.field("defaultExt", value);
        }
        request.field("filterIndex", &state.filter_index.max(1).to_string());
        for (name, spec) in &state.filters {
            request.filter(name, spec);
        }
        request.finish()
    }

    fn show(&self, me: &IFileDialog, owner: HWND) -> Result<()> {
        let mut file_name: Option<String> = None;
        loop {
            let request = self.request(owner, file_name.as_deref());
            match ipc::ask(&request, owner) {
                ipc::Reply::Chosen { paths, filter, confirmed } if !paths.is_empty() => {
                    // The Windows dialog refuses a file or folder that does not exist when the program asked for one
                    // that must; say so and ask again instead of handing back a path that is not there.
                    let missing = paths.iter().find(|p| {
                        let path = std::path::Path::new(p.as_str());
                        if self.options() & FOS_PICKFOLDERS != 0 { !path.is_dir() }
                        else { !self.save && self.options() & FOS_FILEMUSTEXIST != 0 && !path.is_file() }
                    });
                    if let Some(missing) = missing {
                        let name = std::path::Path::new(missing).file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
                        let message: Vec<u16> = format!("{name}\nFile not found.\nCheck the file name and try again.\0").encode_utf16().collect();
                        unsafe { MessageBoxW(Some(owner), PCWSTR(message.as_ptr()), w!("File not found"), MB_OK | MB_ICONWARNING) };
                        file_name = Some(name);
                        continue;
                    }
                    // An older Fylr does not ask itself; then the Windows message box is the fallback.
                    if self.save && !confirmed && self.options() & FOS_OVERWRITEPROMPT != 0 && std::path::Path::new(&paths[0]).exists() {
                        let name = std::path::Path::new(&paths[0])
                            .file_name()
                            .map(|n| n.to_string_lossy().into_owned())
                            .unwrap_or_default();
                        let message: Vec<u16> = format!("{name} already exists.\nDo you want to replace it?\0").encode_utf16().collect();
                        let answer = unsafe {
                            MessageBoxW(Some(owner), PCWSTR(message.as_ptr()), w!("Confirm Save As"), MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2)
                        };
                        if answer != IDYES {
                            file_name = std::path::Path::new(&paths[0]).file_name().map(|n| n.to_string_lossy().into_owned());
                            continue;
                        }
                    }
                    {
                        let mut state = self.state.borrow_mut();
                        state.results = paths;
                        state.chosen_filter = filter;
                    }
                    // Let the program validate the choice, as the Windows dialog does; if it refuses, ask again.
                    let sink = self.state.borrow().sink.clone();
                    if let Some(sink) = sink {
                        // Anything but S_OK (S_FALSE included) means the program refuses this choice.
                        let verdict = unsafe { (Interface::vtable(&sink).OnFileOk)(Interface::as_raw(&sink), Interface::as_raw(me)) };
                        if verdict.0 != 0 {
                            self.state.borrow_mut().results.clear();
                            continue;
                        }
                    }
                    return Ok(());
                }
                ipc::Reply::Cancelled => return Err(ERROR_CANCELLED.into()),
                // Fylr is not running, declined, or the user asked for the Windows picker.
                _ => {
                    self.state.borrow_mut().results.clear();
                    return unsafe { self.inner.Show(Some(owner)) };
                }
            }
        }
    }

    fn first(&self) -> Option<String> {
        self.state.borrow().results.first().cloned()
    }
}

// ---------------------------------------------------------------------------------------------------------------
// The two dialog objects share all of this; a macro keeps the two implementations identical.

fn forward<T: Interface>(r: &Ref<'_, T>) -> Result<T> {
    match r.as_ref() {
        Some(value) => Ok(value.clone()),
        None => Err(E_INVALIDARG.into()),
    }
}

macro_rules! dialog_impl {
    ($imp:ident, $iface:ident) => {
        impl IModalWindow_Impl for $imp {
            fn Show(&self, hwndowner: HWND) -> Result<()> {
                let derived: $iface = self.to_object().to_interface::<$iface>();
                let me: IFileDialog = derived.cast()?;
                self.core.show(&me, hwndowner)
            }
        }

        impl IFileDialog_Impl for $imp {
            fn SetFileTypes(&self, cfiletypes: u32, rgfilterspec: *const COMDLG_FILTERSPEC) -> Result<()> {
                if !rgfilterspec.is_null() {
                    let specs = unsafe { std::slice::from_raw_parts(rgfilterspec, cfiletypes as usize) };
                    let mut state = self.core.state.borrow_mut();
                    state.filters = specs
                        .iter()
                        .map(|spec| (text(&PCWSTR(spec.pszName.0)).unwrap_or_default(), text(&PCWSTR(spec.pszSpec.0)).unwrap_or_default()))
                        .collect();
                    drop(state);
                    return unsafe { self.core.inner.SetFileTypes(specs) };
                }
                Err(E_INVALIDARG.into())
            }
            fn SetFileTypeIndex(&self, ifiletype: u32) -> Result<()> {
                self.core.state.borrow_mut().filter_index = ifiletype;
                unsafe { self.core.inner.SetFileTypeIndex(ifiletype) }
            }
            fn GetFileTypeIndex(&self) -> Result<u32> {
                if let Some(index) = self.core.state.borrow().chosen_filter {
                    return Ok(index);
                }
                unsafe { self.core.inner.GetFileTypeIndex() }
            }
            fn Advise(&self, pfde: Ref<'_, IFileDialogEvents>) -> Result<u32> {
                let sink = forward(&pfde)?;
                self.core.state.borrow_mut().sink = Some(sink.clone());
                unsafe { self.core.inner.Advise(&sink) }
            }
            fn Unadvise(&self, dwcookie: u32) -> Result<()> {
                self.core.state.borrow_mut().sink = None;
                unsafe { self.core.inner.Unadvise(dwcookie) }
            }
            fn SetOptions(&self, fos: FILEOPENDIALOGOPTIONS) -> Result<()> {
                unsafe { self.core.inner.SetOptions(fos) }
            }
            fn GetOptions(&self) -> Result<FILEOPENDIALOGOPTIONS> {
                unsafe { self.core.inner.GetOptions() }
            }
            fn SetDefaultFolder(&self, psi: Ref<'_, IShellItem>) -> Result<()> {
                let item = forward(&psi)?;
                self.core.state.borrow_mut().default_folder = item_path(&item);
                unsafe { self.core.inner.SetDefaultFolder(&item) }
            }
            fn SetFolder(&self, psi: Ref<'_, IShellItem>) -> Result<()> {
                let item = forward(&psi)?;
                self.core.state.borrow_mut().folder = item_path(&item);
                unsafe { self.core.inner.SetFolder(&item) }
            }
            fn GetFolder(&self) -> Result<IShellItem> {
                match self.core.first() {
                    Some(path) => items::parent(&path),
                    None => unsafe { self.core.inner.GetFolder() },
                }
            }
            fn GetCurrentSelection(&self) -> Result<IShellItem> {
                match self.core.first() {
                    Some(path) => items::item(&path),
                    None => unsafe { self.core.inner.GetCurrentSelection() },
                }
            }
            fn SetFileName(&self, pszname: &PCWSTR) -> Result<()> {
                self.core.state.borrow_mut().file_name = text(pszname);
                unsafe { self.core.inner.SetFileName(*pszname) }
            }
            fn GetFileName(&self) -> Result<PWSTR> {
                match self.core.first() {
                    Some(path) => {
                        let name = std::path::Path::new(&path).file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
                        Ok(co_wide(&name))
                    }
                    None => unsafe { self.core.inner.GetFileName() },
                }
            }
            fn SetTitle(&self, psztitle: &PCWSTR) -> Result<()> {
                self.core.state.borrow_mut().title = text(psztitle);
                unsafe { self.core.inner.SetTitle(*psztitle) }
            }
            fn SetOkButtonLabel(&self, psztext: &PCWSTR) -> Result<()> {
                self.core.state.borrow_mut().ok_label = text(psztext);
                unsafe { self.core.inner.SetOkButtonLabel(*psztext) }
            }
            fn SetFileNameLabel(&self, pszlabel: &PCWSTR) -> Result<()> {
                unsafe { self.core.inner.SetFileNameLabel(*pszlabel) }
            }
            fn GetResult(&self) -> Result<IShellItem> {
                match self.core.first() {
                    Some(path) => items::item(&path),
                    None => unsafe { self.core.inner.GetResult() },
                }
            }
            fn AddPlace(&self, psi: Ref<'_, IShellItem>, fdap: FDAP) -> Result<()> {
                let item = forward(&psi)?;
                unsafe { self.core.inner.AddPlace(&item, fdap) }
            }
            fn SetDefaultExtension(&self, pszdefaultextension: &PCWSTR) -> Result<()> {
                self.core.state.borrow_mut().default_ext = text(pszdefaultextension);
                unsafe { self.core.inner.SetDefaultExtension(*pszdefaultextension) }
            }
            fn Close(&self, hr: HRESULT) -> Result<()> {
                unsafe { self.core.inner.Close(hr) }
            }
            fn SetClientGuid(&self, guid: *const GUID) -> Result<()> {
                if guid.is_null() {
                    return Err(E_INVALIDARG.into());
                }
                unsafe { self.core.inner.SetClientGuid(guid) }
            }
            fn ClearClientData(&self) -> Result<()> {
                unsafe { self.core.inner.ClearClientData() }
            }
            fn SetFilter(&self, pfilter: Ref<'_, IShellItemFilter>) -> Result<()> {
                let filter = forward(&pfilter)?;
                unsafe { self.core.inner.SetFilter(&filter) }
            }
        }

        impl IFileDialog2_Impl for $imp {
            fn SetCancelButtonLabel(&self, pszlabel: &PCWSTR) -> Result<()> {
                let inner: IFileDialog2 = self.core.inner.cast()?;
                unsafe { inner.SetCancelButtonLabel(*pszlabel) }
            }
            fn SetNavigationRoot(&self, psi: Ref<'_, IShellItem>) -> Result<()> {
                let inner: IFileDialog2 = self.core.inner.cast()?;
                let item = forward(&psi)?;
                unsafe { inner.SetNavigationRoot(&item) }
            }
        }
    };
}

#[implement(IFileOpenDialog, IFileDialog2)]
struct OpenDialog {
    core: Core,
}

#[implement(IFileSaveDialog, IFileDialog2)]
struct SaveDialog {
    core: Core,
}

dialog_impl!(OpenDialog_Impl, IFileOpenDialog);
dialog_impl!(SaveDialog_Impl, IFileSaveDialog);

impl IFileOpenDialog_Impl for OpenDialog_Impl {
    fn GetResults(&self) -> Result<IShellItemArray> {
        let paths = self.core.state.borrow().results.clone();
        if paths.is_empty() {
            let inner: IFileOpenDialog = self.core.inner.cast()?;
            return unsafe { inner.GetResults() };
        }
        items::array(&paths)
    }
    fn GetSelectedItems(&self) -> Result<IShellItemArray> {
        let paths = self.core.state.borrow().results.clone();
        if paths.is_empty() {
            let inner: IFileOpenDialog = self.core.inner.cast()?;
            return unsafe { inner.GetSelectedItems() };
        }
        items::array(&paths)
    }
}

impl IFileSaveDialog_Impl for SaveDialog_Impl {
    fn SetSaveAsItem(&self, psi: Ref<'_, IShellItem>) -> Result<()> {
        let inner: IFileSaveDialog = self.core.inner.cast()?;
        let item = forward(&psi)?;
        unsafe { inner.SetSaveAsItem(&item) }
    }
    fn SetProperties(&self, pstore: Ref<'_, IPropertyStore>) -> Result<()> {
        let inner: IFileSaveDialog = self.core.inner.cast()?;
        let store = forward(&pstore)?;
        unsafe { inner.SetProperties(&store) }
    }
    fn SetCollectedProperties(&self, plist: Ref<'_, IPropertyDescriptionList>, fappenddefault: BOOL) -> Result<()> {
        let inner: IFileSaveDialog = self.core.inner.cast()?;
        let list = forward(&plist)?;
        unsafe { inner.SetCollectedProperties(&list, fappenddefault.as_bool()) }
    }
    fn GetProperties(&self) -> Result<IPropertyStore> {
        let inner: IFileSaveDialog = self.core.inner.cast()?;
        unsafe { inner.GetProperties() }
    }
    fn ApplyProperties(
        &self,
        psi: Ref<'_, IShellItem>,
        pstore: Ref<'_, IPropertyStore>,
        hwnd: HWND,
        psink: Ref<'_, IFileOperationProgressSink>,
    ) -> Result<()> {
        let inner: IFileSaveDialog = self.core.inner.cast()?;
        let item = forward(&psi)?;
        let store = forward(&pstore)?;
        let sink = psink.as_ref().cloned();
        unsafe { inner.ApplyProperties(&item, &store, hwnd, sink.as_ref()) }
    }
}

// ---------------------------------------------------------------------------------------------------------------
// The class factory Windows asks for, and the real dialog it wraps.

fn create_inner(save: bool) -> Result<IFileDialog> {
    unsafe {
        let mut directory = [0u16; 260];
        let length = GetSystemDirectoryW(Some(&mut directory)) as usize;
        if length == 0 {
            return Err(E_FAIL.into());
        }
        let mut path: Vec<u16> = directory[..length].to_vec();
        path.extend("\\comdlg32.dll".encode_utf16());
        path.push(0);
        let module = LoadLibraryW(PCWSTR(path.as_ptr()))?;
        let entry = GetProcAddress(module, s!("DllGetClassObject")).ok_or_else(|| windows::core::Error::from(E_FAIL))?;
        type GetClassObject = unsafe extern "system" fn(*const GUID, *const GUID, *mut *mut c_void) -> HRESULT;
        let get_class_object: GetClassObject = std::mem::transmute(entry);
        let clsid = if save { CLSID_FILE_SAVE_DIALOG } else { CLSID_FILE_OPEN_DIALOG };
        let mut raw: *mut c_void = std::ptr::null_mut();
        get_class_object(&clsid, &IClassFactory::IID, &mut raw).ok()?;
        let factory = IClassFactory::from_raw(raw);
        factory.CreateInstance::<Option<&IUnknown>, IFileDialog>(None)
    }
}

#[implement(IClassFactory)]
struct Factory {
    save: bool,
}

impl IClassFactory_Impl for Factory_Impl {
    fn CreateInstance(&self, punkouter: Ref<'_, IUnknown>, riid: *const GUID, ppvobject: *mut *mut c_void) -> Result<()> {
        if ppvobject.is_null() || riid.is_null() {
            return Err(E_POINTER.into());
        }
        unsafe { *ppvobject = std::ptr::null_mut() };
        if punkouter.is_some() {
            return Err(CLASS_E_NOAGGREGATION.into());
        }
        let core = Core { save: self.save, inner: create_inner(self.save)?, state: RefCell::new(State::default()) };
        let object: IUnknown = if self.save { SaveDialog { core }.into() } else { OpenDialog { core }.into() };
        unsafe { object.query(riid, ppvobject).ok() }
    }

    fn LockServer(&self, _lock: BOOL) -> Result<()> {
        Ok(())
    }
}

#[no_mangle]
pub unsafe extern "system" fn DllGetClassObject(rclsid: *const GUID, riid: *const GUID, ppv: *mut *mut c_void) -> HRESULT {
    if rclsid.is_null() || riid.is_null() || ppv.is_null() {
        return E_POINTER;
    }
    *ppv = std::ptr::null_mut();
    let save = if *rclsid == CLSID_FILE_SAVE_DIALOG {
        true
    } else if *rclsid == CLSID_FILE_OPEN_DIALOG {
        false
    } else {
        return CLASS_E_CLASSNOTAVAILABLE;
    };
    let factory: IClassFactory = Factory { save }.into();
    factory.query(riid, ppv)
}

/// Once loaded into a program the DLL stays: a dialog object may outlive any single call.
#[no_mangle]
pub extern "system" fn DllCanUnloadNow() -> HRESULT {
    S_FALSE
}
