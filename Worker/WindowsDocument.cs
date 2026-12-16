using System.Runtime.InteropServices;
using Zapqio.Runner.Module.Printing.Models;
using static Printing.Worker.WindowsQueue;

namespace Printing.Worker;

internal sealed class WindowsDocument : IPrintDocument
{
    private readonly nint _dc;
    private readonly string? _outputPath;
    private bool _started;
    public PageArea Area { get; }

    internal WindowsDocument(PrinterHandle handle, string printer, PrintPdfInput input, string? outputPath)
    {
        _outputPath = outputPath;
        _dc = CreateContext(handle, printer, input, out bool landscape);
        try
        {
            Area = Measure(input, landscape);
        }
        catch
        {
            DeleteDC(_dc);
            throw;
        }
    }

    private static nint CreateContext(PrinterHandle handle, string name, PrintPdfInput input, out bool landscape)
    {
        const int output = 2, inputAndOutput = 10, idOk = 1;
        int size = DocumentPropertiesW(0, handle, name, 0, 0, 0);
        if (size < Marshal.SizeOf<DeviceMode>())
        {
            throw new PrintFailure("PrinterUnavailable");
        }

        // Preserve the driver's private data after DEVMODEW, without changing queue preferences.
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            if (DocumentPropertiesW(0, handle, name, memory, 0, output) != idOk)
            {
                throw new PrintFailure("PrinterUnavailable");
            }

            var mode = Marshal.PtrToStructure<DeviceMode>(memory);
            if (mode.Size < Marshal.SizeOf<DeviceMode>() || mode.Size + mode.Extra > size)
            {
                throw new PrintFailure("PrinterUnavailable");
            }

            Configure(ref mode, input);
            Marshal.StructureToPtr(mode, memory, false);
            if (DocumentPropertiesW(0, handle, name, memory, memory, inputAndOutput) != idOk)
            {
                throw new PrintFailure("PaperMismatch");
            }

            mode = Marshal.PtrToStructure<DeviceMode>(memory);
            if ((mode.Fields & Copies) != 0 && mode.Copies != 1 ||
                (mode.Fields & Scale) != 0 && mode.Scale != 100 ||
                input.Orientation != null && mode.Orientation != (input.Orientation == "Landscape" ? 2 : 1))
            {
                throw new PrintFailure("PaperMismatch");
            }

            landscape = mode.Orientation == 2;
            var dc = CreateDCW("WINSPOOL", name, null, memory);
            return dc != 0 ? dc : throw new PrintFailure("PrinterUnavailable");
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    private const uint Copies = 0x100, Scale = 0x10;

    private static void Configure(ref DeviceMode mode, PrintPdfInput input)
    {
        const uint orientation = 1, paperSize = 2, length = 4, width = 8, formName = 0x10000;
        mode.Fields |= Copies | Scale;
        mode.Copies = 1;
        mode.Scale = 100;
        if (input.Orientation != null)
        {
            mode.Fields |= orientation;
            mode.Orientation = (short)(input.Orientation == "Landscape" ? 2 : 1);
        }

        if (input.PaperWidthMm is decimal w && input.PaperHeightMm is decimal h)
        {
            mode.Fields = (mode.Fields & ~(paperSize | formName)) | length | width;
            mode.PaperSize = 0;
            mode.Width = checked((short)(w * 10));
            mode.Length = checked((short)(h * 10));
        }
    }

    private PageArea Measure(PrintPdfInput input, bool landscape)
    {
        const int horzRes = 8, vertRes = 10, logPixelsX = 88, logPixelsY = 90;
        const int physicalWidth = 110, physicalHeight = 111, offsetX = 112, offsetY = 113;
        int Cap(int cap) => GetDeviceCaps(_dc, cap);
        var area = new PageArea(Cap(horzRes), Cap(vertRes), Cap(logPixelsX), Cap(logPixelsY));
        int w = Cap(physicalWidth), h = Cap(physicalHeight);
        if (Cap(offsetX) < 0 || Cap(offsetY) < 0 || (long)Cap(offsetX) + area.Width > w + 1L ||
            (long)Cap(offsetY) + area.Height > h + 1L)
        {
            throw new PrintFailure("PaperMismatch");
        }

        if (input.PaperWidthMm is decimal width && input.PaperHeightMm is decimal height)
        {
            if (landscape)
            {
                (width, height) = (height, width);
            }

            if (Math.Abs(w - (double)width * area.DpiX / 25.4) > 1 ||
                Math.Abs(h - (double)height * area.DpiY / 25.4) > 1)
            {
                throw new PrintFailure("PaperMismatch");
            }
        }

        return area;
    }

    public int Start(string documentName)
    {
        var info = new DocInfo { Size = Marshal.SizeOf<DocInfo>(), Name = documentName, Output = _outputPath };
        int id = StartDocW(_dc, ref info);
        _started = id > 0;
        return _started ? id : throw new PrintFailure("StartFailed");
    }

    public void Write(int pageNumber, Raster page)
    {
        var (x, y, w, h) = page.Layout;
        var bitmap = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
        const uint srcCopy = 0x00CC0020;
        if (StartPage(_dc) <= 0 ||
            StretchDIBits(_dc, x, y, w, h, 0, 0, w, h, page.Pixels, ref bitmap, 0, srcCopy) != h ||
            EndPage(_dc) <= 0)
        {
            throw new PrintFailure("PageFailed");
        }
    }

    public void Finish()
    {
        if (EndDoc(_dc) <= 0)
        {
            throw new PrintFailure("EndFailed");
        }

        _started = false;
    }

    public void Dispose()
    {
        if (_started)
        {
            AbortDoc(_dc);
        }

        DeleteDC(_dc);
    }

    // Public prefix of DEVMODEW. Leave all other settings and private driver data intact.
    [StructLayout(LayoutKind.Explicit, Size = 88)]
    private struct DeviceMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(70)] public ushort Extra;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(76)] public short Orientation;
        [FieldOffset(78)] public short PaperSize;
        [FieldOffset(80)] public short Length;
        [FieldOffset(82)] public short Width;
        [FieldOffset(84)] public short Scale;
        [FieldOffset(86)] public short Copies;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo
    {
        public int Size;
        public string Name;
        public string? Output;
        public nint DataType;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public ushort Planes, BitCount;
    }

    private const string Gdi = "gdi32.dll";

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DocumentPropertiesW(nint window, PrinterHandle printer, string name, nint output, nint input, int flags);

    [DllImport(Gdi, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateDCW(string driver, string device, string? port, nint mode);

    [DllImport(Gdi)] private static extern bool DeleteDC(nint dc);
    [DllImport(Gdi)] private static extern int GetDeviceCaps(nint dc, int index);
    [DllImport(Gdi, ExactSpelling = true)] private static extern int StartDocW(nint dc, ref DocInfo info);
    [DllImport(Gdi)] private static extern int StartPage(nint dc);
    [DllImport(Gdi)] private static extern int StretchDIBits(nint dc, int x, int y, int width, int height,
        int sourceX, int sourceY, int sourceWidth, int sourceHeight, nint pixels, ref BitmapInfo info, uint usage, uint operation);
    [DllImport(Gdi)] private static extern int EndPage(nint dc);
    [DllImport(Gdi)] private static extern int EndDoc(nint dc);
    [DllImport(Gdi)] private static extern int AbortDoc(nint dc);
}
