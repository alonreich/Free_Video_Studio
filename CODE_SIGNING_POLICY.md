# Code signing policy

Releases are signed with the project's own certificate. Windows may show "Unknown publisher" on a first download.

> SignPath Foundation (free open-source signing): tried and REJECTED in December 2026 (not enough public
> visibility yet). This route is closed: do not reapply and do not plan around it. Paid signing is not used.

## What is signed

- `FreeVideoStudio.exe` — the program, and `FreeVideoStudio.exe` on the release page — the installer.
- Both are built from this public repository; each release is reported to Microsoft's malware check (WDSI).
- Bundled third-party programs (FFmpeg, ffprobe, mpv and their libraries) are upstream builds; see
  [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Team roles

| Role | Members |
| :--- | :--- |
| Committers and reviewers | [alonreich](https://github.com/alonreich) |
| Approvers (approve each signing request) | [alonreich](https://github.com/alonreich) |

All members use multi-factor authentication on GitHub.

## Privacy

This program does not transfer information to other networked systems unless the user asks for it
(update checks the user allowed, downloads the user starts, AI features that use the user's own key).
Full details: [Privacy policy](PRIVACY.md).

## Install and uninstall

The installer asks Windows for permission once and installs to `C:\Program Files\FreeVideoStudio`.
Uninstall from **Windows Settings › Apps › Free Video Studio › Uninstall**; it removes the program, its shortcuts and its settings.
