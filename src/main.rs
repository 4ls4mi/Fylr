#![windows_subsystem = "windows"]

use std::{
    env, fs,
    io::{self, BufWriter, Write},
    os::windows::fs::MetadataExt,
    os::windows::process::CommandExt,
    path::PathBuf,
    process::{Command, ExitCode},
    thread,
};

const REPARSE_POINT: u32 = 0x400;

fn scan(root: PathBuf, mut emit: impl FnMut(bool, &str) -> bool) {
    let mut pending = vec![root];
    while let Some(dir) = pending.pop() {
        let Ok(entries) = fs::read_dir(dir) else {
            continue;
        };
        for entry in entries.flatten() {
            let path = entry.path();
            let Ok(meta) = entry.metadata() else { continue };
            let file_name = entry.file_name();
            if file_name == "$RECYCLE.BIN" || file_name == "System Volume Information" {
                continue;
            }
            if !emit(meta.is_dir(), &path.to_string_lossy()) {
                return;
            }
            if meta.is_dir() && meta.file_attributes() & REPARSE_POINT == 0 {
                pending.push(path);
            }
        }
    }
}

fn index(roots: impl Iterator<Item = PathBuf>) -> io::Result<()> {
    let (sender, receiver) = std::sync::mpsc::sync_channel::<(bool, String)>(4096);
    let roots: Vec<_> = roots.collect();
    thread::scope(|scope| {
        for root in roots {
            let sender = sender.clone();
            scope.spawn(move || {
                scan(root, |folder, path| {
                    sender.send((folder, path.to_owned())).is_ok()
                })
            });
        }
        drop(sender);
        let mut output = BufWriter::with_capacity(32 * 1024, io::stdout().lock());
        for (folder, path) in receiver {
            let kind = if folder { 'D' } else { 'F' };
            writeln!(output, "{kind}\t{path}")?;
        }
        output.flush()
    })
}

fn main() -> ExitCode {
    let mut args = env::args_os().skip(1).peekable();
    if args.peek().is_some_and(|arg| arg == "--index") {
        args.next();
        return if index(args.map(PathBuf::from)).is_ok() {
            ExitCode::SUCCESS
        } else {
            ExitCode::FAILURE
        };
    }
    let Ok(executable) = env::current_exe() else {
        return ExitCode::FAILURE;
    };
    let Some(folder) = executable.parent() else {
        return ExitCode::FAILURE;
    };
    let dotnet = env::var_os("DOTNET_ROOT")
        .map(PathBuf::from)
        .into_iter()
        .chain(env::var_os("ProgramFiles").map(|path| PathBuf::from(path).join("dotnet")))
        .map(|folder| folder.join("dotnet.exe"))
        .find(|path| path.is_file());
    let Some(dotnet) = dotnet else {
        return ExitCode::FAILURE;
    };
    match Command::new(dotnet)
        .creation_flags(0x08000000)
        .arg("exec")
        .arg(folder.join("desktop").join("Fylr.Desktop.dll"))
        .env("FYLR_ENGINE", &executable)
        .args(args)
        .status()
    {
        Ok(status) if status.success() => ExitCode::SUCCESS,
        _ => ExitCode::FAILURE,
    }
}
