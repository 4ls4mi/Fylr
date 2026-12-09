//! Which file a process row's icon comes from. Programs use their own file; packaged (Store and system) apps use
//! the logo their package manifest names, since many of their executables carry no icon.

use std::path::Path;

pub fn resolve(path: &str) -> String {
    package_logo(path).unwrap_or_else(|| path.to_owned())
}

fn package_root(path: &str) -> Option<(String, String)> {
    let lower = path.to_lowercase();
    let marker = ["\\windowsapps\\", "\\systemapps\\"].iter().find_map(|marker| lower.find(marker).map(|at| at + marker.len()))?;
    let end = marker + path[marker..].find('\\')?;
    Some((path[..end].to_owned(), path[end + 1..].to_owned()))
}

/// The value of attribute `name` inside `element` (an XML start tag), if present.
fn attribute(element: &str, name: &str) -> Option<String> {
    let mut rest = element;
    while let Some(at) = rest.find(name) {
        let before = rest[..at].chars().last();
        let after = &rest[at + name.len()..];
        if before.is_some_and(char::is_whitespace) {
            let after = after.trim_start();
            if let Some(value) = after.strip_prefix('=') {
                let value = value.trim_start();
                let quote = value.chars().next()?;
                if quote == '"' || quote == '\'' {
                    let value = &value[1..];
                    return value.find(quote).map(|end| value[..end].to_owned());
                }
            }
        }
        rest = &rest[at + name.len()..];
    }
    None
}

fn package_logo(path: &str) -> Option<String> {
    let (root, relative) = package_root(path)?;
    let manifest = std::fs::read_to_string(Path::new(&root).join("AppxManifest.xml")).ok()?;
    // <Application ... Executable="relative"> ... <uap:VisualElements Square44x44Logo="..."/>
    let applications: Vec<&str> = manifest.split("<Application ").skip(1).collect();
    let application = applications
        .iter()
        .find(|text| {
            let tag = &text[..text.find('>').unwrap_or(text.len())];
            attribute(&format!(" {tag}"), "Executable").is_some_and(|exe| exe.eq_ignore_ascii_case(&relative))
        })
        .or(applications.first());
    let mut logo = application.and_then(|text| {
        let body = &text[..text.find("</Application>").unwrap_or(text.len())];
        let visual = body.find("VisualElements").map(|at| &body[at..])?;
        let tag = &visual[..visual.find('>').unwrap_or(visual.len())];
        let tag = format!(" {tag}");
        attribute(&tag, "Square44x44Logo").or_else(|| attribute(&tag, "Square150x150Logo"))
    });
    if logo.is_none() {
        let start = manifest.find("<Logo>")? + 6;
        let end = start + manifest[start..].find("</Logo>")?;
        logo = Some(manifest[start..end].trim().to_owned());
    }
    asset(&Path::new(&root).join(logo?.replace('/', "\\")))
}

/// Manifests name "Assets\Logo.png"; the files are scale or target-size variants such as
/// Logo.targetsize-32_altform-unplated.png. Picks the one closest to 32 px, unplated first.
fn asset(logo: &Path) -> Option<String> {
    if logo.is_file() {
        return Some(logo.to_string_lossy().into_owned());
    }
    let folder = logo.parent()?;
    let stem = format!("{}.", logo.file_stem()?.to_string_lossy().to_lowercase());
    let extension = logo.extension().map(|e| format!(".{}", e.to_string_lossy().to_lowercase())).unwrap_or_default();
    let number_after = |name: &str, key: &str| -> Option<i64> {
        let at = name.find(key)? + key.len();
        let digits: String = name[at..].chars().take_while(char::is_ascii_digit).collect();
        digits.parse().ok()
    };
    std::fs::read_dir(folder)
        .ok()?
        .flatten()
        .filter_map(|entry| {
            let name = entry.file_name().to_string_lossy().to_lowercase();
            if !name.starts_with(&stem) || !name.ends_with(&extension) || name.contains("contrast-") || name.contains("altform-lightunplated") {
                return None;
            }
            let base = if name.contains("altform-unplated") { 0 } else { 1000 };
            let rank = if let Some(size) = number_after(&name, "targetsize-") {
                base + (size - 32).abs()
            } else {
                base + 500 + number_after(&name, "scale-").map_or(300, |scale| (scale - 200).abs())
            };
            Some((rank, entry.path().to_string_lossy().into_owned()))
        })
        .min_by_key(|(rank, _)| *rank)
        .map(|(_, path)| path)
}

#[cfg(test)]
mod tests {
    #[test]
    fn reads_attributes() {
        assert_eq!(super::attribute(" Id=\"App\" Executable=\"wt.exe\"", "Executable").as_deref(), Some("wt.exe"));
        assert_eq!(super::attribute(" XExecutable=\"no\"", "Executable"), None);
    }
}

/// What Start calls a packaged app (Windows Terminal is "Terminal"), for the app's own executable only; helpers
/// that run inside the package keep their file descriptions.
pub fn package_app_name(path: &str) -> Option<String> {
    use windows::Win32::System::Com::{CoInitializeEx, CoTaskMemFree, COINIT_MULTITHREADED};
    use windows::Win32::UI::Shell::{IShellItem, SHCreateItemFromParsingName, SIGDN_NORMALDISPLAY};
    let (root, relative) = package_root(path)?;
    let folder = Path::new(&root).file_name()?.to_string_lossy().into_owned();
    // Name_Version_Architecture_ResourceId_PublisherId -> family Name_PublisherId
    let parts: Vec<&str> = folder.split('_').collect();
    if parts.len() < 5 {
        return None;
    }
    let family = format!("{}_{}", parts[0], parts[parts.len() - 1]);
    let manifest = std::fs::read_to_string(Path::new(&root).join("AppxManifest.xml")).ok()?;
    let id = manifest.split("<Application ").skip(1).find_map(|text| {
        let tag = format!(" {}", &text[..text.find('>').unwrap_or(text.len())]);
        attribute(&tag, "Executable").filter(|exe| exe.eq_ignore_ascii_case(&relative)).and_then(|_| attribute(&tag, "Id"))
    })?;
    let parsing = crate::util::wide(&format!("shell:AppsFolder\\{family}!{id}"));
    unsafe {
        let _ = CoInitializeEx(None, COINIT_MULTITHREADED);
        let item: IShellItem = SHCreateItemFromParsingName(windows_core::PCWSTR(parsing.as_ptr()), None).ok()?;
        let raw = item.GetDisplayName(SIGDN_NORMALDISPLAY).ok()?;
        let name = crate::util::from_pwstr(raw.0);
        CoTaskMemFree(Some(raw.0.cast_const().cast()));
        let name = name.trim().to_owned();
        (!name.is_empty() && !name.contains('!')).then_some(name)
    }
}

/// The Start-menu name of a package family's first app (for Store startup tasks).
pub fn family_app_name(family: &str) -> Option<String> {
    use windows::Win32::System::Com::{CoInitializeEx, CoTaskMemFree, COINIT_MULTITHREADED};
    use windows::Win32::UI::Shell::{IShellItem, SHCreateItemFromParsingName, SIGDN_NORMALDISPLAY};
    // The user's package repository lists each installed package (Name_Version_Arch_ResourceId_PublisherId) with its folder.
    let (name, publisher) = family.split_once('_')?;
    let root = crate::lists::package_root_folder(name, publisher)?;
    let manifest = std::fs::read_to_string(std::path::Path::new(&root).join("AppxManifest.xml")).ok()?;
    let tag = manifest.split("<Application ").nth(1)?;
    let id = attribute(&format!(" {}", &tag[..tag.find('>').unwrap_or(tag.len())]), "Id")?;
    let parsing = crate::util::wide(&format!("shell:AppsFolder\\{family}!{id}"));
    unsafe {
        let _ = CoInitializeEx(None, COINIT_MULTITHREADED);
        let item: IShellItem = SHCreateItemFromParsingName(windows_core::PCWSTR(parsing.as_ptr()), None).ok()?;
        let raw = item.GetDisplayName(SIGDN_NORMALDISPLAY).ok()?;
        let text = crate::util::from_pwstr(raw.0);
        CoTaskMemFree(Some(raw.0.cast_const().cast()));
        let text = text.trim().to_owned();
        (!text.is_empty() && !text.contains('!')).then_some(text)
    }
}
