# Checkpoint 05d — bounded dimension controls

Development code, not V1.0-pre1. README and BASIC_DESIGN remain the requirements.

## Run on Windows

Install the .NET 10 SDK:

```powershell
dotnet run --project src/Writure.Desktop
dotnet test tests/Writure.Tests
```

Checkpoint 01 commit 542d65d passed GitHub Actions on Windows, Linux and macOS (run 47113050060). Checkpoint 02 commit a3c617f passed GitHub Actions on Windows, Linux and macOS (run 47113732088). Checkpoint 03 commit 00b57fe passed GitHub Actions on Windows, Linux and macOS (run 47114465606). Checkpoint 04 commit 9b05155 passed all three CI jobs (run 47115352735). Checkpoint 05 commit eb7ce6f passed all three CI jobs (run 47116270874). Checkpoint 05b final fix b22e969 passed all three CI jobs (run 47117382677). Checkpoint 05c final fix a5ed1ff passed GitHub Actions on all three OSes (run 47118390949). Windows interactive testing is not yet performed.

## Editing

A single scrollable white working surface begins at A4 size (96 DIP/inch). It expands for long content; it is not yet pagination or a print-accurate layout engine. Each body/heading part has stable ID and independent text, with native multiline input and visible selection. Toolbar commands insert after the selected part, change type, delete, undo/redo. Ctrl+Z/Ctrl+Y/Ctrl+Shift+Z are routed to Core history. Text history is per observed text change, not grouped into natural typing units yet. Undo after saving can restore the saved content without a dirty indicator; revision numbers still increase.

The exact sequential body input '#' then '# ' converts to a heading. Paste of longer strings is literal; a paste completing that exact sequence may convert. Existing text is not parsed automatically. IME commit/cancel interaction, native caret and key routing must be verified on Windows; the native TextBox is the current input backend, not a custom renderer.

## Publication checkpoint

Core Layout defines point-based A4 (210 x 297 mm), 20 mm margins, standard body/heading styles, grapheme-based wrapping and immutable positioned text commands. Infrastructure uses SkiaSharp 2.88.9 (matching the minimum dependency of Avalonia.Skia 11.3.0) to measure and draw with the same font face. A modal publication preview freezes the current revision, including unsaved edits, and the PDF export uses that exact prepared layout. The editor remains a native-input working surface, not the same layout yet; its visual line breaks may differ.

The single-page layout refuses overflow instead of clipping. Empty input placeholders never print. CRLF/CR are normalized and tabs expand to four spaces in publication only. The current direct-draw implementation intentionally restricts output to basic Latin, common Japanese character ranges and selected punctuation; unsupported shaping, emoji, combining marks and missing glyphs fail visibly without changing the document. Full shaping, Japanese line-breaking/kinsoku, font persistence/embedding rights, PDF text extraction, DPI and fidelity remain to be validated. Installed fonts are used, not distributed. Different environments may choose different fonts. PDF is written to a same-directory temporary file, checked for header and EOF, and only then replaces the destination. This is not full PDF validation or a guarantee of atomicity on all file systems. Publication is synchronous at this checkpoint.

## Intelligence Layout (initial vertical prototype)

The editor exposes insertion gaps before, between and after flowing parts. Each gap has a + menu for body and heading. Each part has a separate drag handle, so normal text selection is not used for dragging. IL ON reorders flowing parts by crossing the centers of neighboring variable-height rows, with a small hysteresis band and support for crossing multiple rows in one pointer event. The live permutation is transient; release commits one revision/undo entry, and Esc or pointer capture loss cancels. Revision validation rejects a stale drag.

IL OFF shows a free-placement outline while dragging, and on release stores fixed x/y coordinates and width relative to the printable area's top left (points). A newly fixed part has an initial 180 pt width. Fixed parts are overlays in document order, do not consume flow space, and may overlap intentionally. The IL toggle is session-only and does not move or convert anything; a fixed part can be explicitly returned to flow. Both preview and PDF honor fixed coordinates and refuse nonempty text that cannot fit. The editing surface still has native TextBoxes and insertion handles, so its precise text metrics differ from publication. Free-placement height and overlap feedback, drag auto-scroll, horizontal/multi-page IL, z-order controls, placement resizing and interactive Windows validation remain pending.

## Custom templates

The Part Editor registers a named fixed-size root (points) and ordered text/rectangle children with numeric x/y/width/height, RGB color, font size and bold. Fixed text and named editable fields are separate. Numeric edits are applied explicitly; preview uses the draft canvas. Reorder buttons change z-order. Registration validates unique names and IDs, positive bounds and containment. Closing the dialog without registration does not mutate the project. The + insertion menu includes registered definitions, instances use stable definition/version and independent field values. Core history includes both definitions and instances. Publication uses ordered rectangle and text commands, checks text overflow without truncation, and includes actual field text in font coverage checks. The existing editor still has UI-specific metrics. Checkpoint 05b adds PNG/JPEG image elements (aspect-fit), live preview for valid numeric/format changes, font-size slider synchronization, and direct move/resize of the selected element using an outline and lower-right handle. Pointer release commits the draft geometry; Escape/capture loss cancels. A template draft uses in-memory image bytes, with import only on registration. Images use normalized PNG content hashes, kept in assets/<sha256>.png; assets are bounded and deduplicated, never overwritten. Cancelled drafts do not write assets. Failed registration after a successful asset write or undo may leave an unreferenced asset; cleanup is deferred to protect historical generations. Missing/corrupt images display a placeholder in editing and block publication; unrelated existing-document edits remain saveable. Existing image caches may show an earlier decoded copy until the window is reopened; publication revalidates bytes. Image import supports nonanimated, non-EXIF-rotated PNG/JPEG only (32 MiB / 8 million pixels each; bounded cache and publication totals). No user image files are redistributed by Writure itself.

Checkpoint 05c adds four text sizing modes: Manual (fixed dimensions; overflow rejected), ShrinkToFit (fixed dimensions, reduce font in deterministic 0.25 pt steps down to the configured minimum), WrapGrow (fixed width, expand height), and FreeWidth (expand width up to the configured limit and printable width, then wrap and grow vertically). All use the same Core measurement algorithm. Root size grows to contain children; rectangles exactly matching the original root expand with it; previously separate elements that would newly overlap cause an explicit diagnostic, with no automatic repositioning. Previously intentional overlaps remain allowed. Fixed placement retains its configured root width; expansion beyond the remaining paper height fails. The working editor updates native controls in place when adaptive sizing succeeds, while preserving the last valid dimensions and input text on failure. The draft preview applies measured geometry but its drag outline shows design-time bounds. Actual native input metrics can still differ from publication. Sizing is synchronous, with provisional 6–72 pt font limits, 480 pt maximum configured width, and 100,000 characters per measured field. Page splitting remains pending.

Checkpoint 05d adds bidirectionally synchronized numeric fields and sliders for root and child widths/heights, minimum font size and free-width maximum. Root sliders cannot shrink past existing child bounds; child sliders cannot grow beyond the root or the configured maximum width. Mode-specific sliders are disabled outside their mode. Invalid typed values are reported rather than silently clamped, and the entire candidate definition is validated before the selected child is replaced. Preview uses the last valid geometry when a draft cannot be measured. The new controls still require Windows interactive validation.

Richer image editing, asset replacement/recovery UI, named triggers, definition version updates, and Windows interactive validation remain pending. Invalid draft edits do not replace the last valid preview; switching selection may discard an invalid field value.

## Storage format 6 (development)

The entry file contains formatVersion, projectId and generation (GUID N format). Generation documents/document.json contains projectId, name, revision and an ordered parts array (id, kind numeric 0 body / 1 heading, text, optional placement with x/y/width in points). Invalid or duplicate IDs and unknown kinds are rejected. Snapshots are immutable; generation verification compares content structurally.

Format 1 opens in memory as one literal body with a deterministic ID (project ID); explicit save writes format 6 and preserves the original generation. It does not rewrite the old document or interpret Markdown. Format 2 opens with all existing IDs and literal text, with flowing placement by default. Explicit save migrates to 6 and preserves the prior generation. Format 3 opens with existing placements intact. Format 4 adds templateDefinitions and optional template/fieldValues per part. Format 4 opens without images; format 5 adds optional imageId references. Format 5 opens with manual sizing; format 6 adds optional sizing, minimumFontSize and maximumWidth. Older binaries cannot open a format 6 entry. There is no automatic downgrade.

The existing generation save, exclusive file handle, recent-index independence, and old-generation retention remain. No pruning/recovery UI or hostile-filesystem/power-loss guarantee. Save is synchronous.

## Manual Windows validation pending

1. Create a project with a Japanese name, edit a body, convert # + space, add a second body, type Japanese using IME, convert/cancel, paste multiline text.
2. Test focus, caret, Enter/Delete, changing types, insert/delete, undo/redo, keyboard shortcuts and unsaved close.
3. Save/reopen and confirm text, part order, ID and styles; open a version 1 project and save without losing text.
4. Try a duplicate name, missing project, corrupt index, unknown version, competing writer and unwritable location.
5. Insert at first/middle/last gaps. Drag across variable-height parts in IL ON, reverse direction, release and undo; cancel with Esc and pointer capture loss. Toggle OFF without moving; drag a part to a fixed location, save/reopen, compare preview/PDF, return to flow and undo.
6. Inspect A4 surface at multiple DPI settings. Open publication preview and export PDF; compare page size, Japanese glyphs, selectable text, line positions, and missing-font/overflow handling. Confirm a failed export does not replace an existing PDF.

S0 remains open (Windows IME/DPI, Japanese PDF extraction/embedding, licensing); S1 now has basic standard parts and history, but selection/IME, natural history and shared editor layout remain incomplete. S2 launcher/storage and initial single-page PDF are implemented provisionally; recovery UI pending. S3 has initial insertion gaps, vertical IL, free-placement overlay and undo; interactive validation and refinements remain open. S4 has text/rectangle/image elements, direct geometry editing, live numeric preview and reuse; adaptive sizing is now implemented provisionally; interactive validation remains open. S5–S7 remain open. No release criteria are waived.
