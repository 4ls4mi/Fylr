# Protected file checks

Run `dotnet run --project tests/ProtectedFilesSmoke -c Release` on Windows with the .NET 10 SDK. The fixture uses a temporary folder and Windows PowerShell to create a disposable junction. It never opens Fylr or changes Windows integration settings.

Fylr protects a copy of a file or directory and leaves the original in place. Unlocking restores the original name under the destination folder and rejects collisions. The copy preserves ordinary file data and directory structure. NTFS access rules, timestamps, alternate streams, hard-link identity, and other filesystem metadata are outside the container format. Fylr rejects reparse points, including junctions and symbolic links.

## Container format

The first 33 bytes are the ASCII magic `FYLRLOCK`, version byte 1, a random 16-byte salt, and a random 8-byte nonce prefix. PBKDF2-HMAC-SHA256 derives a 32-byte key from the UTF-8 password and salt using 600,000 iterations.

Each frame contains a 4-byte little-endian payload length, up to 256 KiB of AES-256-GCM ciphertext, and a 16-byte authentication tag. Its nonce is the prefix followed by a zero-based 32-bit big-endian frame index. The associated data is the exact header, the frame index, and the on-disk payload length. A zero-length authenticated frame ends the archive, and the reader rejects any trailing bytes. This binds all frames to the same archive and detects truncation, reordering, and modifications.

The encrypted payload starts with either a file or directory entry. File entries (byte 1) contain a name, a signed 64-bit little-endian length, and the file bytes. Directory entries (byte 2) contain a name followed by child entries and an end-of-directory byte (3). The payload ends with byte 4. Each name is one Windows path component stored as strict UTF-8 after a 16-bit little-endian byte length.

Encryption reads directly from the source. Unlocking stages extracted plaintext beside the requested destination and publishes it with a same-volume rename after verifying the entire archive. Normal failures remove the staging copy. An abrupt interruption can leave a temporary file or folder, so choose a destination whose filesystem permissions are appropriate for the unlocked data.
