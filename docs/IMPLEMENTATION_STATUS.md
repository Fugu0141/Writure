# Checkpoint 02 — editable standard parts

Development code, not V1.0-pre1. README and BASIC_DESIGN remain the requirements.

## Run on Windows

Install the .NET 10 SDK:

```powershell
dotnet run --project src/Writure.Desktop
dotnet test tests/Writure.Tests
```

Checkpoint 01 commit 542d65d passed GitHub Actions on Windows, Linux and macOS (run 47113050060). Checkpoint 02 has a new CI run; Windows interactive testing is not yet performed.

## Editing

A single scrollable white working surface begins at A4 size (96 DIP/inch). It expands for long content; it is not yet pagination or a print-accurate layout engine. Each body/heading part has stable ID and independent text, with native multiline input and visible selection. Toolbar commands insert after the selected part, change type, delete, undo/redo. Ctrl+Z/Ctrl+Y/Ctrl+Shift+Z are routed to Core history. Text history is per observed text change, not grouped into natural typing units yet. Undo after saving can restore the saved content without a dirty indicator; revision numbers still increase.

The exact sequential body input '#' then '# ' converts to a heading. Paste of longer strings is literal; a paste completing that exact sequence may convert. Existing text is not parsed automatically. IME commit/cancel interaction, native caret and key routing must be verified on Windows; the native TextBox is the current input backend, not a custom renderer.

## Storage format 2 (development)

The entry file contains formatVersion, projectId and generation (GUID N format). Generation documents/document.json contains projectId, name, revision and an ordered parts array (id, kind numeric 0 body / 1 heading, text). Invalid or duplicate IDs and unknown kinds are rejected. Snapshots are immutable; generation verification compares content structurally.

Format 1 opens in memory as one literal body with a deterministic ID (project ID); explicit save writes format 2 and preserves the original generation. It does not rewrite the old document or interpret Markdown. Older binaries cannot open a format 2 entry. There is no automatic downgrade.

The existing generation save, exclusive file handle, recent-index independence, and old-generation retention remain. No pruning/recovery UI or hostile-filesystem/power-loss guarantee. Save is synchronous.

## Manual Windows validation pending

1. Create a project with a Japanese name, edit a body, convert # + space, add a second body, type Japanese using IME, convert/cancel, paste multiline text.
2. Test focus, caret, Enter/Delete, changing types, insert/delete, undo/redo, keyboard shortcuts and unsaved close.
3. Save/reopen and confirm text, part order, ID and styles; open a version 1 project and save without losing text.
4. Try a duplicate name, missing project, corrupt index, unknown version, competing writer and unwritable location.
5. Inspect A4 surface at multiple DPI settings. Long content extends the page; no PDF yet.

S0 remains open (Windows IME/DPI, shared measurement/PDF, licensing); S1 now has basic standard parts and history, but selection/IME, natural history and physical layout remain incomplete. S2 launcher/storage are implemented provisionally, PDF/recovery UI pending. S3 insertion toolbar is preliminary; insertion cursor/IL and all subsequent stages remain open. No release criteria are waived.
