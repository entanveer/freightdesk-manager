using System.Runtime.InteropServices;

namespace FreightDesk.Manager.Printing.Native;

/// <summary>
/// Minimal PDFium binding (pdfium.dll from bblanchon.PDFium.Win32). PDFium is not thread-safe:
/// every call goes through <see cref="Gate"/>.
/// </summary>
internal static partial class Pdfium
{
    public static readonly object Gate = new();
    private static bool _initialised;

    public const int FPDF_ANNOT = 0x01;
    public const int FPDF_LCD_TEXT = 0x02;
    public const int FPDF_PRINTING = 0x800;

    public const uint White = 0xFFFFFFFF;

    [LibraryImport("pdfium")]
    private static partial void FPDF_InitLibrary();

    [LibraryImport("pdfium")]
    public static partial IntPtr FPDF_LoadMemDocument(IntPtr data, int size, IntPtr password);

    [LibraryImport("pdfium")]
    public static partial void FPDF_CloseDocument(IntPtr document);

    [LibraryImport("pdfium")]
    public static partial int FPDF_GetPageCount(IntPtr document);

    [LibraryImport("pdfium")]
    public static partial IntPtr FPDF_LoadPage(IntPtr document, int index);

    [LibraryImport("pdfium")]
    public static partial void FPDF_ClosePage(IntPtr page);

    [LibraryImport("pdfium")]
    public static partial float FPDF_GetPageWidthF(IntPtr page);

    [LibraryImport("pdfium")]
    public static partial float FPDF_GetPageHeightF(IntPtr page);

    [LibraryImport("pdfium")]
    public static partial uint FPDF_GetLastError();

    [LibraryImport("pdfium")]
    public static partial IntPtr FPDFBitmap_Create(int width, int height, int alpha);

    [LibraryImport("pdfium")]
    public static partial void FPDFBitmap_Destroy(IntPtr bitmap);

    [LibraryImport("pdfium")]
    public static partial void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [LibraryImport("pdfium")]
    public static partial IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

    [LibraryImport("pdfium")]
    public static partial int FPDFBitmap_GetStride(IntPtr bitmap);

    [LibraryImport("pdfium")]
    public static partial void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    public static void EnsureInitialised()
    {
        lock (Gate)
        {
            if (_initialised) return;
            FPDF_InitLibrary();
            _initialised = true;
        }
    }
}
