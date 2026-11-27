# Fylr Windows release setup

The private GitHub repository builds Fylr on a repository-scoped Windows x64 runner with the `fylr` label. The runner needs PowerShell 7, the x64 .NET 10 SDK, and Visual Studio Build Tools with the MSVC x64 linker and Windows SDK. The Windows workflow uses the default branch and runs on demand. Its output is the `fylr-windows-x64` Actions artifact.

Enable the account's Workers subdomain and set these GitHub Actions values before dispatching **Deploy Fylr update service**. The deployment creates the SQLite-backed Durable Object classes for release notifications and installer storage.

| Value | Store as | Use |
| --- | --- | --- |
| `FYLR_UPDATE_BASE_URL` | Variable | HTTPS origin of the deployed Worker |
| `FYLR_UPDATE_PUBLIC_KEY_PEM` | Variable | RSA public key in SubjectPublicKeyInfo PEM format, shared by the Worker and app |
| `FYLR_UPDATE_SIGNING_KEY_PEM` | Secret | Matching RSA private key in PEM format with at least 2048 bits |
| `FYLR_UPDATE_PUBLISH_TOKEN` | Secret | Random, high-entropy bearer token used by the GitHub publication job |
| `CLOUDFLARE_API_TOKEN` | Secret | Cloudflare Workers deployment token for the target account |
| `CLOUDFLARE_ACCOUNT_ID` | Secret or variable | Target Cloudflare account ID |

Use `Build Fylr for Windows` with **Publish this version** enabled to publish the installer. Use a new stable `X.Y.Z` version in `Cargo.toml` for each release. If GitHub or Cloudflare fails during publication, rerun the failed job so it reuses the original installer artifact. Preserve the release signing key for clients which already trust its public key.

To publish an installer from an earlier successful build on `main`, enter its Actions run ID in `source_run` when dispatching the publishing workflow. The workflow verifies that the application source matches the build, tags the publishing commit, and records the original build commit in the release notes.

The service uses the following routes. The release job authorizes uploads and publication with its bearer token. Each installer is capped at 16 MiB and streamed into 512 KiB chunks. The Worker verifies the signed manifest and matches the stored installer's size and SHA-256 before publication.

| Route | Result |
| --- | --- |
| `GET /latest` | Signed envelope with base64 `manifest` and `signature`, or HTTP 404 before the first release |
| `GET /events` | WebSocket release notification with JSON `{"type":"release","version":"X.Y.Z"}` |
| `GET /downloads/Fylr-<version>-<sha256>-x64-setup.exe` | Versioned installer served from its Durable Object |

The manifest is UTF-8 JSON with `version`, `url`, `sha256`, `size`, and `notes`. The release script signs the exact manifest bytes with RSA PKCS#1 v1.5 and SHA-256. Source code and GitHub Releases stay private while the Worker exposes the installer and update metadata over HTTPS.

Run the Worker tests with `node --test release-push/worker.test.mjs`.
