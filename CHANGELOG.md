# Changelog

All notable changes to Folio are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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

[Unreleased]: https://github.com/yahiashawon/folio/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/yahiashawon/folio/releases/tag/v1.0.0
