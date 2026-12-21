using System.Runtime.InteropServices;

namespace PdfReader.Core.Interop;

/// <summary>Raw PDFium P/Invoke surface. All calls must happen on the single PDF worker thread.</summary>
internal static unsafe class PdfNative
{
    private const string Dll = "pdfium.dll";

    // Rendering flags
    public const int FPDF_ANNOT = 0x01;
    public const int FPDF_LCD_TEXT = 0x02;
    public const int FPDF_RENDER_LIMITEDIMAGECACHE = 0x200;
    public const int FPDF_RENDER_FORCEHALFTONE = 0x400;

    // Bitmap formats
    public const int FPDFBitmap_BGR = 2;
    public const int FPDFBitmap_BGRx = 3;
    public const int FPDFBitmap_BGRA = 4;

    // Load errors
    public const uint FPDF_ERR_SUCCESS = 0;
    public const uint FPDF_ERR_UNKNOWN = 1;
    public const uint FPDF_ERR_FILE = 2;
    public const uint FPDF_ERR_FORMAT = 3;
    public const uint FPDF_ERR_PASSWORD = 4;
    public const uint FPDF_ERR_SECURITY = 5;
    public const uint FPDF_ERR_PAGE = 6;

    // Action types
    public const uint PDFACTION_UNSUPPORTED = 0;
    public const uint PDFACTION_GOTO = 1;
    public const uint PDFACTION_REMOTEGOTO = 2;
    public const uint PDFACTION_URI = 3;
    public const uint PDFACTION_LAUNCH = 4;

    // Text search flags
    public const uint FPDF_MATCHCASE = 0x00000001;
    public const uint FPDF_MATCHWHOLEWORD = 0x00000002;

    // Annotation subtypes
    public const int FPDF_ANNOT_UNKNOWN = 0;
    public const int FPDF_ANNOT_TEXT = 1;
    public const int FPDF_ANNOT_LINK = 2;
    public const int FPDF_ANNOT_FREETEXT = 3;
    public const int FPDF_ANNOT_LINE = 4;
    public const int FPDF_ANNOT_SQUARE = 5;
    public const int FPDF_ANNOT_CIRCLE = 6;
    public const int FPDF_ANNOT_POLYGON = 7;
    public const int FPDF_ANNOT_POLYLINE = 8;
    public const int FPDF_ANNOT_HIGHLIGHT = 9;
    public const int FPDF_ANNOT_UNDERLINE = 10;
    public const int FPDF_ANNOT_SQUIGGLY = 11;
    public const int FPDF_ANNOT_STRIKEOUT = 12;
    public const int FPDF_ANNOT_STAMP = 13;
    public const int FPDF_ANNOT_CARET = 14;
    public const int FPDF_ANNOT_INK = 15;
    public const int FPDF_ANNOT_POPUP = 16;
    public const int FPDF_ANNOT_FILEATTACHMENT = 17;
    public const int FPDF_ANNOT_WIDGET = 20;

    // Annotation color types
    public const int FPDFANNOT_COLORTYPE_Color = 0;
    public const int FPDFANNOT_COLORTYPE_InteriorColor = 1;

    // Save flags
    public const uint FPDF_INCREMENTAL = 1 << 0;
    public const uint FPDF_NO_INCREMENTAL = 1 << 1;
    public const uint FPDF_REMOVE_SECURITY = 1 << 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_RECTF
    {
        public float Left;
        public float Top;
        public float Right;
        public float Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_SIZEF
    {
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_MATRIX
    {
        public float A, B, C, D, E, F;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_QUADPOINTSF
    {
        public float X1, Y1, X2, Y2, X3, Y3, X4, Y4;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FS_POINTF
    {
        public float X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FPDF_LIBRARY_CONFIG
    {
        public int Version;
        public IntPtr UserFontPaths;
        public IntPtr Isolate;
        public uint V8EmbedderSlot;
        public IntPtr Platform;
        public int RendererType;
    }

    // ---- Library / document ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDF_InitLibraryWithConfig(ref FPDF_LIBRARY_CONFIG config);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDF_DestroyLibrary();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDF_LoadDocument(byte[] filePath, byte[]? password);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDF_CloseDocument(IntPtr document);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDF_GetLastError();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDF_GetPageCount(IntPtr document);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDF_GetPageSizeByIndexF(IntPtr document, int pageIndex, out FS_SIZEF size);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDF_LoadPage(IntPtr document, int pageIndex);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDF_ClosePage(IntPtr page);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern float FPDF_GetPageWidthF(IntPtr page);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern float FPDF_GetPageHeightF(IntPtr page);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDF_GetPageBoundingBox(IntPtr page, out FS_RECTF rect);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFPage_GetRotation(IntPtr page);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDFPage_SetRotation(IntPtr page, int rotate);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDF_GetFileVersion(IntPtr document, out int fileVersion);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDF_GetDocPermissions(IntPtr document);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDF_GetDocUserPermissions(IntPtr document);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDF_GetSecurityHandlerRevision(IntPtr document);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDF_GetMetaText(IntPtr document, byte[] tag, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDF_GetPageLabel(IntPtr document, int pageIndex, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDF_GetFormType(IntPtr document);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFCatalog_IsTagged(IntPtr document);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFCatalog_GetLanguage(IntPtr document, byte[]? buffer, uint buflen);

    // ---- Rendering ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr firstScan, int stride);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDFBitmap_Destroy(IntPtr bitmap);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY,
        int sizeX, int sizeY, int rotate, int flags);

    // ---- Text ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFText_LoadPage(IntPtr page);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDFText_ClosePage(IntPtr textPage);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_CountChars(IntPtr textPage);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_GetCharBox(IntPtr textPage, int index,
        out double left, out double right, out double bottom, out double top);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_GetRect(IntPtr textPage, int index,
        out double left, out double top, out double right, out double bottom);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_CountRects(IntPtr textPage, int startIndex, int count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_GetText(IntPtr textPage, int startIndex, int count, ushort[] result);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_GetCharIndexAtPos(IntPtr textPage, double x, double y,
        double xTolerance, double yTolerance);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern double FPDFText_GetFontSize(IntPtr textPage, int index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_IsGenerated(IntPtr textPage, int index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFText_FindStart(IntPtr textPage, byte[] findWhatUtf16, uint flags, int startIndex);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_FindNext(IntPtr searchHandle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_FindPrev(IntPtr searchHandle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_GetSchResultIndex(IntPtr searchHandle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFText_GetSchCount(IntPtr searchHandle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDFText_FindClose(IntPtr searchHandle);

    // ---- Bookmarks / outline ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr document, IntPtr bookmark);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr document, IntPtr bookmark);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFBookmark_GetTitle(IntPtr bookmark, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFBookmark_GetCount(IntPtr bookmark);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFBookmark_GetStyle(IntPtr bookmark);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFBookmark_GetDest(IntPtr document, IntPtr bookmark);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFBookmark_GetAction(IntPtr bookmark);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAction_GetType(IntPtr action);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFAction_GetDest(IntPtr document, IntPtr action);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAction_GetURIPath(IntPtr document, IntPtr action, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFDest_GetDestPageIndex(IntPtr document, IntPtr dest);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFDest_GetLocationInPage(IntPtr dest,
        out int hasX, out int hasY, out int hasZoom, out float x, out float y, out float zoom);

    // ---- Links ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFLink_Enumerate(IntPtr page, ref int startPos, out IntPtr linkAnnot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFLink_GetAnnotRect(IntPtr linkAnnot, out FS_RECTF rect);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFLink_GetDest(IntPtr document, IntPtr link);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFLink_GetAction(IntPtr link);

    // ---- Annotation inspection ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFPage_GetAnnotCount(IntPtr page);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDFPage_CloseAnnot(IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_GetSubtype(IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_GetRect(IntPtr annot, out FS_RECTF rect);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAnnot_GetStringValue(IntPtr annot, byte[] key, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_GetColor(IntPtr annot, int colorType,
        out uint r, out uint g, out uint b, out uint a);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_GetFlags(IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_CountAttachmentPoints(IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_GetAttachmentPoints(IntPtr annot, nuint quadIndex, out FS_QUADPOINTSF quadPoints);

    // ---- Saving ----

    [StructLayout(LayoutKind.Sequential)]
    public struct FPDF_FILEWRITE
    {
        public int Version;
        public IntPtr WriteBlock;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDF_SaveAsCopy(IntPtr document, IntPtr fileWrite, uint flags);

    // ---- Annotation creation / editing ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_IsSupportedSubtype(int subtype);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFPage_CreateAnnot(IntPtr page, int subtype);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFPage_RemoveAnnot(IntPtr page, int index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_SetRect(IntPtr annot, ref FS_RECTF rect);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_SetColor(IntPtr annot, int colorType, uint r, uint g, uint b, uint a);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_SetStringValue(IntPtr annot, byte[] key, byte[] valueUtf16);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_SetFlags(IntPtr annot, int flags);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_AppendAttachmentPoints(IntPtr annot, ref FS_QUADPOINTSF quadPoints);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_SetBorder(IntPtr annot, float horizontalRadius, float verticalRadius, float borderWidth);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_AddInkStroke(IntPtr annot, FS_POINTF* points, nuint pointCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_GetBorder(IntPtr annot, out float horizontalRadius, out float verticalRadius, out float borderWidth);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAnnot_GetInkListCount(IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAnnot_GetInkListPath(IntPtr annot, uint pathIndex, [Out] FS_POINTF[]? buffer, uint length);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_SetAP(IntPtr annot, int appearanceMode, byte[]? valueUtf16);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAnnot_GetAP(IntPtr annot, int appearanceMode, byte[]? buffer, uint buflen);

    // ---- Forms (used to render widget annotations / filled form fields) ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr document, IntPtr formInfo);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDFDOC_ExitFormFillEnvironment(IntPtr formHandle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FORM_OnAfterLoadPage(IntPtr page, IntPtr formHandle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FORM_OnBeforeClosePage(IntPtr page, IntPtr formHandle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDF_CreateNewDocument();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDF_ImportPagesByIndex(IntPtr destDoc, IntPtr srcDoc, [In] int[] pageIndices, uint length, int index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFPage_New(IntPtr document, int pageIndex, double width, double height);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDFPage_Delete(IntPtr document, int pageIndex);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDF_MovePages(IntPtr document, [In] int[] pageIndices, uint pageIndicesLen, int destPageIndex);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFPage_GenerateContent(IntPtr page);

    // ---- Interactive form fields ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_GetFormFieldType(IntPtr formHandle, IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_GetFormFieldFlags(IntPtr formHandle, IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAnnot_GetFormFieldName(IntPtr formHandle, IntPtr annot, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAnnot_GetFormFieldValue(IntPtr formHandle, IntPtr annot, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_IsChecked(IntPtr formHandle, IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_GetOptionCount(IntPtr formHandle, IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAnnot_GetOptionLabel(IntPtr formHandle, IntPtr annot, int index, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAnnot_IsOptionSelected(IntPtr formHandle, IntPtr annot, int index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FORM_OnFocus(IntPtr formHandle, IntPtr page, int modifier, double pageX, double pageY);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FORM_OnLButtonDown(IntPtr formHandle, IntPtr page, int modifier, double pageX, double pageY);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FORM_OnLButtonUp(IntPtr formHandle, IntPtr page, int modifier, double pageX, double pageY);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FORM_ForceToKillFocus(IntPtr formHandle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FORM_SelectAllText(IntPtr formHandle, IntPtr page);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FORM_ReplaceSelection(IntPtr formHandle, IntPtr page, byte[] wideText);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FORM_SetFocusedAnnot(IntPtr formHandle, IntPtr annot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FORM_SetIndexSelected(IntPtr formHandle, IntPtr page, int index, int selected);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void FPDF_FFLDraw(IntPtr formHandle, IntPtr bitmap, IntPtr page, int startX, int startY,
        int sizeX, int sizeY, int rotate, int flags);

    // ---- Embedded files (attachments) ----

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFDoc_GetAttachmentCount(IntPtr document);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFDoc_GetAttachment(IntPtr document, int index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FPDFDoc_AddAttachment(IntPtr document, byte[] nameUtf16);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFDoc_DeleteAttachment(IntPtr document, int index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAttachment_GetName(IntPtr attachment, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAttachment_HasKey(IntPtr attachment, byte[] keyUtf8);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAttachment_GetStringValue(IntPtr attachment, byte[] keyUtf8, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAttachment_SetStringValue(IntPtr attachment, byte[] keyUtf8, byte[] valueUtf16);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAttachment_GetDescription(IntPtr attachment, byte[]? buffer, uint buflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAttachment_SetDescription(IntPtr attachment, byte[] valueUtf16);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAttachment_SetFile(IntPtr attachment, IntPtr document, byte[] contents, uint len);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int FPDFAttachment_GetFile(IntPtr attachment, IntPtr buffer, uint buflen, out uint outBuflen);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint FPDFAttachment_GetSubtype(IntPtr attachment, byte[]? buffer, uint buflen);
}
