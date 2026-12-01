# AI AGENT ENTRY POINT

Every autonomous AI agent (Claude, Cursor, GitHub Copilot, Google Antigravity, …) working in this repository starts at **[docs/README.md](docs/README.md)** and reads its **§0 "Start Here"** before inspecting or editing anything. All rules, the reading order, the change-logging duty and the repository map live there (ONBOARD_01); this file only points to it.

The four rules that must survive even a skipped read:

1. **Run `.\build.cmd` only when the owner asks for a release** — it publishes a public release, so never on your own initiative (AGENTBUILD_01, owner decision 2026-12-01). For checks use `.\dev_build.cmd`, `dotnet build` or `dotnet test`.
2. **Read and cite the governing spec before changing code** — [docs/SPEC_GOVERNANCE.md](docs/SPEC_GOVERNANCE.md).
3. **Before finishing a task, record it** — technical entry in [docs/changes.md](docs/changes.md) (`## Unreleased`) and plain-English user bullet in [docs/CHANGELOG.md](docs/CHANGELOG.md) (`## Upcoming`), and keep [docs/INDEX.md](docs/INDEX.md) and the repository map ([docs/REPO_MAP.md](docs/REPO_MAP.md)) in step (CHANGELOG_01).
4. **Never declare a change done until `tests\run-av-tests.cmd` prints PASS.** Run it, wait, and read only its short output ([docs/README.md §0.3a](docs/README.md#GOV-AVGATE)).
