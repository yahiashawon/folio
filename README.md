# Folio

[![CI](https://github.com/yahiashawon/folio/actions/workflows/ci.yml/badge.svg)](https://github.com/yahiashawon/folio/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/yahiashawon/folio?sort=semver)](https://github.com/yahiashawon/folio/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

A calm, focused PDF reader and annotator for Windows — built with WPF on .NET 10 and the open-source PDFium engine, with a Fluent (Windows 11) interface.

**Developed by** Md Yahia Shawon — [yhshawon10@gmail.com](mailto:yhshawon10@gmail.com) · [yahiashawon@ihep.com](mailto:yahiashawon@ihep.com) · [GitHub](https://github.com/yahiashawon)

> **Open source** under the [MIT License](LICENSE). Folio is an independent application and is not affiliated with, or derived from, Adobe Acrobat.

## Screenshots

| Reading view | Annotations |
| --- | --- |
| ![Folio reading view](docs/screenshots/reader.png) | ![Highlight, underline, and sticky note on a page](docs/screenshots/annotations.png) |

## Highlights

- **Open source** — released under the MIT License; the complete source code lives in this repository.
- **Fluent shell** — Mica window, tabs in the title bar, command bar, collapsible sidebar (Outline and Thumbnails), status bar, toast notifications, light / dark / follow-system themes, per-monitor DPI awareness, reduced-clutter welcome screen with recent files.
- **Fast, accurate rendering** — PDFium with tiled, cached page rendering, smooth zoom (buttons, slider, presets, `Ctrl` + wheel around the pointer, and marquee zoom with `Z`), Fit width / Fit page / Actual size, view rotation, and high-quality printing (page ranges, copies, 2–16-up N-up, and booklet imposition).
- **Comfortable reading** — page layouts (Continuous, Single page, Two pages, Two pages with cover), a full-screen Read mode, hands-free Auto-scroll, Read Aloud with Windows speech voices that highlights and follows the spoken word across pages, and Back / Forward history that restores pages, scroll positions and zoom levels.
- **Reading tools** — text selection and copy, full-document search with highlighted hits and snippets (match case, whole words, all open documents, bookmarks, and a persistent Results tab), clickable internal links and web links, and outline navigation that lands on the exact destination point.
- **Annotation tools** — highlight, underline, strikeout, ink (freehand drawing with colour and stroke-width palettes), typewriter (FreeText with colour, size and line breaks), stamps (a palette of ready-made labels), sticky notes, and eraser. Right-click any annotation to edit its text, recolour it in place (colour submenu), or delete it. Unlimited undo/redo per tab, dirty-state tracking, and native PDF annotations that survive save and reopen.
- **Form filling** — click AcroForm text fields, checkboxes, radio buttons and choice lists to fill them in; values and appearances are saved back into the PDF. Signature fields are not supported and say so.
- **Page operations** — right-click a thumbnail to rotate a page clockwise / counter-clockwise (persisted in the file), move it up or down, insert a blank page before or after it, extract selected pages to a new PDF, or delete it after a confirmation prompt. The More menu adds **Insert pages from file…** (pick a page range and where it lands) and **Merge PDF…** (append the pages of one or more files, with password prompts for protected sources).
- **Export and attachments** — export the text of all or a page range to `.txt`, or export pages as PNG / JPEG images at 72–600 DPI with annotations baked in; view, add, extract and remove embedded file attachments from the More menu.
- **Real PDF documents** — open password-protected files, respect permission restrictions, save in place (with automatic `.folio-backup`) or save a copy under a new name.
- **Multiple tabs, one window** — open several documents at once, switch with `Ctrl+Tab`, close with a save / discard / cancel prompt for unsaved changes. Opening another PDF while Folio is running forwards it to the existing window as a new tab.
- **Installable** — per-user installer (no admin rights) shipping a single self-contained `Folio.exe`, Start Menu shortcut, optional desktop shortcut, optional `.pdf` association, and a clean uninstaller.

## Install

Download the latest **`Folio-Setup-<version>.exe`** from
[GitHub Releases](https://github.com/yahiashawon/folio/releases/latest) and run it.
Each release also provides the standalone single-file `Folio.exe` and `SHA256SUMS.txt`.

To install a copy you built locally:

```
dist\Folio-Setup-1.1.0.exe
```

- Installs to `%LocalAppData%\Programs\Folio` for the current user.
- Creates a **Start Menu** shortcut; optionally a **Desktop** shortcut.
- Optionally associates `.pdf` files with Folio (registers Folio as a handler in the current user's profile; also appears under Windows *Open with* / *Default apps*).
- Registers an uninstall entry in *Settings → Apps → Installed apps* (or *Add or remove programs*). Settings and recent files live in `%LocalAppData%\Folio` and are intentionally kept when uninstalling.
- The application itself is one self-contained executable (`Folio.exe`); the .NET runtime, WPF and the native PDFium engine are bundled inside it, so no separate DLLs need to be installed. `LICENSE.txt` and the bundled third-party notices are installed alongside it.
- The setup wizard shows the MIT License agreement before installing.

Unattended install / uninstall:

```powershell
Folio-Setup-1.1.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART [/TASKS="desktopicon,pdfassoc"]
& "$env:LOCALAPPDATA\Programs\Folio\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
```

## Build from source

Requirements:

- .NET 10 SDK (Windows)
- Inno Setup 7 (or 6) — only needed to compile the installer

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1
```

The script runs the test suite, publishes a self-contained single-file `win-x64` build (`artifacts\publish\Folio.exe`), and compiles `installer\Folio.iss` into `dist\Folio-Setup-<version>.exe`. Options: `-SkipTests`, `-SkipInstaller`, `-IsccPath <path>`, `-Configuration Debug`.

Every push and pull request is built, tested, and packaged by GitHub Actions (`.github/workflows/ci.yml`). Pushing a `v*` tag runs the release workflow, which builds the installer and publishes it with `Folio.exe` and SHA-256 checksums; see [RELEASING.md](RELEASING.md) for the step-by-step process.

Run from a development build:

```powershell
dotnet build src\PdfReader.App
dotnet test tests\PdfReader.Tests
```

## Keyboard shortcuts

| Action | Shortcut |
| --- | --- |
| Open / Save / Save a copy / Print | `Ctrl+O` / `Ctrl+S` / `Ctrl+Shift+S` / `Ctrl+P` |
| Close tab / Next tab / Previous tab | `Ctrl+W` / `Ctrl+Tab` / `Ctrl+Shift+Tab` |
| Find, then next / previous hit | `Ctrl+F`, `Enter` / `Shift+Enter` or `F3` / `Shift+F3` |
| Go to page / Document properties | `Ctrl+G` / `Ctrl+D` |
| Zoom in / out, Actual size, Fit width, Fit page | `Ctrl++` / `Ctrl+-`, `Ctrl+1`, `Ctrl+2`, `Ctrl+0` |
| Zoom around the pointer / Marquee zoom tool | `Ctrl` + mouse wheel / `Z` |
| Go back / forward in view history | `Alt+Left` / `Alt+Right` |
| Rotate view clockwise / counter-clockwise | `Ctrl+R` / `Ctrl+Shift+R` |
| Read mode (full screen) / Auto-scroll | `Ctrl+L` / `Ctrl+Shift+H` |
| Read aloud from selection or current page (pause / resume) | `Ctrl+Shift+V` |
| Undo / Redo / Copy selection | `Ctrl+Z` / `Ctrl+Y` / `Ctrl+C` |
| Tools: Select, Hand, Highlight, Underline, Strikeout, Ink, Note, Erase | `V`, `H`, `M`, `U`, `S`, `P`, `N`, `E` |
| Tools: Typewriter, Stamp, Form | `T`, `K`, `F` |
| Pan with any tool | Hold `Space` and drag, or middle-drag |
| Scroll / page / arrows | Wheel, `Page Up` / `Page Down`, `↑` `↓`, `Home` / `End`, `Ctrl+Home` / `Ctrl+End` |
| Stop reading aloud, auto-scroll or read mode; close find; back to Select tool; close dialog | `Esc` |
| Keyboard shortcuts help | `F1` |

Typewriter text: drag a box with `T`, or click the page to place a default-size box. In the text dialog `Enter` starts a new line and `Ctrl+Enter` saves. Click a typewriter box or note with the Select tool to edit it. Right-click an annotation for **Edit**, **Colour** (submenu with swatches) and **Delete**; right-click a thumbnail for the page operations above.

## Project layout

```
.github/                  CI and release workflows, issue templates, Dependabot
docs/screenshots/         Screenshots used in this README
src/PdfReader.Core/       PDF engine wrapper (PDFium P/Invoke, worker thread, models, annotations, forms, page ops, save)
src/PdfReader.App/        WPF application (Fluent shell, DocumentView, dialogs, print, services)
tests/PdfReader.Tests/    xUnit tests against the core engine and PDF fixtures
tests/fixtures/           Sample PDFs (report, brochure, rotated, encrypted/restricted)
installer/Folio.iss       Inno Setup installer script
tools/build.ps1           Test → publish (single file) → package pipeline
tools/folio-ui.ps1        UI-automation helpers used during manual QA
third_party/pdfium/       PDFium binaries and license notices (BSD-3-Clause and dependencies)
assets/                   Application icon and logo
CHANGELOG.md              Release notes
CONTRIBUTING.md           How to contribute
SECURITY.md               How to report vulnerabilities privately
RELEASING.md              Release and private-to-public checklist
LICENSE                   Project license (MIT)
```

## Tests

`tools\build.ps1` runs 22 xUnit tests covering rendering, text extraction and search, outlines/links/forms, rotated pages, encryption and permissions, annotation round-trips (markup, ink colour and geometry, notes under save/reopen/second save), typewriter text add/edit/recolour, stamps (linked label + frame pair), in-place recolouring of markup and ink, AcroForm filling that survives save, page operations (insert blank, move, persistent rotate, delete), page-operation guards and extraction, Save As leaving the original untouched, N-up and booklet imposition, text export with Windows line endings, inserting pages from another file and appending all pages, adding/listing/extracting/replacing/removing attachments and persisting them, and page-image rendering at export scales.

## Known limitations

- **Signatures**: digital signature fields cannot be filled or created in Folio; clicking one shows a notice. XFA forms are shown in their rendered form and are not fillable.
- **Form field appearance**: after a text field is edited, PDFium regenerates its appearance, which can drop custom borders or backgrounds defined by the original form author (the field value and standard styling are preserved). Other third-party widget appearances are displayed as authored.
- **Stamps**: Folio stamps are native Ink + FreeText annotation pairs sharing a reference, not certified or encrypted signature stamps. Once placed, a stamp can be deleted (as a pair) but not moved, resized, edited or recoloured in place — delete it and place a new one instead.
- **Typewriter layout**: multi-line text relies on PDFium's appearance generation. Word wrapping is automatic inside the box, but very long text may not auto-shrink to fit; use a larger box or edit the text if it overflows.
- **Page operations and history**: rotating a page keeps undo history; inserting, moving, deleting and extracting clear the annotation undo history for that tab. Extraction writes a new PDF and never modifies the open document.
- **Permissions**: annotations, form filling and page operations are disabled when the PDF's security settings do not permit them.
- **Read aloud and export**: Read aloud uses the Windows SAPI voices installed on the machine and the default audio output; pages without a text layer (scans) are skipped and need OCR (planned for v2.1). Image export renders through PDFium at 72–600 DPI and writes PNG or JPEG files into a folder you choose.
- **Printing**: N-up and booklet imposition are applied to vector pages before handing the job to the Windows print dialog; a physical or virtual printer must be installed.

## Contributing

Contributions are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md). Please report
security issues privately as described in [SECURITY.md](SECURITY.md), and see
[RELEASING.md](RELEASING.md) for how versions are tagged and published.

## Author

Folio is designed and developed by **Md Yahia Shawon**.

- Email: [yhshawon10@gmail.com](mailto:yhshawon10@gmail.com) · [yahiashawon@ihep.com](mailto:yahiashawon@ihep.com)
- GitHub: [@yahiashawon](https://github.com/yahiashawon)
- Affiliation: Institute of High Energy Physics, Chinese Academy of Sciences

## License

Folio is open-source software released under the [MIT License](LICENSE).

Copyright © 2026 Md Yahia Shawon.

Bundled third-party components remain under their own licenses as listed below.

## Third-party software

- **PDFium** — BSD-3-Clause; binaries from pdfium-binaries. License notices ship in `licenses\` next to the installed executable and in `third_party\pdfium\`.
- **WPF-UI** — MIT.
- **.NET 10 / WPF** — MIT.
