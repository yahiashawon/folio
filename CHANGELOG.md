# Changelog

All notable changes to Folio are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.2.0] - 2026-12-22

Comments & review workflow plus Fill & Sign.

### Added

- **Comments panel** — a fourth sidebar tab, **Comments**, lists every comment, mark, stamp, signature and reply across the document. Sort by page, date (newest first), author, type or review status, and filter by author, text, type, status or page (`page 3`, `p. 3`). Selecting a row jumps to that page and pins a highlight around the annotation; replies are indented under their thread with a reply count beside the root. The empty state explains how to add the first comment.
- **Replies** — right-click any comment, highlight, text markup, note, text box or ink annotation and choose **Reply…** (`Ctrl+Enter` posts). Replies are saved in the PDF as hidden Text annotations linked to their parent by reference (`/Subj (Reply)`, `/FolioParent`, `/NM reply-…`, `/Contents`, `/T`, `/M`), so they thread in the Comments panel and never draw on the page or print. Nested reply chains are shown under the same root.
- **Review status** — each comment can be marked **Accepted**, **Rejected**, **Completed** or **Cancelled** (or cleared back to no status) from the context menu's **Set status** submenu. Status is stored in Acrobat-compatible `/State` + `/StateModel` keys (Folio writes `StateModel /Review`; cleared comments use `State /None` + `StateModel /Marked` and show no status) along with a fresh `/M`. The status appears in the Comments row, can be searched, and drives the "By status" sort. Changing status never alters a comment's appearance or print output.
- **Thread-aware delete and undo/redo** — deleting a comment that has replies removes the whole thread (the menu states how many replies will be removed); undo restores the root, every reply and their review statuses with their original references intact, and redo removes them again. Replies, status changes and signatures all participate in per-tab Undo/Redo.
- **Fill & Sign palette** — a new toolbar button opens a compact palette with **Add text** (typewriter), sign marks (**Check**, **Cross**, **Dot**), **Initials…**, **Signature…**, **Manage signatures…** and an ink colour row. Check, Cross and Dot are ready-made vector marks placed with a click or a drag just like signatures. The palette is explicit that signatures and marks are drawn ink on this computer, not cryptographic digital signatures.
- **Signature pad** — create a signature or initials by drawing with the mouse, pen or touch (InkCanvas with **Undo stroke** and **Clear**), or by typing a name and picking a script font (Segoe Script, Lucida Handwriting, Ink Free, Brush Script MT). Choose black, blue or red ink. Typed names are converted from glyph outlines into ink strokes so drawn and typed signatures share one local store. Saved signatures live only on this computer in `%LocalAppData%\Folio\signatures.json`, and **Manage signatures…** lists them with a preview and lets you delete any of them.
- **Place signatures and marks on the page** — after picking a signature or mark, click the page to place it at a default size (46 pt tall, keeping its aspect ratio) or drag a box to size it; a dashed preview shows the signature fitted inside the box while dragging. Signatures are saved as native Ink annotations with `/Subj (Signature)`, `/NM sig-…` and the profile name in `/Contents`, so other PDF readers display them, they survive save and reopen, and they appear in the Comments panel as Signature entries.
- **Signature form fields** — clicking a signature field with the Form tool now opens the signature picker and places the chosen signature as drawn ink fitted inside the widget rectangle. Plain ink doodles are not classified as signatures.
- **Annotation context menu** — new **Reply…** and **Status** submenu entries, plus clearer delete labels for stamps, replies and threads (for example "Delete thread (2 replies)").

### Changed

- Sidebar tabs now fit four entries (Outline, Pages, Results, Comments) in the same compact strip.
- The radio-pill control honours its `Padding` setting, so compact tab labels fit cleanly.

### Notes

- Signatures placed in Folio are visual ink: Folio does not create or validate cryptographic digital signatures, and it does not certify documents. Use a dedicated signing tool when a legally binding digital signature is required.

## [1.1.0] - 2026-12-21

Reader power pack — the reading experience now matches a full-featured desktop PDF reader.

### Added

- **Page layouts** — Continuous (the default), Single page, Two pages, and Two pages with cover, switchable from the More menu, View menu or Settings, with Fit width / Fit page aware of the layout.
- **Read mode** (`Ctrl+L`) — full-screen reading with the toolbar, sidebar and status bar hidden; `Esc` or the on-screen hint leaves it.
- **Auto-scroll** (`Ctrl+Shift+H`) — hands-free continuous scrolling at an adjustable speed; any manual scroll, `Esc` or a second press stops it.
- **Read aloud** (`Ctrl+Shift+V`) — speaks the selected text or the current page onward with an installed Windows speech voice, highlights the word being spoken, scrolls to keep it in view and continues across pages. Press again to pause or resume; `Esc` stops. Speed, voice and volume live in Settings.
- **History navigation** — Back and Forward toolbar buttons and `Alt+Left` / `Alt+Right` return to earlier pages, scroll positions and zoom levels, including marquee zooms.
- **Marquee zoom** (`Z`) — drag a rectangle on a page to zoom into it.
- **Find improvements** — match case, whole words, search across all open documents, include bookmark titles, a persistent Results tab, and `F3` / `Shift+F3` next/previous navigation.
- **Document assembly** — Insert pages from another PDF (choose the page range and where to place them) and Merge PDFs (append the pages of one or more files, with password prompts for protected sources).
- **Export** — save the text of all or a page range to a plain-text `.txt` file, or export pages as PNG or JPEG images at 72, 150, 300 or 600 DPI, optionally with annotations and markup baked in.
- **Attachments** — view, add, extract and remove embedded file attachments from the More menu (`Attachments…`).
- **Print options** — choose the page range, copy count, N-up pages per sheet (1, 2, 4, 6, 9, 16), booklet imposition, and page order before the Windows print dialog.
- **New shortcuts and help** — `F1` opens the full keyboard shortcut reference; the Settings dialog gains page-layout, auto-scroll, speech voice, rate and volume controls.

### Changed

- Fit width and Fit page now account for two-page layouts and single-page mode, re-rendering tiles at the new scale instead of reusing stale renders.
- Starting a new zoom, layout or history jump bumps the render epoch and clears stale tiles before re-rendering, so pages never appear at a previous zoom.

### Fixed

- Opening the app in a previous zoomed or single-page state no longer leaves tiles rendered at the wrong zoom.
- `Alt+Left` / `Alt+Right` history shortcuts are recognised on Windows (`Key.System` handling).
- Read Aloud discards stale word-progress events from a cancelled utterance so the highlight always follows the current speech.

## [1.0.0] - 2026-12-21

First public release.

### Added

- Fluent Windows 11 shell built with WPF on .NET 10 and WPF-UI: Mica window, tabs in the title bar, command bar, collapsible sidebar (Outline and Thumbnails), status bar, toast notifications, light / dark / follow-system themes, per-monitor DPI awareness, and a welcome screen with recent files.
- Fast tiled PDF rendering with PDFium: cached pages, smooth zoom (buttons, slider, presets, `Ctrl` + wheel around the pointer), Fit width / Fit page / Actual size, view rotation, and 200 DPI printing with page ranges.
- Reading tools: text selection and copy, full-document search with highlighted hits and snippets, clickable internal and web links, and outline navigation that lands on the exact destination point.
- Annotation tools: highlight, underline, strikeout, ink (colour and stroke-width palettes), typewriter (FreeText with colour, size and line breaks), stamps (ready-made labels), sticky notes, and eraser. Right-click any annotation to edit its text, recolour it in place, or delete it. Unlimited undo/redo per tab and native PDF annotations that survive save and reopen.
- Form filling for AcroForm text fields, checkboxes, radio buttons, and choice lists, with values and appearances saved back into the PDF.
- Page operations from the thumbnail context menu: rotate pages clockwise / counter-clockwise (persisted in the file), move pages up or down, insert blank pages before or after, extract selected pages to a new PDF, and delete pages with confirmation.
- Robust document handling: open password-protected PDFs, respect permission restrictions, save in place with an automatic `.folio-backup`, or save a copy under a new name.
- Multiple tabs in one window, with save / discard / cancel prompts for unsaved changes. Launching Folio with another PDF while it is running forwards the file to the existing window as a new tab.
- Per-user installer (no administrator rights required) shipping a single self-contained `Folio.exe`, Start Menu shortcut, optional desktop shortcut, optional `.pdf` association, MIT license page, and a clean uninstaller.
- Open-source project infrastructure: MIT License, contributor and security guides, CI workflow, and a tag-driven release workflow that builds the installer, `Folio.exe`, and SHA-256 checksums.

[Unreleased]: https://github.com/yahiashawon/folio/compare/v1.2.0...HEAD
[1.2.0]: https://github.com/yahiashawon/folio/releases/tag/v1.2.0
[1.1.0]: https://github.com/yahiashawon/folio/releases/tag/v1.1.0
[1.0.0]: https://github.com/yahiashawon/folio/releases/tag/v1.0.0
