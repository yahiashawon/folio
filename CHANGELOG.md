# Changelog

All notable changes to Folio are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [2.2.0] - 2026-12-23

Document tools: page organizer, bookmarks editor, document properties, headers & footers, watermarks and Bates numbering.

### Added

- **Organize pages** - **Pro tools > Pages and document > Organize pages...** opens a plan for the whole document: move pages up or down, rotate left or right, duplicate pages, insert blank pages sized like the selected page, or delete pages, then apply everything at once. The saved file is rewritten at the page-tree level (content is moved, not re-rendered), the open tab refreshes its page count and view, and the usual `.folio-backup` is kept. Duplicated pages are deep-cloned with their content streams kept lazy, so large embedded images and fonts are not pulled into memory before the output is written.
- **Bookmarks editor** - list the document's outline, add, update, delete and reorder entries with a title, destination page, nesting level, bold/italic style and open/closed state. Saves a real `/Outlines` tree that PDFium and other readers display; saving an empty list removes the outline.
- **Document properties editor** - edit Title, Author, Subject, Keywords, Creator, Producer, CreationDate, ModDate and the document language (`/Lang`). Empty fields are removed, and non-Latin text is written as UTF-16 strings.
- **Headers & footers** - add left, centre and right header and footer text to all pages or a page range, with `{page}`, `{pages}`, `{date}`, `{time}`, `{title}`, `{filename}`, `{author}` and `{subject}` tokens, font size, margin, colour, bold and opacity.
- **Watermark** - add centred or tiled text with adjustable font size, angle, colour, bold, opacity, page range, and placement over or behind the page content.
- **Bates numbering** - add a sequential prefix/number/suffix stamp on each page in a range, with start number, zero-padded digit count, six positions, font size, margin, colour, bold and opacity.
- **Rotation-aware overlays and geometry** - headers, footers, watermarks, Bates numbers and the shared display-space helpers are placed in display coordinates, so they read upright on pages with an intrinsic `/Rotate` of 90, 180 or 270 degrees. `/Rotate` values inherited from parent page-tree nodes are now honoured too.
- **Tests** - seven new xUnit tests (57 in total) cover page plans (reorder, duplicate, blank pages, rotate, delete), extract/insert/split, headers/footers/watermarks/Bates text in the saved file, overlay geometry on a rotated page, bookmark round-trip through PDFium's outline reader, metadata round-trip and clearing, and engine saves that accept a changed page count only when the caller allows it.

### Changed

- `PdfEngine.SaveAsync` and `DocumentSession.SaveWithTransformAsync` accept `allowPageCountChange` for page-organizer transforms; by default a save whose page count no longer matches is still rejected during validation.
- Page cloning (duplicate, extract, insert pages) wraps existing streams lazily instead of reading them into memory.

### Fixed

- `PageBox.From` treated `/Rotate` (stored in degrees) as if it were quarter turns, which mis-mapped display coordinates on pages rotated by 90/180/270 degrees. It now converts degrees to quarter turns and reads inherited `/Rotate`.

### Notes

- Overlay text uses the built-in Helvetica / Helvetica-Bold (WinAnsi) fonts, like the OCR and Edit text line tools; characters outside WinAnsi appear as `?`.
- Organize pages rewrites the page tree. Outline bookmarks that point at surviving page objects keep working, but destinations (or form-field parents) that point at deleted pages are not remapped; review bookmarks and form fields after deleting pages that they reference.

## [2.1.0] - 2026-12-22

Offline-only toolkit and large-document robustness.

### Added

- **Large-PDF handling** - the built-in PDF toolkit now opens files through a lazy, paged random-access source (`PdfSource`) instead of copying the whole file into a `byte[]`; streams are parsed as lightweight references and read from disk only when a tool needs them. Full rewrites, encryption and incremental signatures stream straight from disk to disk (temporary sibling file, then replace), signature validation hashes byte ranges in 1 MB chunks, and rewrites/encryption no longer keep every stream in memory. PDFs above 2 GB are rejected by the toolkit with a clear message.
- **Safer rendering and errors** - render buffers that cannot be allocated produce a clear "too large" message, out-of-memory errors are reported in the UI with the original file left intact, and the save pipeline replaces files that other readers still hold open with delete sharing.
- **Large-document tests** - two new xUnit tests (50 in total) rewrite, sign, validate and encrypt a PDF carrying a 48 MB embedded stream byte-for-byte, and build, load, rewrite and open a 4,000-page PDF through PDFium.

### Changed

- **Fully offline** - Folio makes no network calls of any kind: no WebDAV, no timestamp authority requests, no telemetry, accounts or cloud storage. Digital signing uses a PFX/P12 file or Windows certificate store key and the local clock; validation still checks any RFC 3161 timestamp token already embedded in a signature, entirely offline.

### Removed

- WebDAV menu entries, dialogs, `WebDavClient` and its tests.
- Online RFC 3161 timestamp authority settings (`TimestampUrl`, user, password), the TSA HTTP request and the TSA URL field in the signing dialog.

## [2.0.0] - 2026-12-22

Pro toolkit: document security, cryptographic signatures, content editing, OCR, preflight and accessibility, compare, forms, prepress and WebDAV, built on a new in-house PDF toolkit.

### Added

- **Pro tools menu** - a nested **Pro tools** submenu under **More** groups Security and signatures, Edit content, Forms, Accessibility and preflight, Prepress and compare, and WebDAV.
- **Built-in PDF toolkit** - a new `PdfKit` (PDF parser, writer, incremental updates, filters, object streams and standard security handler) written for Folio under the MIT License, so the Pro features do not depend on any AGPL library. New permissive dependencies: **BouncyCastle.Cryptography 2.7.0** (MIT) for CMS/PKCS#7 and RFC 3161, and **Jint 4.18.2** (BSD-2-Clause) for the sandboxed form JavaScript preview.
- **Password security and permissions** - add, change or remove an open password and a permissions (owner) password with AES-256 (revision 6), AES-128 (revision 4) or RC4-128 (revision 3). Choose whether readers may print, copy text and graphics, edit content, comment and annotate, fill forms, use screen readers/accessibility, assemble pages and print in high quality; a blank open password applies restrictions only. Existing encrypted documents are re-encrypted or decrypted with the password you opened them with. Remove password security turns an encrypted file into an unencrypted one after confirmation.
- **Cryptographic digital signatures** - sign an unencrypted PDF with a real CMS/PKCS#7 detached signature (`adbe.pkcs7.detached`, SHA-256) using a PFX/P12 file or a personal certificate with private key from the Windows Current User certificate store (including hardware-backed CNG/smartcard keys). Set reason, location and contact info; add an optional visible signature field (showing the signer name and time, or a saved Fill & Sign ink profile) or sign invisibly; request an RFC 3161 timestamp from a TSA URL; certify the document with a DocMDP certification level 1, 2 or 3. Folio refuses to sign encrypted documents or to certify an already certified document.
- **Digital signature validation** - checks every signature in the saved document: CMS digest, signer signature, certificate chain against the Windows trusted roots, whether the document changed after signing (whole-document coverage), certification level and any RFC 3161 timestamp token (validity, time, TSA and trust). The result dialog lists signer, signing time, reason, location and validity. Revocation is not checked automatically.
- **Edit text line** - choose a text line on the current saved page and replace it. The whole line is rewritten at the same position with standard Helvetica or Helvetica-Bold (WinAnsi), keeping the original text colour (converted to RGB) and bold weight. Available for encrypted files when editing is permitted.
- **Permanent redaction** - choose **Redact area** and drag a rectangle on the page. After a confirmation that the content is removed from the file rather than covered, the operation rewrites the PDF without the text runs, image objects and annotations inside the rectangle. It cannot be undone after saving.
- **Image editing** - list the image XObjects on the current page (resource name, pixel size, filter, colour space, placement count); replace the selected image with a PNG, JPEG, BMP or TIFF (up to 40 megapixels; transparency preserved) or delete it from the content stream and resources.
- **Recognize text (OCR)** - on-device OCR through the Windows OCR engine (`Windows.Media.Ocr`) for the current page, all pages or a page range, using the OCR language packs installed in Windows. Recognized words are added as invisible render-mode-3 text drawn over the rendered page, so search and copy find them without changing the printed page. Nothing is uploaded.
- **Preflight / PDF-A** - a built-in best-effort check for encryption, missing XMP metadata, missing PDF/A output intent, non-embedded fonts, JavaScript/actions, LZW streams and metadata/structure. **Repair & save as PDF/A** removes encryption, JavaScript and actions, re-encodes LZW streams, embeds the Windows sRGB ICC profile as output intent, writes XMP metadata (`pdfaid:part 2`, `pdfaid:conformance B`) and sets language/title and DisplayDocTitle; remaining issues are reported honestly.
- **Accessibility check and auto-tag** - audits document language, viewer display title, structure tree, tagged pages, marked-content references, structure elements, figures without alt text and headings, with a 0-100 score. **Auto-tag & save** wraps painted text blocks in marked content, builds a `Document > Part > P` structure tree with ParentTree entries and sets `/Lang`, `/MarkInfo` and `/ViewerPreferences /DisplayDocTitle`.
- **Compare documents** - compares the current document (including unsaved changes) with another PDF, prompting for the other file's password when needed. Each page is checked with a PDFium text diff (LCS line changes) and a low-resolution rendered pixel comparison; the report lists differing pages, similarity, pixel difference and text changes.
- **Form authoring** - drag a rectangle with **Add form field** to create a text field, check box, drop-down, list box or radio group with a unique name, optional tooltip, initial value/checked state, multiline text and choice options. **Remove form field** detaches a named field and its widgets. Fields are real AcroForm widgets with appearance streams.
- **Form JavaScript sandbox** - run Acrobat-style form scripts locally in the embedded Jint engine against a field dictionary: `getField(name).value` / `.valueAsString`, `event.value/name/type`, `AFSimple_Calculate('SUM'|'PRD'|'AVG'|'MIN'|'MAX', ...)`, `AFPercent_Format`, `AFNumber_Format`, `app.alert` and `console.println`. No file, network or CLR access, with loop and memory limits. Results are a preview only and are not written back to the document.
- **XFA form data** - read the fields in the XFA datasets packet, edit them and add or update nodes by dot-separated path; the datasets XML is written back while the template is preserved.
- **Prepress output** - **Convert colours to CMYK** rewrites vector/text colour operators to DeviceCMYK and reports skipped images and form XObjects. **Export separation plates** writes single-ink preview plates derived from colour operators into a folder.
- **WebDAV upload and download** - upload the saved current PDF to any WebDAV server (Basic authentication; intermediate folders are created with MKCOL), or browse remote folders, download a PDF and open it. Your own server is required; credentials are not stored.
- **Tests** - 24 new xUnit tests (50 in total) cover text listing/editing and colour/bold retention, redaction, OCR text layers, image list/replace/delete, CMYK conversion and separations, auto-tag, password algorithms and re-encryption, visible/invisible/certified/two-signer signatures, tamper detection with PDFium still opening signed files, preflight validation and repair, compare, form authoring, JavaScript sandbox, XFA editing, embedded-file extraction, loopback WebDAV and save-transform encryption/decryption/redaction pipelines.

### Changed

- Document saves used by Pro tools now support a transform callback that rewrites the serialized copy before validation, backup and atomic replacement; the shell reopens the transformed document and refreshes metadata, password state and the page view.
- Long overlay dialogs are hosted in a scroll viewer so they remain usable on short windows.
- Fill & Sign drawn ink remains a visual signature; cryptographic signing is separate and lives in **Pro tools > Security and signatures**.

### Fixed

- Replacing a text line now keeps the original non-stroking fill colour and bold weight instead of falling back to dark regular Helvetica.
- Flat list boxes clip their scrolling content to their bounds, so rows no longer overlap neighbouring dialog controls.

### Notes

- Folio is still an independent, MIT-licensed application built on PDFium and .NET, with no Adobe code, assets or branding.
- Honest limits: no dynamic XFA renderer or XFA layout engine, no 3D/rich-media renderer, no colour-managed/ICC separation pipeline, no OCR without Windows OCR language packs, no automatic revocation checking in signature validation, no full veraPDF/ISO PDF-A certification, no embedding of fonts missing from the source file, and Form JavaScript is a preview sandbox rather than a complete Acrobat JavaScript engine. See the README for the full limitations list.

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

[Unreleased]: https://github.com/yahiashawon/folio/compare/v2.2.0...HEAD
[2.2.0]: https://github.com/yahiashawon/folio/releases/tag/v2.2.0
[2.1.0]: https://github.com/yahiashawon/folio/releases/tag/v2.1.0
[2.0.0]: https://github.com/yahiashawon/folio/releases/tag/v2.0.0
[1.2.0]: https://github.com/yahiashawon/folio/releases/tag/v1.2.0
[1.1.0]: https://github.com/yahiashawon/folio/releases/tag/v1.1.0
[1.0.0]: https://github.com/yahiashawon/folio/releases/tag/v1.0.0
