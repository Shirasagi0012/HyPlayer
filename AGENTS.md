# AGENTS.md

## Mission

- This worktree (`HyPlayer-nightday/`, branch `shirasagi0012/avalonia-nightday`)
  conservatively ports upstream `origin/feat/nightday` (`2be15b01`) from UWP to
  cross-platform Avalonia 12 and FluentAvalonia 3 on `net10.0`.
- It is a migration, not a rewrite or redesign. Preserve `feat/nightday`'s
  directory structure (`Composition/`, `Features/`, `Shell/`, `UI/`, `Domain/`,
  `Application/`, `Platform/`, `Classes/`), `Depository` DI, `HyPlayer.PlayCore`,
  `HyPlayer.NeteaseProvider`, and `ObservableCollections`.
- The active migration plan, scope matrix, and milestones (M0–M4) are defined
  in [`../MIGRATION_NIGHTDAY.md`](../MIGRATION_NIGHTDAY.md). Read it completely
  before modifying files and do not advance milestones without explicit user
  direction.
- `../HyPlayer/` (`shirasagi0012/avalonia`) is the read-only reference for
  proven Avalonia / cross-platform assets (Bass backend, Linux DBus
  MPRIS/Notifications, FluentAvalonia 3 patterns).
- Compare against `origin/feat/nightday` for upstream UWP behavior and UI.

## Repository Boundaries

- Modify `HyPlayer-nightday/` in place. Do not modify `../HyPlayer/`,
  `../HyPlayer-UWP-reference/`, or `../FluentAvalonia/`.
- Keep `HyPlayer.Package/` and `.github/workflows/` unchanged unless explicitly
  requested.
- Keep submodules initialized (`HyPlayer.PlayCore`, `HyPlayer.NeteaseProvider`,
  `ObservableCollections`, `HyPlayer.Frieren`, `Impressionist`, `Kawazu`).
- Always use the repository `nuget.config`.

## Conservative Migration Rules

- Prefer the smallest necessary edit to existing files.
- Use `git mv` when converting `.xaml` files to `.axaml`.
- Do not create parallel pages, controls, ViewModels, or UI trees for types
  that already exist.
- New files are allowed only for Avalonia startup/host code, cross-platform
  platform abstractions/implementations (e.g. `BassAudioService`, Linux DBus
  MPRIS/Notifications, settings/storage providers), compatibility helpers, and
  tests/verification tooling.
- Preserve existing control hierarchy, `x:Name`, bindings, resource keys, event
  handlers, and code-behind behavior wherever possible.

## Prohibited Shortcuts

- Do not remove controls, bindings, events, or behavior merely to make the
  project compile.
- Do not fake functionality with mock data, empty methods, silent no-ops, or
  swallowed exceptions.
- Do not reintroduce features explicitly removed in `MIGRATION_NIGHTDAY.md`
  Section 3.1, or pull M4 deferred features into earlier milestones.
- Keep all temporary compile exclusions together in the single clearly labelled
  section of `HyPlayer/HyPlayer.csproj`, and strictly shrink them as M1–M3
  progress.

## Platform & AOT Constraints

- Shared layers (`Domain/`, `Application/`, `Features/`, `Shell/`, `UI/`) must
  not introduce or expose `Windows.*`, WinRT, or Win32 types.
- Target `net10.0` (Linux first). Windows-specific conditional compilation and
  integrations are deferred to M4.
- Preserve AOT and source-generated JSON serialization in
  `HyPlayer/Classes/JsonDefaultContext.cs`. Do not hand-edit T4-generated files
  in `HyPlayer.NeteaseProvider/HyPlayer.NeteaseApi`.
- Never commit real credentials, secrets, or local build metadata.

## Build And Verification

- Build and verify on Linux with `.NET 10 SDK` using repo `nuget.config`:
  - `dotnet restore HyPlayer.slnx`
  - `dotnet build HyPlayer/HyPlayer.csproj -f net10.0`
  - `dotnet run --project HyPlayer/HyPlayer.csproj -f net10.0`
