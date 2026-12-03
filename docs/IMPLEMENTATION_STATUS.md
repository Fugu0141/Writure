# Checkpoint 03 — single-page publication

Development code, not V1.0-pre1. README and BASIC_DESIGN remain the requirements.

## Run on Windows

Install the .NET 10 SDK:

```powershell
dotnet run --project src/Writure.Desktop
dotnet test tests/Writure.Tests
```

Checkpoint 01 commit 542d65d passed GitHub Actions on Windows, Linux and macOS (run 47113050060). Checkpoint 02 commit a3c617f passed GitHub Actions on Windows, Linux and macOS (run 47113732088). Checkpoint 03 has new tests; Windows interactive testing is not yet performed.

## Editing

A single scrollable white working surface begins at A4 size (96 DIP/inch). It expands for long content; it is not yet pagination or a print-accurate layout engine. Each body/heading part has stable ID and independent text, with native multiline input and visible selection. Toolbar commands insert after the selected part, change type, delete, undo/redo. Ctrl+Z/Ctrl+Y/Ctrl+Shift+Z are routed to Core history. Text history is per observed text change, not grouped into natural typing units yet. Undo after saving can restore the saved content without a dirty indicator; revision numbers still increase.

The exact sequential body input '#' then '# ' converts to a heading. Paste of longer strings is literal; a paste completing that exact sequence may convert. Existing text is not parsed automatically. IME commit/cancel interaction, native caret and key routing must be verified on Windows; the native TextBox is the current input backend, not a custom renderer.

## Publication checkpoint

Core Layout defines point-based A4 (210 x 297 mm), 20 mm margins, standard body/heading styles, grapheme-based wrapping and immutable positioned text commands. Infrastructure uses SkiaSharp 2.88.9 (matching the minimum dependency of Avalonia.Skia 11.3.0) to measure and draw with the same font face. A modal publication preview freezes the current revision, including unsaved edits, and the PDF export uses that exact prepared layout. The editor remains a native-input working surface, not the same layout yet; its visual line breaks may differ.

The single-page layout refuses overflow instead of clipping. Empty input placeholders never print. CRLF/CR are normalized and tabs expand to four spaces in publication only. The current direct-draw implementation intentionally restricts output to basic Latin, common Japanese character ranges and selected punctuation; unsupported shaping, emoji, combining marks and missing glyphs fail visibly without changing the document. Full shaping, Japanese line-breaking/kinsoku, font persistence/embedding rights, PDF text extraction, DPI and fidelity remain to be validated. Installed fonts are used, not distributed. Different environments may choose different fonts. PDF is written to a same-directory temporary file, checked for header and EOF, and only then replaces the destination. This is not full PDF validation or a guarantee of atomicity on all file systems. Publication is synchronous at this checkpoint.

## Storage format 2 (development)

The entry file contains formatVersion, projectId and generation (GUID N format). Generation documents/document.json contains projectId, name, revision and an ordered parts array (id, kind numeric 0 body / 1 heading, text). Invalid or duplicate IDs and unknown kinds are rejected. Snapshots are immutable; generation verification compares content structurally.

Format 1 opens in memory as one literal body with a deterministic ID (project ID); explicit save writes format 2 and preserves the original generation. It does not rewrite the old document or interpret Markdown. Older binaries cannot open a format 2 entry. There is no automatic downgrade.

The existing generation save, exclusive file handle, recent-index independence, and old-generation retention remain. No pruning/recovery UI or hostile-filesystem/power-loss guarantee. Save is synchronous.

## Manual Windows validation pending

1. Create a project with a Japanese name, edit a body, convert # + space, add a second body, type Japanese using IME, convert/cancel, paste multiline text.
2. Test focus, caret, Enter/Delete, changing types, insert/delete, undo/redo, keyboard shortcuts and unsaved close.
3. Save/reopen and confirm text, part order, ID and styles; open a version 1 project and save without losing text.
4. Try a duplicate name, missing project, corrupt index, unknown version, competing writer and unwritable location.
5. Inspect A4 surface at multiple DPI settings. Open publication preview and export PDF; compare page size, Japanese glyphs, selectable text, line positions, and missing-font/overflow handling. Confirm a failed export does not replace an existing PDF.

S0 remains open (Windows IME/DPI, Japanese PDF extraction/embedding, licensing); S1 now has basic standard parts and history, but selection/IME, natural history and shared editor layout remain incomplete. S2 launcher/storage and initial single-page PDF are implemented provisionally; recovery UI pending. S3 insertion toolbar is preliminary; insertion cursor/IL and all subsequent stages remain open. No release criteria are waived.
