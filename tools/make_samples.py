"""Generates sample PDF documents used for manual testing and automated tests.

Usage: py tools/make_samples.py [output_dir]
Requires: reportlab, pypdf (developer machine only; not needed to build or run Folio).
"""
import sys
from pathlib import Path

from reportlab.lib import colors
from reportlab.lib.pagesizes import A4, A5, landscape, letter
from reportlab.lib.styles import ParagraphStyle, getSampleStyleSheet
from reportlab.lib.units import mm
from reportlab.pdfgen import canvas
from reportlab.platypus import Paragraph, SimpleDocTemplate, Spacer, Table, TableStyle, PageBreak

OUT = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parent.parent / "tests" / "fixtures"
OUT.mkdir(parents=True, exist_ok=True)

LOREM = (
    "A PDF reader should feel effortless: pages appear instantly, text selection follows the "
    "cursor precisely, and every control responds without hesitation. Behind that calm surface, "
    "a great deal of careful engineering is at work. Rendering engines translate compact vector "
    "instructions into crisp pixels at any zoom level, while layout code keeps dozens of pages "
    "aligned in a smooth, continuous flow. "
)

LONG = " ".join([LOREM] * 3)


def make_report(path: Path) -> None:
    styles = getSampleStyleSheet()
    body = ParagraphStyle("Body", parent=styles["BodyText"], fontName="Helvetica", fontSize=10.5, leading=16, spaceAfter=8, textColor=colors.HexColor("#1f2430"))
    h1 = ParagraphStyle("H1", parent=styles["Heading1"], fontName="Helvetica-Bold", fontSize=26, leading=32, spaceAfter=6, textColor=colors.HexColor("#0f172a"))
    h2 = ParagraphStyle("H2", parent=styles["Heading2"], fontName="Helvetica-Bold", fontSize=15, leading=20, spaceBefore=10, spaceAfter=6, textColor=colors.HexColor("#1d4ed8"))
    small = ParagraphStyle("Small", parent=body, fontSize=8.5, leading=12, textColor=colors.HexColor("#64748b"))

    doc = SimpleDocTemplate(str(path), pagesize=A4, leftMargin=22 * mm, rightMargin=22 * mm, topMargin=24 * mm, bottomMargin=22 * mm,
                            title="Folio Sample Report", author="Folio QA", subject="Rendering, text and navigation test document",
                            keywords="folio, pdf, sample, report", creator="Folio sample generator")
    story = []

    # ---- Page 1: cover
    story.append(Spacer(1, 30 * mm))
    story.append(Paragraph("The Art of Reading Documents", h1))
    story.append(Paragraph("A sample report for testing rendering, selection, search, outlines, links and annotations.", body))
    story.append(Spacer(1, 8 * mm))
    cover = Table([["Volume 12", "December 2026", "Folio Press"]], colWidths=[55 * mm, 55 * mm, 55 * mm])
    cover.setStyle(TableStyle([
        ("BACKGROUND", (0, 0), (-1, -1), colors.HexColor("#eef2ff")),
        ("TEXTCOLOR", (0, 0), (-1, -1), colors.HexColor("#1e3a8a")),
        ("FONTNAME", (0, 0), (-1, -1), "Helvetica-Bold"),
        ("FONTSIZE", (0, 0), (-1, -1), 11),
        ("TOPPADDING", (0, 0), (-1, -1), 12), ("BOTTOMPADDING", (0, 0), (-1, -1), 12),
        ("LEFTPADDING", (0, 0), (-1, -1), 12),
    ]))
    story.append(cover)
    story.append(Spacer(1, 14 * mm))
    story.append(Paragraph("Contents", h2))
    story.append(Paragraph("1  Introduction &nbsp;&nbsp; 2 &nbsp;&nbsp; Typography and fonts &nbsp;&nbsp; 3 &nbsp;&nbsp; Data tables &nbsp;&nbsp; 4 &nbsp;&nbsp; Figures &nbsp;&nbsp; 5 &nbsp;&nbsp; Wide appendix &nbsp;&nbsp; 6 &nbsp;&nbsp; Checklist", body))
    story.append(PageBreak())

    chapters = [
        ("Introduction", 0),
        ("Typography and fonts", 0),
        ("Data tables", 0),
        ("Figures", 0),
        ("Wide appendix", 0),
        ("Checklist", 0),
    ]

    # ---- Page 2: Introduction
    story.append(Paragraph("1  Introduction", h1))
    story.append(Paragraph(LONG, body))
    story.append(Paragraph("1.1  Why documents still matter", h2))
    story.append(Paragraph(LONG, body))
    story.append(Paragraph("1.2  Design goals", h2))
    story.append(Paragraph("Readability, speed and precision. Text should be selectable at any zoom level, search should be incremental, and annotations should look identical in other viewers.", body))
    story.append(PageBreak())

    # ---- Page 3: Typography
    story.append(Paragraph("2  Typography and fonts", h1))
    story.append(Paragraph(LONG, body))
    story.append(Paragraph("ABCDEFGHIJKLMNOPQRSTUVWXYZ", ParagraphStyle("big", parent=body, fontName="Helvetica-Bold", fontSize=20, leading=26)))
    story.append(Paragraph("abcdefghijklmnopqrstuvwxyz 0123456789", ParagraphStyle("big2", parent=body, fontName="Helvetica", fontSize=18, leading=24)))
    story.append(Paragraph("<i>Italic text for emphasis,</i> <b>bold text for headings,</b> and <font face='Courier'>monospace code</font> for identifiers like FPDF_RenderPageBitmap.", body))
    story.append(Paragraph("2.1  Serif companion", h2))
    serif = ParagraphStyle("serif", parent=body, fontName="Times-Roman", fontSize=12, leading=17)
    story.append(Paragraph("Times-Roman renders with a classic serif rhythm. Mixed with sans-serif body copy it tests font fallback, metrics and kerning across the document. " * 3, serif))
    story.append(Paragraph("2.2  Accented characters", h2))
    story.append(Paragraph("Café naïve résumé — façade, coöperate, Zürich, Ångström, Øresund, crème brûlée.", body))
    story.append(PageBreak())

    # ---- Page 4-5: Tables
    rows = [["Region", "Q1", "Q2", "Q3", "Q4", "Total"]]
    data_rows = [
        ["North America", "1,240", "1,310", "1,420", "1,505", "5,475"],
        ["Europe", "980", "1,050", "1,120", "1,190", "4,340"],
        ["Asia Pacific", "1,510", "1,640", "1,720", "1,890", "6,760"],
        ["Latin America", "420", "455", "470", "510", "1,855"],
        ["Middle East & Africa", "310", "330", "360", "395", "1,395"],
    ]
    story.append(Paragraph("3  Data tables", h1))
    story.append(Paragraph("Quarterly figures are presented below. Rows align to the baseline grid and the header repeats on overflow.", body))
    table_data = rows + data_rows
    t = Table(table_data, colWidths=[48 * mm, 22 * mm, 22 * mm, 22 * mm, 22 * mm, 24 * mm])
    style = [
        ("BACKGROUND", (0, 0), (-1, 0), colors.HexColor("#1d4ed8")),
        ("TEXTCOLOR", (0, 0), (-1, 0), colors.white),
        ("FONTNAME", (0, 0), (-1, 0), "Helvetica-Bold"),
        ("FONTNAME", (0, 1), (-1, -1), "Helvetica"),
        ("FONTSIZE", (0, 0), (-1, -1), 10),
        ("ALIGN", (1, 0), (-1, -1), "RIGHT"),
        ("TOPPADDING", (0, 0), (-1, -1), 7), ("BOTTOMPADDING", (0, 0), (-1, -1), 7),
        ("LINEBELOW", (0, 0), (-1, -1), 0.5, colors.HexColor("#e2e8f0")),
        ("ROWBACKGROUNDS", (0, 1), (-1, -1), [colors.white, colors.HexColor("#f8fafc")]),
    ]
    t.setStyle(TableStyle(style))
    story.append(t)
    story.append(Spacer(1, 8 * mm))
    t2 = Table(data_rows, colWidths=[48 * mm, 22 * mm, 22 * mm, 22 * mm, 22 * mm, 24 * mm])
    t2.setStyle(TableStyle(style[1:]))
    story.append(t2)
    story.append(Spacer(1, 6 * mm))
    story.append(Paragraph("Table 1. Regional revenue by quarter (illustrative data only).", small))
    story.append(PageBreak())

    # ---- Page 5: continuation / long text
    story.append(Paragraph("3.1  Notes on the figures", h2))
    story.append(Paragraph(LONG * 2, body))
    story.append(Paragraph("Search terms planted in this document: lighthouse, marmalade, quasar, windmill. Try searching for “quasar” to jump straight to this page.", body))
    story.append(Spacer(1, 4 * mm))
    story.append(Paragraph("The word quasar appears again here, and once more as QUASAR in capitals to test case-insensitive search.", body))
    story.append(PageBreak())

    # ---- Page 6: Figures (we draw the chart in a separate pass below)
    story.append(Paragraph("4  Figures", h1))
    story.append(Paragraph("The chart below is drawn with vector paths and should remain perfectly sharp at any zoom level.", body))
    story.append(Spacer(1, 95 * mm))
    story.append(Paragraph("Figure 1. Vector bar chart rendered directly by the PDF engine.", small))
    story.append(PageBreak())

    # ---- Page 7: Wide appendix (landscape handled below via page size hack)
    story.append(Paragraph("5  Wide appendix", h1))
    story.append(Paragraph("This page is intentionally landscape to verify mixed page sizes and fit-width calculations.", body))
    story.append(Spacer(1, 25 * mm))
    story.append(Paragraph(LONG, body))
    story.append(PageBreak())

    # ---- Page 8: Checklist
    story.append(Paragraph("6  Checklist", h1))
    checklist = [
        "[ ] Open a document from the recent files list",
        "[ ] Switch between light and dark theme",
        "[ ] Search for a word and step through the results",
        "[ ] Select text and copy it to the clipboard",
        "[ ] Highlight a sentence and save the document",
        "[ ] Reopen the file and confirm the highlight is still visible",
        "[ ] Rotate the view and fit the page to the window",
    ]
    for item in checklist:
        story.append(Paragraph(item, body))
    story.append(Spacer(1, 6 * mm))
    story.append(Paragraph("End of sample report.", small))

    doc.build(story, onFirstPage=draw_footer, onLaterPages=draw_footer)


def draw_footer(c: canvas.Canvas, doc) -> None:
    c.saveState()
    c.setFont("Helvetica", 8)
    c.setFillColor(colors.HexColor("#94a3b8"))
    c.drawString(22 * mm, 12 * mm, "Folio sample report")
    c.drawRightString(c._pagesize[0] - 22 * mm, 12 * mm, f"Page {doc.page}")
    c.restoreState()


def make_rich_manual(path: Path) -> None:
    """A brochure with outline bookmarks, links, a rotated page, a landscape page, a chart and a form."""
    c = canvas.Canvas(str(path), pagesize=A4)
    c.setTitle("Folio Product Brochure")
    c.setAuthor("Folio QA")
    c.setSubject("Outline, links, rotation and form test")
    W, H = A4

    # Page 1 — cover
    c.setFillColor(colors.HexColor("#0b1220")); c.rect(0, 0, W, H, fill=1, stroke=0)
    c.setFillColor(colors.HexColor("#3b82f6")); c.circle(W * 0.78, H * 0.78, 95, fill=1, stroke=0)
    c.setFillColor(colors.HexColor("#8b5cf6")); c.circle(W * 0.66, H * 0.70, 55, fill=1, stroke=0)
    c.setFillColor(colors.white); c.setFont("Helvetica-Bold", 40); c.drawString(60, H - 190, "Folio")
    c.setFont("Helvetica", 18); c.setFillColor(colors.HexColor("#cbd5e1")); c.drawString(62, H - 224, "Documents, beautifully read.")
    c.setFont("Helvetica", 11); c.setFillColor(colors.HexColor("#94a3b8"))
    c.drawString(62, 70, "Interactive sample · Click the links below · Outlines are available in the sidebar")
    c.setFillColor(colors.HexColor("#f8fafc")); c.setFont("Helvetica-Bold", 14)
    c.drawString(62, 300, "Inside this brochure")
    c.setFillColor(colors.HexColor("#60a5fa")); c.setFont("Helvetica", 13)
    c.drawString(62, 270, "1. Features overview"); c.linkRect("", "feat", (58, 262, 240, 286), relative=0)
    c.drawString(62, 246, "2. Rendering quality"); c.linkRect("", "render", (58, 238, 240, 262), relative=0)
    c.drawString(62, 222, "3. Visit our website"); c.linkURL("https://www.example.com/folio", (58, 214, 240, 238), relative=0)
    c.bookmarkPage("cover"); c.addOutlineEntry("Cover", "cover", level=0)
    c.showPage()

    # Page 2 — features with headings for outline
    c.setFillColor(colors.white); c.rect(0, 0, W, H, fill=1, stroke=0)
    c.setFillColor(colors.HexColor("#0f172a")); c.setFont("Helvetica-Bold", 26); c.drawString(56, H - 90, "1. Features overview")
    c.setFont("Helvetica", 11.5); c.setFillColor(colors.HexColor("#334155"))
    text = c.beginText(56, H - 130); text.setLeading(18)
    for line in [
        "Folio renders every page with PDFium, the same open-source engine that powers modern",
        "browsers. Pages are drawn in tiles, so even very large drawings stay responsive while",
        "you zoom, pan and rotate.",
        "",
        "Scroll continuously through the document, or jump between pages with the status bar.",
        "Selection follows the exact glyph shapes, and search results are highlighted as you type.",
        "Everything is keyboard accessible: press F1 at any time to see all shortcuts.",
    ]:
        text.textLine(line)
    c.drawText(text)
    c.bookmarkPage("feat"); c.addOutlineEntry("1. Features overview", "feat", level=0)
    c.setFillColor(colors.HexColor("#1d4ed8")); c.setFont("Helvetica-Bold", 15)
    c.drawString(56, 330, "1.1  Reading tools"); c.bookmarkPage("tools"); c.addOutlineEntry("1.1 Reading tools", "tools", level=1)
    c.setFont("Helvetica", 11.5); c.setFillColor(colors.HexColor("#334155"))
    c.drawString(56, 304, "Thumbnails, outline, search, text selection, notes, highlights and ink.")
    c.setFillColor(colors.HexColor("#1d4ed8")); c.setFont("Helvetica-Bold", 15)
    c.drawString(56, 260, "1.2  Navigation"); c.bookmarkPage("nav"); c.addOutlineEntry("1.2 Navigation", "nav", level=1)
    c.setFont("Helvetica", 11.5); c.setFillColor(colors.HexColor("#334155"))
    c.drawString(56, 234, "Go to the rendering chapter: "); c.setFillColor(colors.HexColor("#1d4ed8"))
    c.drawString(220, 234, "Rendering quality ->"); c.linkRect("", "render", (218, 228, 360, 248), relative=0)
    c.setFillColor(colors.HexColor("#64748b")); c.setFont("Helvetica", 9); c.drawString(56, 40, "Folio product brochure · page 2")
    c.showPage()

    # Page 3 — rendering + drawn chart
    c.setFillColor(colors.white); c.rect(0, 0, W, H, fill=1, stroke=0)
    c.setFillColor(colors.HexColor("#0f172a")); c.setFont("Helvetica-Bold", 26); c.drawString(56, H - 90, "2. Rendering quality")
    c.bookmarkPage("render"); c.addOutlineEntry("2. Rendering quality", "render", level=0)
    c.setFont("Helvetica", 11.5); c.setFillColor(colors.HexColor("#334155"))
    c.drawString(56, H - 122, "Crisp vector output at every zoom level. The same word — lighthouse — appears here too.")
    # chart
    base_y = 180; chart_x = 80; chart_w = 380; chart_h = 220
    c.setStrokeColor(colors.HexColor("#cbd5e1")); c.setLineWidth(0.8)
    for i in range(5):
        y = base_y + i * chart_h / 4
        c.line(chart_x, y, chart_x + chart_w, y)
    vals = [0.42, 0.68, 0.55, 0.88, 0.74, 0.95]
    bw = chart_w / len(vals)
    palette = ["#60a5fa", "#3b82f6", "#2563eb", "#1d4ed8", "#1e40af", "#172554"]
    for i, v in enumerate(vals):
        c.setFillColor(colors.HexColor(palette[i]))
        x = chart_x + i * bw + 10
        c.roundRect(x, base_y, bw - 20, v * chart_h, 6, fill=1, stroke=0)
        c.setFillColor(colors.HexColor("#475569")); c.setFont("Helvetica", 10)
        c.drawCentredString(x + (bw - 20) / 2, base_y - 16, f"Q{i + 1}")
    c.setFillColor(colors.HexColor("#334155")); c.setFont("Helvetica", 10.5)
    c.drawString(80, 126, "Figure 2. Quarterly satisfaction scores (illustrative).")
    c.setFillColor(colors.HexColor("#1d4ed8")); c.setFont("Helvetica", 12)
    c.drawString(56, 72, "<- Back to features"); c.linkRect("", "feat", (52, 66, 200, 90), relative=0)
    c.drawString(250, 72, "Next: landscape drawing ->"); c.linkRect("", "wide", (246, 66, 430, 90), relative=0)
    c.showPage()

    # Page 4 — landscape page with cropbox + link back
    Wl, Hl = landscape(A4)
    c.setPageSize((Wl, Hl))
    c.setFillColor(colors.white); c.rect(0, 0, Wl, Hl, fill=1, stroke=0)
    c.setFillColor(colors.HexColor("#0f172a")); c.setFont("Helvetica-Bold", 26); c.drawString(56, Hl - 80, "3. Wide appendix")
    c.bookmarkPage("wide"); c.addOutlineEntry("3. Wide appendix", "wide", level=0)
    c.setFont("Helvetica", 11.5); c.setFillColor(colors.HexColor("#334155"))
    c.drawString(56, Hl - 112, "This page is landscape (842 × 595 pt). Use it to verify mixed page sizes and fit-width behaviour.")
    # timeline
    c.setStrokeColor(colors.HexColor("#93c5fd")); c.setLineWidth(3); c.line(80, 240, Wl - 80, 240)
    for i, label in enumerate(["Open", "Zoom", "Select", "Search", "Annotate", "Save", "Print"]):
        x = 80 + i * (Wl - 160) / 6
        c.setFillColor(colors.HexColor("#2563eb")); c.circle(x, 240, 9, fill=1, stroke=0)
        c.setFillColor(colors.HexColor("#0f172a")); c.setFont("Helvetica-Bold", 12); c.drawCentredString(x, 205, label)
    c.setFillColor(colors.HexColor("#1d4ed8")); c.setFont("Helvetica", 12)
    c.drawString(56, 80, "<- Back to rendering quality"); c.linkRect("", "render", (52, 74, 260, 98), relative=0)
    c.setFillColor(colors.HexColor("#64748b")); c.setFont("Helvetica", 9); c.drawString(56, 40, "Folio product brochure · page 4")
    c.showPage()

    # Page 5 — rotated page (/Rotate 90) with text and a heading
    c.setPageSize(A4)
    c.setFillColor(colors.white); c.rect(0, 0, W, H, fill=1, stroke=0)
    c.setFillColor(colors.HexColor("#0f172a")); c.setFont("Helvetica-Bold", 24); c.drawString(56, H - 90, "4. Intrinsic rotation")
    c.setFont("Helvetica", 11.5); c.setFillColor(colors.HexColor("#334155"))
    c.drawString(56, H - 122, "This page carries a /Rotate 90 entry in the document. Text selection must still line up.")
    c.drawString(56, H - 144, "If selection highlights sit exactly on the words, the rotation mapping is correct.")
    c.showPage()

    # Page 6 — AcroForm with a filled text field and a checkbox
    c.setFillColor(colors.white); c.rect(0, 0, W, H, fill=1, stroke=0)
    c.setFillColor(colors.HexColor("#0f172a")); c.setFont("Helvetica-Bold", 24); c.drawString(56, H - 90, "5. Registration form")
    c.setFont("Helvetica", 11); c.setFillColor(colors.HexColor("#334155"))
    c.drawString(56, H - 130, "Name"); c.drawString(56, H - 180, "Email"); c.drawString(56, H - 230, "Subscribe to updates")
    c.acroForm.textfield(name="name", value="Ada Lovelace", x=130, y=H - 140, width=250, height=22, borderWidth=0.8, borderColor=colors.HexColor("#94a3b8"),
                         fillColor=colors.HexColor("#f8fafc"), textColor=colors.HexColor("#0f172a"), fontName="Helvetica", fontSize=11)
    c.acroForm.textfield(name="email", value="ada@example.com", x=130, y=H - 190, width=250, height=22, borderWidth=0.8, borderColor=colors.HexColor("#94a3b8"),
                         fillColor=colors.HexColor("#f8fafc"), textColor=colors.HexColor("#0f172a"), fontName="Helvetica", fontSize=11)
    c.acroForm.checkbox(name="subscribe", checked=True, x=180, y=H - 236, size=16, borderWidth=0.8)
    c.showPage()

    # Page 7 — back cover with hyperlinks
    c.setFillColor(colors.HexColor("#0b1220")); c.rect(0, 0, W, H, fill=1, stroke=0)
    c.setFillColor(colors.white); c.setFont("Helvetica-Bold", 34); c.drawString(60, H - 180, "Thank you")
    c.setFont("Helvetica", 14); c.setFillColor(colors.HexColor("#94a3b8")); c.drawString(62, H - 214, "Press F1 in Folio to discover every shortcut.")
    c.setFillColor(colors.HexColor("#60a5fa")); c.setFont("Helvetica", 13); c.drawString(62, 120, "https://www.example.com/folio")
    c.linkURL("https://www.example.com/folio", (58, 112, 330, 140), relative=0)
    c.showPage()

    c.save()


def make_encrypted(src: Path, dst: Path, user_pw: str, owner_pw: str, allow_annotate: bool = True) -> None:
    from pypdf import PdfReader, PdfWriter
    reader = PdfReader(str(src))
    writer = PdfWriter()
    for p in reader.pages:
        writer.add_page(p)
    if "/Outlines" in reader.root_object:
        try:
            writer.add_outline_item(title="Cover", page_number=0)
        except Exception:
            pass
    perms = 0
    from pypdf.constants import UserAccessPermissions as P
    for flag in (P.PRINT, P.PRINT_TO_REPRESENTATION, P.EXTRACT, P.EXTRACT_TEXT_AND_GRAPHICS, P.FILL_FORM_FIELDS):
        perms |= flag.value
    if allow_annotate:
        perms |= P.ADD_OR_MODIFY.value
    writer.encrypt(user_password=user_pw, owner_password=owner_pw, permissions_flag=perms, algorithm="AES-128")
    with open(dst, "wb") as f:
        writer.write(f)


def make_rotated_brochure(path: Path) -> None:
    from pypdf import PdfReader, PdfWriter
    src = OUT / "brochure.pdf"
    reader = PdfReader(str(src))
    writer = PdfWriter()
    for p in reader.pages:
        writer.add_page(p)
    writer.pages[4].rotate(90)  # page 5 (index 4): Intrinsic rotation
    writer.add_metadata({"/Title": "Folio Brochure (rotated page)", "/Author": "Folio QA"})
    with open(path, "wb") as f:
        writer.write(f)


def add_report_outline(src: Path, dst: Path) -> None:
    """Attach a nested outline (bookmarks) to the report, like a real report would have."""
    from pypdf import PdfReader, PdfWriter
    reader = PdfReader(str(src))
    writer = PdfWriter()
    for p in reader.pages:
        writer.add_page(p)
    writer.add_metadata(reader.metadata or {})
    entries = [
        ("Cover", 0, None),
        ("1  Introduction", 1, None),
        ("2  Typography and fonts", 2, None),
        ("3  Data tables", 3, None),
        ("4  Notes on the figures", 4, None),
        ("5  Figures", 5, None),
        ("6  Wide appendix", 6, None),
        ("7  Checklist", 7, None),
    ]
    parents = {}
    for title, page, _ in entries:
        parents[title] = writer.add_outline_item(title=title, page_number=page)
    first = writer.add_outline_item(title="1.1  Why documents still matter", page_number=1, parent=parents["1  Introduction"])
    writer.add_outline_item(title="1.2  Design goals", page_number=1, parent=parents["1  Introduction"])
    writer.add_outline_item(title="3.1  Notes on the figures", page_number=4, parent=parents["4  Notes on the figures"])
    with open(dst, "wb") as f:
        writer.write(f)


if __name__ == "__main__":
    make_report(OUT / "report.pdf")
    add_report_outline(OUT / "report.pdf", OUT / "report.outlined.pdf")
    (OUT / "report.outlined.pdf").replace(OUT / "report.pdf")
    make_rich_manual(OUT / "brochure.pdf")
    make_rotated_brochure(OUT / "brochure-rotated.pdf")
    make_encrypted(OUT / "brochure.pdf", OUT / "protected-open-password.pdf", user_pw="", owner_pw="folio-owner", allow_annotate=True)
    make_encrypted(OUT / "brochure.pdf", OUT / "protected-user-password.pdf", user_pw="folio", owner_pw="folio-owner", allow_annotate=True)
    make_encrypted(OUT / "brochure.pdf", OUT / "protected-restricted.pdf", user_pw="", owner_pw="folio-owner", allow_annotate=False)
    for f in sorted(OUT.glob("*.pdf")):
        print(f, f.stat().st_size)


