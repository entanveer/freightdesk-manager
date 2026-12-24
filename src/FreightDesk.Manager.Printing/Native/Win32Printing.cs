using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FreightDesk.Manager.Printing.Native;

/// <summary>winspool.drv and gdi32.dll entry points (plan §2.5: P/Invoke, not System.Drawing.Printing in a service).</summary>
[SupportedOSPlatform("windows")]
internal static partial class Win32Printing
{
    public const uint PRINTER_ENUM_LOCAL = 0x00000002;
    public const uint PRINTER_ENUM_CONNECTIONS = 0x00000004;

    public const int DM_OUT_BUFFER = 2;
    public const int DM_IN_BUFFER = 8;
    public const uint DM_ORIENTATION = 0x00000001;
    public const uint DM_PAPERSIZE = 0x00000002;
    public const uint DM_PAPERLENGTH = 0x00000004;
    public const uint DM_PAPERWIDTH = 0x00000008;
    public const uint DM_COPIES = 0x00000100;

    // DEVMODEW offsets: dmDeviceName WCHAR[32] (0–63), dmSpecVersion 64, dmDriverVersion 66, dmSize 68,
    // dmDriverExtra 70, dmFields 72, then the printer union: dmOrientation 76, dmPaperSize 78,
    // dmPaperLength 80, dmPaperWidth 82, dmScale 84, dmCopies 86.
    public const int DevModeFieldsOffset = 72;
    public const int DevModePaperSizeOffset = 78;
    public const int DevModePaperLengthOffset = 80;
    public const int DevModePaperWidthOffset = 82;

    public const ushort DC_PAPERS = 2;
    public const ushort DC_PAPERNAMES = 16;

    public const int HORZRES = 8, VERTRES = 10, LOGPIXELSX = 88, LOGPIXELSY = 90;
    public const int PHYSICALWIDTH = 110, PHYSICALHEIGHT = 111, PHYSICALOFFSETX = 112, PHYSICALOFFSETY = 113;

    public const uint DIB_RGB_COLORS = 0;
    public const uint SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    public struct PRINTER_INFO_2
    {
        public IntPtr pServerName, pPrinterName, pShareName, pPortName, pDriverName, pComment, pLocation, pDevMode,
            pSepFile, pPrintProcessor, pDatatype, pParameters, pSecurityDescriptor;
        public uint Attributes, Priority, DefaultPriority, StartTime, UntilTime, Status, cJobs, AveragePPM;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DOCINFOW
    {
        public int cbSize;
        public IntPtr lpszDocName;
        public IntPtr lpszOutput;
        public IntPtr lpszDatatype;
        public uint fwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DOC_INFO_1
    {
        public IntPtr pDocName;
        public IntPtr pOutputFile;
        public IntPtr pDatatype;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [LibraryImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumPrinters(uint flags, string? name, uint level, IntPtr buffer, uint cbBuf, out uint needed, out uint returned);

    [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ClosePrinter(IntPtr handle);

    [LibraryImport("winspool.drv", EntryPoint = "DocumentPropertiesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int DocumentProperties(IntPtr hwnd, IntPtr printer, string deviceName, IntPtr devModeOut, IntPtr devModeIn, int mode);

    [LibraryImport("winspool.drv", EntryPoint = "DeviceCapabilitiesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int DeviceCapabilities(string device, string? port, ushort capability, IntPtr output, IntPtr devMode);

    [LibraryImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true)]
    public static partial int StartDocPrinter(IntPtr printer, uint level, ref DOC_INFO_1 docInfo);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool StartPagePrinter(IntPtr printer);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WritePrinter(IntPtr printer, IntPtr buffer, int count, out int written);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EndPagePrinter(IntPtr printer);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EndDocPrinter(IntPtr printer);

    [LibraryImport("gdi32.dll", EntryPoint = "CreateDCW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr CreateDC(string driver, string device, string? output, IntPtr devMode);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteDC(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    public static partial int GetDeviceCaps(IntPtr hdc, int index);

    [LibraryImport("gdi32.dll", EntryPoint = "StartDocW", SetLastError = true)]
    public static partial int StartDoc(IntPtr hdc, ref DOCINFOW info);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial int StartPage(IntPtr hdc);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial int EndPage(IntPtr hdc);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial int EndDoc(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    public static partial int AbortDoc(IntPtr hdc);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    public static partial int StretchDIBits(IntPtr hdc, int xDest, int yDest, int destWidth, int destHeight, int xSrc, int ySrc,
        int srcWidth, int srcHeight, IntPtr bits, ref BITMAPINFOHEADER info, uint usage, uint rop);

    public static Win32Exception LastError(string what) => new(Marshal.GetLastPInvokeError(), what);
}
