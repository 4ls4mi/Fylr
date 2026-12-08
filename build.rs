use std::{
    env, fs,
    path::{Path, PathBuf},
    process::Command,
};

fn launcher_icon(output: &Path, project: &Path) {
    let Some(program_files) = env::var_os("ProgramFiles(x86)") else {
        return;
    };
    let sdk = PathBuf::from(program_files).join(r"Windows Kits\10\bin");
    let Ok(versions) = fs::read_dir(sdk) else {
        return;
    };
    let Some(rc) = versions
        .flatten()
        .map(|entry| entry.path().join(r"x64\rc.exe"))
        .filter(|candidate| candidate.is_file())
        .max()
    else {
        return;
    };
    let Some(windows) = env::var_os("SystemRoot") else {
        return;
    };
    let convert = PathBuf::from(windows).join(r"Microsoft.NET\Framework64\v4.0.30319\cvtres.exe");
    if !convert.is_file() {
        return;
    }
    let icon = project.join("Fylr.ico");
    let script = output.join("fylr.rc");
    let resource = output.join("fylr.res");
    let object = output.join("fylr-res.obj");
    let icon_path = icon.to_string_lossy().replace('\\', "/");
    fs::write(&script, format!("1 ICON \"{icon_path}\"\n")).expect("launcher icon resource script");
    let compile = Command::new(rc)
        .args(["/nologo", "/fo"])
        .arg(&resource)
        .arg(&script)
        .output();
    if !compile.is_ok_and(|result| result.status.success()) {
        println!("cargo:warning=Windows SDK could not compile the Fylr launcher icon");
        return;
    }
    let convert = Command::new(convert)
        .args(["/NOLOGO", "/MACHINE:X64"])
        .arg(format!("/OUT:{}", object.display()))
        .arg(&resource)
        .output();
    if convert.is_ok_and(|result| result.status.success()) {
        println!("cargo:rustc-link-arg-bin=fylr={}", object.display());
    }
}

fn main() {
    println!("cargo:rerun-if-changed=desktop");
    println!("cargo:rerun-if-changed=installer/TaskManagerBridge.cs");
    println!("cargo:rerun-if-env-changed=FYLR_UPDATE_BASE_URL");
    println!("cargo:rerun-if-env-changed=FYLR_UPDATE_PUBLIC_KEY_PEM");
    let output = env::var_os("OUT_DIR").expect("Cargo output directory");
    let profile = Path::new(&output)
        .ancestors()
        .find(|path| path.file_name().is_some_and(|name| name == "build"))
        .and_then(Path::parent)
        .expect("Cargo profile directory");
    let desktop = profile.join("desktop");
    fs::create_dir_all(&desktop).expect("desktop output directory");
    let config = if env::var("PROFILE").as_deref() == Ok("release") {
        "Release"
    } else {
        "Debug"
    };
    let project = env::current_dir()
        .expect("project directory")
        .join("desktop");
    let nuget = format!(
        "-p:RestoreConfigFile={}",
        project.join("NuGet.Config").display()
    );
    let intermediate = format!(
        "-p:BaseIntermediateOutputPath={}/",
        Path::new(&output).join("desktop-obj").display()
    );
    let update_config = Path::new(&output).join("update-channel.txt");
    let update_url = env::var("FYLR_UPDATE_BASE_URL").unwrap_or_default();
    let update_key = env::var("FYLR_UPDATE_PUBLIC_KEY_PEM").unwrap_or_default();
    assert_eq!(update_url.is_empty(), update_key.is_empty(), "Fylr updates require both an HTTPS URL and a public verification key");
    assert!(!update_url.contains(['\r', '\n']), "Fylr update URL must be one line");
    fs::write(&update_config, format!("{update_url}\n{update_key}")).expect("write the Fylr update channel");
    let update_resource = format!("-p:FylrUpdateChannel={}", update_config.display());
    let app_version = format!("-p:Version={}", env!("CARGO_PKG_VERSION"));
    let result = Command::new("dotnet")
        .args([
            "build",
            "desktop/Fylr.Desktop.csproj",
            "--nologo",
            "--configuration",
            config,
            "--output",
        ])
        .arg(&desktop)
        .args(["-p:NuGetAudit=false", &nuget, &intermediate, &update_resource, &app_version])
        .env("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
        .env("DOTNET_CLI_HOME", Path::new(&output))
        .env("DOTNET_GENERATE_ASPNET_CERTIFICATE", "false")
        .env("DOTNET_ADD_GLOBAL_TOOLS_TO_PATH", "false")
        .env("APPDATA", Path::new(&output).join("nuget-profile"))
        .env("NUGET_PACKAGES", Path::new(&output).join("nuget-packages"))
        .output()
        .expect("the .NET 10 Windows Desktop SDK must be installed");
    assert!(
        result.status.success(),
        "{}\n{}",
        String::from_utf8_lossy(&result.stdout),
        String::from_utf8_lossy(&result.stderr)
    );
    launcher_icon(Path::new(&output), &project);
}
