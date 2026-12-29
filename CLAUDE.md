# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Atur Archive is a Windows archive manager: WPF on .NET 10, MVVM, with xunit tests.

## Commands

```sh
dotnet build AturArchive.sln
dotnet run --project src/AturArchive.App
dotnet run --project src/AturArchive.App -- --extract-here <archive>   # also: --extract-to <archive>, --create zip|7z <paths...>, <archive>

dotnet test src/AturArchive.Tests
dotnet test src/AturArchive.Tests --filter "FullyQualifiedName~SecurityPathTests"      # one class
dotnet test src/AturArchive.Tests --filter "FullyQualifiedName~SecurityPathTests.Name" # one test

node scripts/make-icon.mjs   # regenerate App/Assets icon; run from the repo root
```

There is no separate lint step. Test parallelization is disabled assembly-wide because some tests measure process-wide memory; keep it that way.

## Missing pieces in this checkout (as of 2026-12-29)

- `src/AturArchive.Tests/TestArchives/` holds only its README. The binary fixtures (RAR, 7z, CAB, ISO, ...) are absent, so tests that call `TestEnvironment.Fixture(...)` fail with `FileNotFoundException`.
- `scripts/fetch-7zip.ps1` is referenced by the csproj and by error messages but does not exist, and there is no `tools/` folder. To enable 7-Zip, put `7z.exe` + `7z.dll` in `<repo>/tools/` (the App csproj copies them to its output) or set `ATUR_7Z_PATH`. Tests run from their own output folder, so they need `ATUR_7Z_PATH`; without it `[RequiresSevenZipFact]` tests are skipped.
- With the fixtures absent and no 7-Zip, `dotnet test` gives 111 passed, 13 failed (all fixture-dependent), 10 skipped.

## Build output

Output goes to the default `src/*/bin` and `src/*/obj`. A running app locks `AturArchive.exe` and makes the build fail.

## Architecture

Dependencies point inward: `App` → `Infrastructure` → `Core`. `Core` holds only interfaces, models, enums and exceptions. All wiring is in `ServiceCollectionExtensions.AddAturInfrastructure` (which tests call with a temporary data root) plus `App.xaml.cs` for UI services.

### Archive operations

`ArchiveService` is the only entry point for the UI. It selects an `IArchiveEngine`, enforces security and orchestrates workflows. There are two engines:

- `SharpCompressEngine`: managed, always available. Handles compressed TARs; modifies only unencrypted ZIP.
- `SevenZipCliEngine`: drives `7z.exe`. Required for passwords and split volumes on creation, CAB/ISO, rename, and modifying 7z/TAR.

Engine choice depends on format, the requested options (`Supports` / `GetCreateCapabilities`), the user's preference and, on open, fallback to the next engine on failure. `ArchiveService` identifies engines by the string `Name` (`"SharpCompress"`, `"7-Zip"`). A new option or format has to be reflected in each engine's `CanRead`/`CanCreate`/`CanModify`/capabilities.

Modification has two paths: `ModifyAsync` edits in place after copying a `.atur-backup`; when no engine can, it throws with `SuggestRebuild` and `RebuildAsync` extracts to temp and writes a new archive, never overwriting the original.

### Extraction safety

Archive metadata is untrusted. Keep this chain intact:

1. `ArchiveSecurityService.Assess` blocks traversal, links and bomb limits before anything is written.
2. `ArchiveService.BuildPlan` resolves every destination path. Engines receive `ExtractItem`s and never choose paths.
3. `ExtractionWriter` handles all writes: reparse-point checks, conflict policy, `.part` files, and size limits re-checked against actual bytes.

The 7-Zip engine extracts into a hidden staging folder inside the destination, then moves each planned file through `ExtractionWriter.MoveFileAsync`.

### Passwords and errors

- Passwords travel as `ArchivePassword` (wipeable, `ToString()` is masked). They reach 7-Zip through stdin, never the command line, and must be ASCII there. Do not log them.
- Failures surface as `ArchiveException` with an `ArchiveErrorKind`. `ErrorMapper` converts low-level exceptions and supplies dialog titles.

### UI

View models reach the user through `IDialogService` and the shell through `IShellService`. `MainViewModel` holds most of the app's behaviour. `ThemeService` swaps the first merged resource dictionary (`Themes/Light.xaml` or `Dark.xaml`), so the theme dictionary must stay first in `App.xaml`. `IShellIntegrationService` is declared in Core but implemented in App, and writes only to `HKCU`.

User data lives under `%LOCALAPPDATA%\AturArchive` (`AppPaths`); temp work goes under `%TEMP%\AturArchive`.
