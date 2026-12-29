# Atur Archive

A compact archive manager for Windows. It opens, extracts, tests, creates and edits archives in a classic menu, toolbar and file list layout, with light and dark themes.

Built with WPF on .NET 10.

## Features

- Browse archives like folders, with search, sorting and an optional preview pane for text and images
- Extract everything or only the selected items, by dialog, drag and drop, or copy and paste into Explorer
- Create archives with a choice of format, compression level and method
- Add, delete and rename entries. When a format can't be edited in place, the app offers to build a modified copy and leaves the original untouched
- Test archive integrity
- Optional Explorer context menu and "Open with" entries, registered only when you ask for them in Settings

## Supported formats

| Format | Open and extract | Create | Edit in place |
| --- | --- | --- | --- |
| ZIP | Yes | Yes | Yes (encrypted: 7-Zip) |
| 7Z | Yes | Yes | 7-Zip |
| TAR | Yes | Yes | 7-Zip |
| TAR.GZ, TAR.BZ2 | Yes | Yes | No |
| TAR.XZ | Yes | No | No |
| GZ, BZ2 | Yes | Yes (single file) | No |
| XZ | Yes | No | No |
| RAR, RAR5 | Yes | No | No |
| CAB, ISO | 7-Zip | No | No |

**7-Zip** means the optional 7-Zip engine is required. It is also needed to rename entries and to create password-protected or split archives.

## Getting started

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet build AturArchive.sln
dotnet run --project src/AturArchive.App
```

### Enabling the 7-Zip engine

7-Zip is not included in this repository. Use any one of these:

- Put `7z.exe` and `7z.dll` in a `tools/` folder at the repository root, then rebuild.
- Set the `ATUR_7Z_PATH` environment variable to the full path of `7z.exe`.
- Choose `7z.exe` in **Options > Settings > Advanced**.

## Command line

```text
AturArchive.exe <archive>                      Open an archive
AturArchive.exe --extract-here <archive>       Extract next to the archive
AturArchive.exe --extract-to <archive>         Extract to a new folder named after the archive
AturArchive.exe --create zip|7z <paths...>     Open the create dialog with these items
```

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+O | Open archive |
| Ctrl+N | New archive |
| Ctrl+Shift+N | Add folder |
| Ctrl+E | Extract |
| Ctrl+F | Search in archive |
| Ctrl+A | Select all |
| Enter | Open the selected item |
| F2 / Del | Rename / delete |
| F5 | Refresh |
| Alt+Left / Alt+Right | Back / forward |
| Alt+Up or Backspace | Up one folder |

## Safety

Archives are treated as untrusted input:

- Entries that try to write outside the destination folder are blocked.
- Limits on total size, file count and compression ratio protect against archive bombs. The size and file count limits can be changed in Settings.
- Links inside archives are never created.
- Executables and scripts are never launched from inside an archive.
- Passwords are kept in memory only while needed, and are never saved or logged.

Settings, recent archives and logs are stored in `%LOCALAPPDATA%\AturArchive`.

## Tests

```sh
dotnet test src/AturArchive.Tests
```

The binary sample archives are not in this repository, so the 13 tests that use them currently fail. Tests that need 7-Zip are skipped unless `ATUR_7Z_PATH` is set.

## Project structure

| Project | Contents |
| --- | --- |
| `src/AturArchive.App` | WPF user interface |
| `src/AturArchive.Infrastructure` | Archive engines, extraction, security checks, settings and logging |
| `src/AturArchive.Core` | Interfaces, models and exceptions |
| `src/AturArchive.Tests` | Unit, integration and security tests |

Archive support is built on [SharpCompress](https://github.com/adamhathcock/sharpcompress) and, optionally, [7-Zip](https://www.7-zip.org/).
