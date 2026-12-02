# ssl-certificate — code-signing scripts (the keys are NOT here)

This folder holds only the **scripts** for the code-signing certificate (Authenticode) that `build.cmd` uses.

**The keys and passwords are deliberately kept OUTSIDE the project folder, for security (SECRETSDIR_01):**

```
C:\Software_Development\Projects_Sensitive_Data\FreeVideoStudio\ssl-certificate\
```

(or the folder named by `FVS_SECRETS_DIR`). A copy or clone of this repository never carries a key. Never copy them back here. Back the secrets folder up separately: losing the root key breaks every future update. The build looks in this repo folder only when the secrets folder does not exist (legacy fallback).

| File | Where | Secret? | Purpose |
|---|---|---|---|
| `fvs-codesign.pfx` | secrets folder | **yes** | Signing certificate + private key, valid 3 years |
| `fvs-codesign.password.txt` | secrets folder | **yes** | Password for the PFX |
| `fvs-dev-root-ca.key.pem` | secrets folder (or offline, below) | **yes** | Private key of the local root CA (AES-256). Needed ONLY to issue a new signing certificate (about every 3 years, or if the certificate is compromised). Give it its own passphrase (`--protect-root-key`, below). **Never lose it** |
| `*.bak-*` | secrets folder | **yes** | Backups made when the build renews the certificate |
| `fvs-dev-root-ca.cer` | secrets folder | no | Public certificate of the local root CA; needed to issue a new signing certificate |
| `install-dev-root.cmd` | here | no | Trusts the local root for YOUR Windows account (run once); reads the `.cer` from the secrets folder |
| `remove-dev-root.cmd` | here | no | Removes that trust |
| `create-dev-codesign-cert.ps1` | here | no | Creates a NEW root. Refuses while the root exists (a new root breaks updates for every installed copy) |

`.gitignore` here also blocks every secret file type, in case one is ever copied in by mistake.

## How the build uses it
1. Run `ssl-certificate\install-dev-root.cmd` once and confirm the Windows prompt.
2. Run `build.cmd` (or `dev_build.cmd`). When `FVS_SIGN_PFX` is not set, the build signs with `fvs-codesign.pfx` from the secrets folder, and `signtool verify /pa` passes on this machine.
3. Without the secrets folder: `dev_build.cmd` builds unsigned (fine for testing) and `build.cmd` refuses to publish.

## Automatic updates without buying a certificate (UPDATEPIN_01 / UPDATEPIN_02)
- The app has the local **root certificate built in** (`PublisherRoot.cs`). It trusts an update only when the installer and the signed update list (`update.json` + `update.sig.json`) chain to that exact root. So in-app updates install automatically on every PC, with no purchase and no trust prompt.
- The build checks the signing certificate on every run. Missing, broken, or under 90 days left → it issues a new one from the root key, with the same password, writes it to the secrets folder and keeps a `.bak-<time>` copy there. No human step.
- **Never replace the root.** A new root means every copy already installed refuses all future updates.
- Copies released before UPDATEPIN_01 must be updated by hand once (download and run the installer).

## Protect the root key (ROOTKEY_01 — free)
Until you do this, the root key opens with the password in `fvs-codesign.password.txt`, so anyone who copies the secrets folder holds the key every installed copy trusts. The release build (`build.cmd`) refuses to publish in that state.

1. `dotnet run --project build\FvsBuild -- --protect-root-key` and type a NEW passphrase (12+ characters, not the signing password). It is not stored anywhere — write it down somewhere safe.
2. Copy `fvs-dev-root-ca.key.pem` from the secrets folder to a USB stick (or other offline storage). Ideally delete it from this PC.
3. Only when a new signing certificate is needed: `set FVS_ROOT_KEY=E:\fvs-dev-root-ca.key.pem` and `set FVS_ROOT_KEY_PASS=…` (or type it when asked), then run `dev_build.cmd` once.

## If the signing certificate may be compromised (REVOKE_01 — free)
Move `fvs-codesign.pfx` out of the secrets folder, issue a new one from the same root (step 3 above), then list the OLD certificate's SHA-256 thumbprint in `build\revoked-signers.txt` and in `PublisherRoot.RevokedSignerThumbprints`, and release. Every copy that updates refuses the old certificate from then on.

## What a bought certificate still adds
Only the first download from the web: Windows SmartScreen shows "unknown publisher" for this root. To remove that, use a **publicly trusted** code-signing certificate (CA-issued OV/EV, or Azure Trusted Signing) and set:

```
set FVS_SIGN_PFX=C:\path\to\real-cert.pfx
set FVS_SIGN_PASS=********
```

Those variables take precedence over the secrets folder. The update list is still signed with the secrets-folder certificate, so the pin keeps working.
