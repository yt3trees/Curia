# Update release signing

Curia ships signed releases through GitHub Actions. The packaged update consists of `Curia-win-x64.zip`, `update.json`, and `update.json.sig`. Windows executable signing is separate and optional; the update manifest signature is what built-in updates verify.

## Initial release signing setup

1. Generate a dedicated RSA key of at least 2048 bits (for example `openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072`). Never commit the private key to the repository.
2. Add the complete PEM private key as the repository secret `CURIA_UPDATE_PRIVATE_KEY` under Settings -> Secrets and variables -> Actions. Back it up securely: replacing the key prevents existing installations from trusting new releases, so key rotation requires a separately trusted migration.
3. Push to `main` to publish a `latest` prerelease build (`Latest #<run number>`), or push a tag such as `v1.2.3` to publish a `stable` release (`1.2.3`). Verify that all three assets are attached to the release.
4. Unpack the first signed `Curia-win-x64.zip` into a writable folder (back up any existing data first). After the next signed release, check for updates in Settings -> About -> Updates.

## Channels and build ordering

- Both channels use the GitHub Actions run number as `buildNumber`. An installation only updates to a manifest with a strictly greater build number, so switching channels never installs an older build.
- The `stable` channel downloads from `releases/latest/download/`, which resolves to the numeric `vX.Y.Z` release marked as latest.
- The `latest` channel downloads from `releases/download/latest/`, the prerelease tagged `latest` on `main`.
- Non-numeric `v*` tags still publish an unsigned ZIP as a workflow artifact and do not become the latest stable release.
- Without `CURIA_UPDATE_PRIVATE_KEY`, `main` and numeric `v*` tags publish an unsigned ZIP with built-in updates disabled. An unsigned upload is refused if the existing release already contains `update.json` or `update.json.sig`.

## Signing details

- During the Prepare phase, `scripts/Update-Release.ps1` derives the public key from `CURIA_UPDATE_PRIVATE_KEY` and embeds `{ version, channel, commit, buildNumber, publicKey }` in `UpdateBuild.json` at the repository root (UTF-8 without BOM). `Curia.csproj` embeds this file as `Curia.UpdateBuild.json` when present.
- During the Sign phase, the script computes the lowercase SHA-256 of `dist/Curia-win-x64.zip` and creates `dist/update.json` containing `{ version, channel, commit, buildNumber, sha256, file }` where `file` is `Curia-win-x64.zip`.
- `dist/update.json.sig` is the detached binary RSA signature of the exact UTF-8 bytes of `update.json`, using SHA-256 with PKCS#1 v1.5 padding. `UpdateClient` verifies the signature with the embedded public key before accepting the manifest or downloading the package, then verifies the downloaded ZIP against `sha256`.
- `scripts/Publish-Release.ps1` publishes `Curia.csproj` and `Updater/Curia.Updater.csproj` as self-contained single-file executables for `win-x64` (or `win-arm64`), copies `LICENSE` to `LICENSE.txt`, and optionally zips the output as `dist/Curia-<runtime>.zip`.

## Applying updates and rollback

- Settings -> About -> Updates lets you select `stable`, `latest`, or `off`, toggle automatic download and apply-on-exit, check now, and open release notes.
- On exit, Curia copies `Curia.Updater.exe` to a temporary tools folder and launches it with the downloaded package, expected hash, install directory, and parent PID. The updater replaces only `Curia.exe` and `Curia.Updater.exe`; unrelated files and user data in the install folder are left untouched.
- Before replacing files, the updater validates the SHA-256 of the package and rejects unsafe ZIP entry paths (such as `../outside`), symlinks, duplicates, and missing required executables. It waits for the parent process and other Curia processes to exit.
- Each replaced file is backed up before being swapped in. When `--restart` is used, the restarted `Curia.exe` must signal a startup handshake; if it exits or fails to signal, or if a destination file is locked, the updater restores every earlier replaced file from its backup and exits with a nonzero code.
- Update failures are written to `%TEMP%\Curia-updater.log`. If rollback itself fails, the error names the retained staging folder containing the backups.
