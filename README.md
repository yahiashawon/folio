# Folio

[![CI](https://github.com/yahiashawon/folio/actions/workflows/ci.yml/badge.svg)](https://github.com/yahiashawon/folio/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/yahiashawon/folio?sort=semver)](https://github.com/yahiashawon/folio/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

A calm, focused PDF reader, annotator and document toolkit for Windows — built with WPF on .NET 10 and the open-source PDFium engine, with a Fluent (Windows 11) interface.

**Developed by** Md Yahia Shawon — [yhshawon10@gmail.com](mailto:yhshawon10@gmail.com) · [yahiashawon@ihep.com](mailto:yahiashawon@ihep.com) · [GitHub](https://github.com/yahiashawon)

> **Open source** under the [MIT License](LICENSE). Folio is an independent application and is not affiliated with, or derived from, Adobe Acrobat.

## Screenshots

| Reading view | Annotations |
| --- | --- |
| ![Folio reading view](docs/screenshots/reader.png) | ![Highlight, underline, and sticky note on a page](docs/screenshots/annotations.png) |

| Comments & review | Fill & Sign |
| --- | --- |
| ![Threaded comments with replies and review status](docs/screenshots/comments.png) | ![Typed signature preview in the signature pad](docs/screenshots/fill-sign.png) |

| Security & permissions | Digital signature validation |
| --- | --- |
| ![Password and permissions dialog with encryption and permission options](docs/screenshots/protect.png) | ![Validation result for a CMS digital signature](docs/screenshots/sign-validation.png) |

| Preflight / PDF-A | Recognize text (OCR) |
| --- | --- |
| ![Preflight / PDF-A report and repair dialog](docs/screenshots/preflight.png) | ![OCR language and page selection dialog](docs/screenshots/ocr.png) |

## Highlights

- **Open source** — released under the MIT License; the complete source code lives in this repository.
- **Fluent shell** — Mica window, tabs in the title bar, command bar, collapsible sidebar (Outline, Thumbnails, Results and Comments), status bar, toast notifications, light / dark / follow-system themes, per-monitor DPI awareness, reduced-clutter welcome screen with recent files.
- **Fast, accurate rendering** — PDFium with tiled, cached page rendering, smooth zoom (buttons, slider, presets, `Ctrl` + wheel around the pointer, and marquee zoom with `Z`), Fit width / Fit page / Actual size, view rotation, and high-quality printing (page ranges, copies, 2–16-up N-up, and booklet imposition).
- **Comfortable reading** — page layouts (Continuous, Single page, Two pages, Two pages with cover), a full-screen Read mode, hands-free Auto-scroll, Read Aloud with Windows speech voices that highlights and follows the spoken word across pages, and Back / Forward history that restores pages, scroll positions and zoom levels.
- **Reading tools** — text selection and copy, full-document search with highlighted hits and snippets (match case, whole words, all open documents, bookmarks, and a persistent Results tab), clickable internal links and web links, and outline navigation that lands on the exact destination point.
- **Annotation tools** — highlight, underline, strikeout, ink (freehand drawing with colour and stroke-width palettes), typewriter (FreeText with colour, size and line breaks), stamps (a palette of ready-made labels), sticky notes, and eraser. Right-click any annotation to reply, edit its text, recolour it in place (colour submenu), set a review status, or delete it. Unlimited undo/redo per tab, dirty-state tracking, and native PDF annotations that survive save and reopen.
- **Comments & review** — a dedicated **Comments** sidebar tab lists every comment, mark, stamp, signature and reply across the document, threads replies under their root, and sorts by page, date (newest first), author, type or review status; search filters by text, author, type, status or page. Replies are saved as hidden PDF annotations that thread under their parent and never print. Review statuses (**Accepted**, **Rejected**, **Completed**, **Cancelled**, or cleared) are stored in Acrobat-compatible `/State` + `/StateModel` keys. Deleting a commented thread removes its replies too, and Undo restores the whole thread with its statuses and links.
- **Fill & Sign** — a compact palette for signing and marking: add text, place **Check / Cross / Dot** marks, and create signatures or initials by drawing with mouse, pen or touch or by typing a name in a script font (black, blue or red ink). Signatures and marks are placed by clicking or dragging on the page, with a live preview while dragging, and saved as native Ink annotations. Clicking a signature form field places the chosen signature inside it. Saved signatures stay on this computer in `%LocalAppData%\Folio\signatures.json` and can be deleted from **Manage signatures…**.
- **Pro tools (2.0, fully offline)** - a **Pro tools** submenu in the More menu adds password security and permissions, CMS digital signatures with DocMDP certification plus offline validation, permanent redaction, text-line editing and image replacement, on-device Windows OCR, preflight / PDF-A repair, accessibility auditing with auto-tagging, document compare, form authoring and a sandboxed form JavaScript preview, XFA data editing, and CMYK conversion and separation plates. **Pages and document** (2.2) adds the page organizer, bookmark editor, document properties editor, headers & footers, watermarks and Bates numbering. See [Pro tools](#pro-tools) below.
- **Offline and large-document ready** - every feature runs on this computer: no accounts, telemetry, cloud storage, WebDAV or network requests. The Pro toolkit's PDF engine reads files lazily from disk, streams rewrites, encryption and incremental signing straight from disk to disk, and bounds render regions and tile caches, so documents with thousands of pages and very large embedded streams are not copied wholesale into memory. Editing tools reject PDFs above 2 GB with a clear message; if memory still runs out, Folio reports it and leaves the original file untouched.
- **Form filling** - click AcroForm text fields, checkboxes, radio buttons and choice lists to fill them in; values and appearances are saved back into the PDF. Signature fields accept a drawn signature as ink (see **Fill & Sign**).
- **Page operations** — right-click a thumbnail to rotate a page clockwise / counter-clockwise (persisted in the file), move it up or down, insert a blank page before or after it, extract selected pages to a new PDF, or delete it after a confirmation prompt. The More menu adds **Insert pages from file…** (pick a page range and where it lands) and **Merge PDF…** (append the pages of one or more files, with password prompts for protected sources).
- **Export and attachments** — export the text of all or a page range to `.txt`, or export pages as PNG / JPEG images at 72–600 DPI with annotations baked in; view, add, extract and remove embedded file attachments from the More menu.
- **Real PDF documents** — open password-protected files, respect permission restrictions, save in place (with automatic `.folio-backup`) or save a copy under a new name.
- **Multiple tabs, one window** — open several documents at once, switch with `Ctrl+Tab`, close with a save / discard / cancel prompt for unsaved changes. Opening another PDF while Folio is running forwards it to the existing window as a new tab.
- **Installable** — per-user installer (no admin rights) shipping a single self-contained `Folio.exe`, Start Menu shortcut, optional desktop shortcut, optional `.pdf` association, and a clean uninstaller.

## Pro tools

The **More** menu's **Pro tools** submenu groups the document-production tools. Tools that rewrite the document save in place through the normal backup / atomic-save path; if the document is encrypted they save it unencrypted (the toast says so), so re-apply **Password and permissions** afterwards. Cryptographic signing requires an unencrypted PDF.

| Tool | What it does |
| --- | --- |
| Organize pages | Reorder, rotate, duplicate, insert blank pages or delete pages in one plan applied to the whole document (moved content is not re-rendered; duplicates are deep copies with lazy streams). |
| Bookmarks | Add, update, delete and reorder outline entries with destination page, nesting level, bold/italic and open state; writes a standard `/Outlines` tree and removes it when the list is empty. |
| Edit document properties | Edit Title, Author, Subject, Keywords, Creator, Producer, CreationDate, ModDate and the document language (`/Lang`); empty fields are removed. |
| Headers & footers | Left/centre/right header and footer text with `{page}`, `{pages}`, `{date}`, `{time}`, `{title}`, `{filename}`, `{author}` and `{subject}` tokens, font size, margin, colour, bold, opacity and page range. |
| Watermark | Centred or tiled text with size, angle, colour, bold, opacity, page range and optional placement behind the content. |
| Bates numbering | Sequential prefix/number/suffix stamps with start number, zero-padded digits, six positions, size, margin, colour, bold, opacity and page range. |
| Password and permissions | Encrypt with AES-256 (revision 6), AES-128 or RC4-128 using an open password and a permissions (owner) password, choosing allowed printing, copying, editing, comments and annotations, form filling, accessibility, page assembly and high-quality printing. A blank open password applies permissions only. **Remove password security** decrypts the file. |
| Add digital signature | Fully offline CMS/PKCS#7 detached signature (`adbe.pkcs7.detached`, SHA-256) from a PFX/P12 file or a Windows Current User certificate (hardware-backed keys included). Optional visible field (signer name/time or a saved ink profile), reason, location, contact, and DocMDP certification level 1-3. The signing time is this computer's clock; no timestamp server is contacted. |
| Validate digital signatures | Offline check of the CMS digest, signer signature, Windows trusted chain, whole-document coverage / post-signing modification, certification level and any already-embedded RFC 3161 timestamp token. No network requests; revocation is not checked automatically. |
| Redact area | Drag a box on the page; after confirmation the text runs, image objects and annotations inside it are permanently removed from the saved PDF. |
| Edit text line | Replace a whole text line on the current page with standard Helvetica / Helvetica-Bold, preserving position, original colour and bold weight. |
| Images on this page | List image XObjects with size, filter, colour space and placement count; replace one with a PNG/JPEG/BMP/TIFF (up to 40 MP) or delete it. |
| Recognize text (OCR) | Run Windows on-device OCR on the current page, all pages or a range, adding an invisible searchable text layer. Requires a Windows OCR language pack. |
| Preflight / PDF-A check | Best-effort audit for encryption, XMP metadata, output intent, fonts, JavaScript and LZW streams; **Repair & save as PDF/A** removes encryption and actions, re-encodes LZW, embeds the Windows sRGB ICC output intent and writes XMP metadata. |
| Accessibility check | Audits language, display title, structure tree / tagging, figures and headings; **Auto-tag & save** tags text blocks into a `Document > Part > P` structure tree. |
| Compare with another PDF | Page-by-page text diff and low-resolution rendered pixel comparison against another PDF (password prompt supported). |
| Add / Remove form field | Draw a rectangle to create text fields, check boxes, drop-downs, list boxes and radio groups with initial values; remove a named field. |
| Form JavaScript | Run Acrobat-style form scripts in a local sandboxed engine against a field dictionary (`getField`, `event`, `AFSimple_Calculate`, ...) as a preview. |
| XFA form data | Edit the datasets XML fields of an XFA form and write them back; templates are preserved. |
| Convert colours to CMYK / Export separation plates | Operator-level DeviceCMYK conversion for vector/text colour, and single-ink preview plates written to a folder. |

## Install

Download the latest **`Folio-Setup-<version>.exe`** from
[GitHub Releases](https://github.com/yahiashawon/folio/releases/latest) and run it.
Each release also provides the standalone single-file `Folio.exe` and `SHA256SUMS.txt`.

To install a copy you built locally:

```
dist\Folio-Setup-2.2.0.exe
```

- Installs to `%LocalAppData%\Programs\Folio` for the current user.
- Creates a **Start Menu** shortcut; optionally a **Desktop** shortcut.
- Optionally associates `.pdf` files with Folio (registers Folio as a handler in the current user's profile; also appears under Windows *Open with* / *Default apps*).
- Registers an uninstall entry in *Settings → Apps → Installed apps* (or *Add or remove programs*). Settings and recent files live in `%LocalAppData%\Folio` and are intentionally kept when uninstalling.
- The application itself is one self-contained executable (`Folio.exe`); the .NET runtime, WPF and the native PDFium engine are bundled inside it, so no separate DLLs need to be installed. `LICENSE.txt` and the bundled third-party notices are installed alongside it.
- The setup wizard shows the MIT License agreement before installing.

Unattended install / uninstall:

```powershell
Folio-Setup-2.2.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART [/TASKS="desktopicon,pdfassoc"]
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

Typewriter text: drag a box with `T`, or click the page to place a default-size box. In the text dialog `Enter` starts a new line and `Ctrl+Enter` saves. Click a typewriter box or note with the Select tool to edit it. Right-click an annotation for **Reply…**, **Edit**, **Colour** (submenu with swatches), **Set status** and **Delete**; right-click a thumbnail for the page operations above. The **Fill & Sign** button on the command bar opens the sign and mark palette; the **Comments** tab in the sidebar shows, searches and sorts every comment, reply and signature in the document.

## Project layout

```
.github/                  CI and release workflows, issue templates, Dependabot
docs/screenshots/         Screenshots used in this README
src/PdfReader.Core/       PDF engine wrapper (PDFium P/Invoke, worker thread, models, save) plus PdfKit: parser, writer, security, CMS signatures, preflight, compare, forms, content editing
src/PdfReader.App/        WPF application (Fluent shell, DocumentView, Pro tools dialogs, print, services)
tests/PdfReader.Tests/    xUnit tests against the core engine and PDF fixtures
tests/fixtures/           Sample PDFs (report, brochure, rotated, encrypted/restricted)
installer/Folio.iss       Inno Setup installer script
tools/build.ps1           Test → publish (single file) → package pipeline
tools/folio-ui.ps1        UI-automation helpers used during manual QA
third_party/pdfium/       PDFium binaries and license notices (BSD-3-Clause and dependencies)
third_party/bouncycastle/ BouncyCastle license notice (MIT) for CMS/PKCS#7 and offline RFC 3161 token validation
third_party/jint/         Jint license notice (BSD-2-Clause) for the Form JavaScript sandbox
assets/                   Application icon and logo
CHANGELOG.md              Release notes
CONTRIBUTING.md           How to contribute
SECURITY.md               How to report vulnerabilities privately
RELEASING.md              Release and private-to-public checklist
LICENSE                   Project license (MIT)
```

## Tests

`tools\build.ps1` runs 57 xUnit tests. They cover rendering, text extraction and search, outlines/links/forms, rotated pages, encryption and permissions, annotation round-trips (markup, ink colour and geometry, notes under save/reopen/second save), typewriter text add/edit/recolour, stamps (linked label + frame pair), in-place recolouring of markup and ink, AcroForm filling that survives save, page operations (insert blank, move, persistent rotate, delete), page-operation guards and extraction, Save As leaving the original untouched, N-up and booklet imposition, text export with Windows line endings, inserting pages from another file and appending all pages, adding/listing/extracting/replacing/removing attachments and persisting them, page-image rendering at export scales, comment replies (hidden replies, parent references, nested threads and persistence), review statuses (normalisation, clearing and persistence), signature profiles (store round-trip, normalisation, built-in marks and geometry fitting), drawn signatures (subject, colour, strokes, persistence and `IsSignature` classification), and the Pro toolkit: text listing/editing with colour and bold retention, permanent redaction, OCR text layers, image listing/replacement/deletion, CMYK conversion and separation plates, accessibility auto-tagging, password encryption algorithms and re-encryption, visible/invisible/certified/two-signer CMS signatures, tamper detection (with PDFium still opening signed files), preflight validation and PDF/A repair, document compare, form authoring, the JavaScript sandbox, XFA editing, embedded-file extraction, save-transform encryption/decryption/redaction pipelines, large-document handling (rewriting, signing, validating and encrypting a 48 MB embedded stream byte-for-byte, and loading, rewriting and opening a 4,000-page PDF in PDFium), and the document tools: page plans (reorder, duplicate, blank pages, rotate, delete), extract/insert/split, headers/footers/watermark/Bates text in the saved PDF, display-space overlays on a rotated page, bookmark round-trip through PDFium's outline reader, metadata round-trip and clearing, and engines saves that accept a changed page count only when requested.

## Known limitations

- **Fill & Sign ink vs digital signatures**: signatures and initials created in Fill & Sign are stored only on this computer and placed as visual ink (an Ink annotation). They are **not** cryptographic digital signatures, do not certify or lock the document, and do not validate in signature panels. Signature fields can be filled with a drawn signature as ink; cryptographic signing is a separate Pro tool (**Add digital signature**) that writes a real CMS/PKCS#7 signature into an unencrypted PDF.
- **Comment replies and status**: replies are hidden Text annotations linked through Folio's `/FolioParent` reference (and shown indented in Folio's Comments panel); other PDF readers may display them as ordinary hidden notes or not thread them automatically. Review statuses are written to `/State` + `/StateModel` (`/Review`, or `/Marked` with `/None` when cleared).
- **Form field appearance**: after a text field is edited, PDFium regenerates its appearance, which can drop custom borders or backgrounds defined by the original form author (the field value and standard styling are preserved). Other third-party widget appearances are displayed as authored.
- **Stamps**: Folio stamps are native Ink + FreeText annotation pairs sharing a reference, not certified or encrypted signature stamps. Once placed, a stamp can be deleted (as a pair) but not moved, resized, edited or recoloured in place — delete it and place a new one instead.
- **Typewriter layout**: multi-line text relies on PDFium's appearance generation. Word wrapping is automatic inside the box, but very long text may not auto-shrink to fit; use a larger box or edit the text if it overflows.
- **Page operations and history**: rotating a page keeps undo history; inserting, moving, deleting and extracting clear the annotation undo history for that tab. Extraction writes a new PDF and never modifies the open document.
- **Permissions**: annotations, form filling and page operations are disabled when the PDF's security settings do not permit them.
- **Read aloud and export**: Read aloud uses the Windows SAPI voices installed on the machine and the default audio output; pages without a text layer (scans) are skipped, and can be given one with **Pro tools > Edit content > Recognize text (OCR)** (which needs a Windows OCR language pack). Image export renders through PDFium at 72–600 DPI and writes PNG or JPEG files into a folder you choose.
- **Printing**: N-up and booklet imposition are applied to vector pages before handing the job to the Windows print dialog; a physical or virtual printer must be installed.
- **Password security**: Folio writes standard-handler encryption only (AES-256 revision 6, AES-128 revision 4, RC4-128 revision 3); it does not support certificate/public-key encryption. AES-256 files need a PDF 2.0-aware reader. Every Pro tool that rewrites the PDF (redaction, text/image editing, OCR, preflight repair, auto-tagging, CMYK conversion, form authoring, XFA data, removing security) saves it unencrypted; re-apply **Password and permissions** afterwards if it should stay protected.
- **Cryptographic signatures**: signing is fully offline and requires an unencrypted PDF; it refuses to certify a document that already has a certification signature, and the signing time is the local computer's clock (no timestamp authority is contacted). Validation checks the CMS digest, signer signature, certificate chain against the Windows trusted roots and any RFC 3161 timestamp token already embedded in the signature, all locally; it does not perform revocation or online trust checks (revocation checking is disabled), so a signature can read "not trusted" when its root is not installed on this PC. Folio does not add PAdES-LTV long-term validation data, and there is no network access to timestamp servers, CRLs or OCSP responders.
- **Text, image and redaction editing**: **Edit text line** replaces an entire line using standard Helvetica or Helvetica-Bold (WinAnsi), preserving position, original colour and bold weight; original font metrics, partial-line runs, ligatures and non-Latin scripts are not preserved, and a longer replacement can change spacing. Image replacement swaps the image XObject pixels in place (PNG/JPEG/BMP/TIFF up to 40 megapixels, transparency kept as a soft mask) and keeps existing placement. Redaction deletes the text runs, image XObjects and annotations lying inside the drawn rectangle and is irreversible once saved; it does not sanitise document metadata or hidden layers outside the rectangle.
- **OCR**: uses the Windows OCR engine and language packs installed in Windows (`en-US` and any other installed OCR language). Accuracy depends on scan resolution, contrast and rotation. The invisible text layer uses a Helvetica approximation mapped to the recognized word boxes, so unusual characters and exact positioning are approximate. Without a usable Windows OCR language pack, OCR fails with a clear message.
- **Preflight / PDF-A**: the check and repair are best-effort and are not a veraPDF or ISO 19005 certification. Repair cannot embed fonts that are missing from the source file — those remain as errors. It removes JavaScript, actions and encryption, which changes interactive behaviour; re-apply security or interactive features afterwards if needed.
- **Accessibility**: auto-tag builds a `Document > Part > P` structure tree in content-stream order and sets `/Lang`, `/MarkInfo` and `/DisplayDocTitle`; it does not infer heading levels, lists, tables, alt text or artifacts, and the audit score is heuristic. Complex layouts still need review in a full editor.
- **Compare and prepress**: compare is a text-extraction and low-resolution rendered-pixel aid, not a pixel-exact prepress proof. CMYK conversion and separation plates work at the colour-operator level without ICC colour management and skip images and form XObjects (separations are single-ink previews of vector/text colour).
- **Network features**: none. Folio is an offline application with no telemetry, accounts, cloud storage, WebDAV, online timestamping or other network calls; documents, signatures and form data never leave this computer.
- **Large PDFs**: PDFium renders pages in bounded tiles (140 tiles cached, 96 megapixel per-render cap), and the Pro toolkit opens files through a lazy 64 KB page cache, streams rewrites/extraction/encryption to a temporary file and atomically replaces the target, and streams incremental signatures and validation hashes. PDFs larger than 2 GB are rejected by the toolkit with a clear message, and operations that truly need a single object in memory (such as decoding one very large image or embedding an attachment) can still fail if the computer runs out of memory; in that case the error is reported and the original document is left untouched.
- **Document tools (organizer, overlays, bookmarks, properties)**: headers, footers, watermarks and Bates numbers are drawn with the built-in Helvetica / Helvetica-Bold fonts (WinAnsi), so characters outside WinAnsi (for example CJK or Arabic) appear as `?`, and the overlays are ordinary page content (flattened into the page, not separate editable annotations). Watermark and page rotation angles follow the on-screen display. **Organize pages** moves existing page objects without re-rendering and deep-copies duplicated pages; bookmark destinations or form-field parents that point at deleted pages are not remapped, so review bookmarks and forms after deleting pages they reference. **Bookmarks** creates a standard `/Outlines` tree with destination pages; **Edit document properties** writes the Info dictionary and `/Lang` (dates are free-form PDF date strings, not validated). The saved document stays unencrypted when it was encrypted, like the other toolkit-based Pro tools.
- **Form authoring, JavaScript and XFA**: added fields are simple AcroForm widgets with standard appearances and are not wired to calculation, validation or formatting scripts. **Form JavaScript** is a preview sandbox with a subset of Acrobat's JavaScript API and never writes field values back to the document. XFA support reads and edits the datasets XML only; Folio does not render dynamic XFA layouts or templates, so XFA pages are still shown as PDFium draws them.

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
- **BouncyCastle.Cryptography 2.7.0** — MIT; used for CMS/PKCS#7 digital signatures and offline validation of embedded RFC 3161 timestamp tokens. License text: [third_party/bouncycastle/LICENSE.md](third_party/bouncycastle/LICENSE.md).
- **Jint 4.18.2** — BSD-2-Clause; sandboxed JavaScript engine used for the Form JavaScript preview. License text: [third_party/jint/LICENSE.txt](third_party/jint/LICENSE.txt).
- **WPF-UI** — MIT.
- **.NET 10 / WPF** — MIT.

The installer ships these notices (along with the PDFium dependency notices) in the `licenses\` folder next to `Folio.exe`.
