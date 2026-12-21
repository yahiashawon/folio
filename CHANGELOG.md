# Changelog

All notable changes to Folio are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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

[Unreleased]: https://github.com/yahiashawon/folio/compare/v1.1.0...HEAD
[1.1.0]: https://github.com/yahiashawon/folio/releases/tag/v1.1.0
[1.0.0]: https://github.com/yahiashawon/folio/releases/tag/v1.0.0
