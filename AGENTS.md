# AGENTS.md

## Mission

- This repository is being conservatively ported from UWP to Avalonia and
  FluentAvalonia. It is a migration, not a rewrite or redesign.
- `../HyPlayer-UWP-reference/` is the read-only source of truth for existing UI,
  behavior, and functionality.
- The active migration stage and its acceptance criteria are defined by the
  workspace `../AGENTS.md` and the referenced stage document. Read both before
  starting work and do not advance stages without explicit user direction.

## Repository Boundaries

- Modify the existing `HyPlayer/` application and source files in place.
- Do not modify `../HyPlayer-UWP-reference/` or `../FluentAvalonia/` unless the
  user explicitly changes their role.
- Keep `HyPlayer.Package/` and `.github/workflows/` unchanged during this
  migration unless the user explicitly requests work on packaging or CI.
- Keep submodules initialized. The solution references `HyPlayer.Frieren`,
  `HyPlayer.NeteaseProvider`, `HyPlayer.UWP.Chopin`, `Impressionist`, `Kawazu`,
  and `Microsoft.Gaming.XboxGameBar.Projection` until their removal or
  replacement is authorized by the current stage.
- Use the repository `nuget.config`; it clears inherited package sources and
  declares the feeds required by this repository.

## Conservative Migration Rules

- Prefer the smallest necessary edit to existing files.
- Preserve paths, type names, namespaces, public members, and project structure
  unless Avalonia or an approved platform boundary requires a change.
- Use `git mv` when converting `.xaml` files to `.axaml`.
- Do not create replacement pages, controls, ViewModels, or parallel UI trees
  for types that already exist.
- New files are allowed only for Avalonia startup code, platform abstractions
  and implementations, compatibility helpers, tests, and verification tooling.
- Preserve the existing control hierarchy, layout, `x:Name` values, bindings,
  resource keys, event handlers, and visual states wherever possible.
- Preserve ViewModel properties, commands, state, messages, and existing
  code-behind behavior. This codebase is not strictly MVVM; do not redesign it
  merely to enforce a cleaner pattern.

## Prohibited Shortcuts

- Do not remove controls, bindings, events, resources, or behavior merely to
  make the project compile.
- Do not replace functionality with mock data, placeholder pages, empty
  methods, silent no-ops, swallowed exceptions, or unconditional success.
- Do not perform unrelated refactoring, renaming, formatting, architecture
  cleanup, or dependency upgrades.
- Do not permanently exclude difficult files from compilation.
- Do not reintroduce features removed by Stage 0 or implement Stage 3 features
  during an earlier stage.
- A deferred feature may be simplified or isolated only as permitted by the
  active stage; it must never be silently reported as complete.

## API Migration Boundaries

- During Stage 1, all UWP/WinUI UI APIs must be replaced, but compatible WinRT
  system-service implementations may remain temporarily as described by that
  stage.
- Do not add new WinRT dependencies.
- Platform-specific types must not become new public contracts of shared
  ViewModels, messages, models, or services.
- When an API has no direct equivalent, prefer a small explicit platform
  boundary. Record a clear `PORT-TODO` for approved deferred work instead of
  hiding missing behavior.

## Existing Architecture To Preserve

- App composition starts in `HyPlayer/App.xaml.cs`; its service graph includes
  playback services, media providers, strategies, transitions, notification
  handlers, and ViewModels.
- Playback state is centralized in
  `Services/Playback/PlaybackStateService.cs`; UI state is mirrored through
  `WeakReferenceMessenger` messages in `Services/Playback/Messages/`.
- Media routing is `HyPlayItem.ProviderId` to `IMediaSourceProvider` through
  `Services/Playback/MediaProviders/MediaSourceService.cs`.
- Playlist behavior is strategy-based in `Services/Playback/PlaylistService.cs`.
  Do not flatten these systems while migrating their callers.

## Build And Verification

- Use the build commands and acceptance criteria from the active stage
  document; build instructions intentionally change between stages.
- Work in small units: one feature removal, one page and its direct
  dependencies, or one clearly defined API category.
- Inspect the corresponding UWP reference before behavioral or visual changes.
- Run the relevant build and focused checks after each unit, then review the
  diff against the reference implementation.
- Temporary compile exclusions must be explicit and must decrease as the stage
  progresses. A migrated file must be returned to the normal build.
- Keep all temporary compile exclusions together in a single, clearly labelled
  project-file section. Separate that section from ordinary project items with
  XML comments, so each exclusion is easy to track and remove.
- Report retained behavior, intentional differences, deferred work, and the
  exact validation performed. A build alone is not sufficient when runtime or
  visual behavior is in scope.

## AOT, Generated Code, And Secrets

- Preserve the existing AOT and source-generated serialization approach. Avoid
  reflection-heavy or dynamic serialization changes unless they are explicitly
  source-generation safe.
- App JSON serialization is source-generated in
  `HyPlayer/Classes/JsonDefaultContext.cs`; register new serialized types there
  when required.
- Do not hand-edit generated Netease API serialization output without verifying
  its generation path.
- Never commit real service credentials, secrets, or local build metadata.
