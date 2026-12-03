# Implementation checkpoint 01 — project-to-editor slice

This is development code, not V1.0-pre1. The requirements in README and BASIC_DESIGN remain in force.

## Run on Windows

Install the .NET 10 SDK, then:

```powershell
dotnet run --project src/Writure.Desktop
dotnet test tests/Writure.Tests
```

The initial Avalonia version is pinned to 11.3.0 as a candidate, not a completed S0 decision.
The current editor uses a native multiline TextBox as an input/IME probe, not a physical page layout engine. Native undo is available through the text control; Core command history and live trigger conversion are not implemented yet.

## Storage format 1 (development)

The name is used unchanged for the folder and entry basename. The entry file contains formatVersion, projectId and generation (a GUID in N format). The current generation contains documents/document.json (projectId, name, revision, text). The entry is replaced after the new generation is flushed and reread. Old generations remain; no pruning or automatic recovery is implemented. Assets and fonts directories are reserved. The lock file remains on disk; the open handle, not its presence, is the writer lock.

This first format is intentionally limited to one text document; later migration is required for templates and parts. There is no power-loss or hostile-filesystem guarantee; directory durability, cross-process and link race behavior, network filesystems and recovery remain to be validated. Save operations are synchronous at this checkpoint.

## Manual Windows check (not yet performed)

1. Start with no project index; create a project using a Japanese name and a local folder.
2. Confirm the editor opens directly. Type Japanese with IME, convert/cancel, navigate, paste, undo.
3. Save, close, reopen from the list and compare exact text. Add the same entry again; confirm no duplicate.
4. Try an existing name, missing file, corrupted index, unknown format, another running writer and an unwritable save location. Confirm other projects remain accessible.
5. Confirm closing unsaved edits requires save or explicit discard.

S0 still requires real Windows IME and DPI, Japanese PDF output/measurement and license validation. S1 requires physical paper, heading conversion, selection and Core editing history. S2 is partial: launcher and basic storage are implemented, but PDF and recovery UI are not. S3–S7 remain open. CI and manual results must be recorded separately.
