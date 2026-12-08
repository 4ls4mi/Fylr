# Protected file checks

Run `dotnet run --project tests/ProtectedFilesSmoke -c Release` on Windows with the .NET 10 SDK. The fixture uses a temporary folder and Windows PowerShell to create a disposable junction. It never opens Fylr or changes Windows integration settings.

Version 1 protects a copy and leaves the original in place. Unlocking that copy restores the original name under a chosen destination folder and rejects collisions. Version 2 is an in-place lock. The original path contains the encrypted file, including while a folder is locked. Unlocking restores an ordinary file or directory at that path, with its content, timestamps, and ordinary Windows attributes.

In-place locking refuses reparse points, alternate streams, hard-linked files and attributes it cannot preserve. Restored items are private to the restoring Windows account. Original access rules and ownership are outside the container format. In-place locking removes the original from the filesystem after validating its replacement. This operation provides no disk sanitization or control of previously created backups and copies.

## Container format

The first 33 bytes are the ASCII magic `FYLRLOCK`, a version byte, a random 16-byte salt, and a random 8-byte nonce prefix. PBKDF2-HMAC-SHA256 derives a 32-byte key from the UTF-8 password and salt using 600,000 iterations.

Each frame contains a 4-byte little-endian payload length, up to 256 KiB of AES-256-GCM ciphertext, and a 16-byte authentication tag. Its nonce is the prefix followed by a zero-based 32-bit big-endian frame index. The associated data is the exact header, the frame index, and the on-disk payload length. A zero-length authenticated frame ends the archive, and the reader rejects any trailing bytes. This binds all frames to the same archive and detects truncation, reordering, and modifications.

The encrypted payload starts with either a file or directory entry. File entries (byte 1) contain a name, a signed 64-bit little-endian length, and the file bytes. Directory entries (byte 2) contain a name followed by child entries and an end-of-directory byte (3). The payload ends with byte 4. Each name is one Windows path component stored as strict UTF-8 after a 16-bit little-endian byte length. Version 2 adds metadata directly after each name. It stores Windows attributes as a 32-bit little-endian integer, followed by creation, write, and access UTC times as three 64-bit little-endian .NET tick values.

Version 2 puts recovery data in an account-private sibling directory. It writes and flushes a journal before moving the original there, verifies the replacement, and publishes it with a same-volume rename. A second record identifies the published item. Cleanup verifies the archived data again, checks the corresponding original files while holding exclusive read/write sharing, and retains changed files, open files, and newly added items. After an interruption, recovery restores a vacant original path or finishes cleanup when the committed replacement is still present. An unrelated collision preserves the recovery data and reports its location. A completed lock needs the password before recovery can remove its remaining plaintext backup.
