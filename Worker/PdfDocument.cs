using System.Runtime.InteropServices;
using Zapqio.Runner.Module.Printing.Models;
using static Printing.Worker.Pdfium;

namespace Printing.Worker;

// Each worker executes exactly one request on one thread. PDFium never runs in the runner.
internal sealed class PdfDocument : IDisposable
{
    private GCHandle _buffer;
    private readonly nint _handle;
    private readonly int _pages;

    public int PageCount => _pages;

    internal static byte[] Decode(string value)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            throw new PrintFailure("InvalidBase64");
        }

        if (bytes.Length > PrintLimits.MaxBytes)
        {
            throw new PrintFailure("LimitExceeded");
        }

        if (!bytes.AsSpan().StartsWith("%PDF-"u8) || bytes.AsSpan().LastIndexOf("%%EOF"u8) < 0)
        {
            throw new PrintFailure("InvalidPdf");
        }

        return bytes;
    }

    public PdfDocument(byte[] bytes, int copies)
    {
        FPDF_InitLibrary();
        try
        {
            _buffer = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            _handle = FPDF_LoadMemDocument64(_buffer.AddrOfPinnedObject(), (nuint)bytes.Length, 0);
            if (_handle == 0 || FPDF_GetSecurityHandlerRevision(_handle) >= 0 ||
                FPDF_DocumentHasValidCrossReferenceTable(_handle) == 0)
            {
                throw new PrintFailure("InvalidPdf");
            }

            _pages = FPDF_GetPageCount(_handle);
            if (_pages <= 0)
            {
                throw new PrintFailure("InvalidPdf");
            }

            if (_pages > PrintLimits.MaxPages || _pages * copies > PrintLimits.MaxPrintedPages)
            {
                throw new PrintFailure("LimitExceeded");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public Layout[] Measure(PageArea area, string scaleMode)
    {
        var pages = new Layout[_pages];
        for (int index = 0; index < pages.Length; index++)
        {
            var page = Load(index);
            try
            {
                pages[index] = area.Fit(FPDF_GetPageWidthF(page), FPDF_GetPageHeightF(page), scaleMode);
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        }

        return pages;
    }

    public Raster Render(int index, Layout layout)
    {
        var page = Load(index);
        try
        {
            return new Raster(page, layout);
        }
        finally
        {
            FPDF_ClosePage(page);
        }
    }

    private nint Load(int index)
    {
        nint page = FPDF_LoadPage(_handle, index);
        return page != 0 ? page : throw new PrintFailure("InvalidPdf");
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            FPDF_CloseDocument(_handle);
        }

        if (_buffer.IsAllocated)
        {
            _buffer.Free();
        }

        FPDF_DestroyLibrary();
    }
}

internal sealed class Raster : IDisposable
{
    private readonly nint _bitmap;
    public Layout Layout { get; }
    public nint Pixels { get; }

    internal Raster(nint page, Layout layout)
    {
        Layout = layout;
        int w = layout.Width, h = layout.Height;
        _bitmap = FPDFBitmap_Create(w, h, 0);
        if (_bitmap == 0)
        {
            throw new PrintFailure("RenderFailed");
        }

        try
        {
            Pixels = FPDFBitmap_GetBuffer(_bitmap);
            if (Pixels == 0 || FPDFBitmap_GetStride(_bitmap) != w * 4 ||
                FPDFBitmap_FillRect(_bitmap, 0, 0, w, h, 0xffffffff) == 0)
            {
                throw new PrintFailure("RenderFailed");
            }

            // PDFium already includes the PDF's /Rotate in the page dimensions and render.
            const int annotationsAndPrinting = 0x01 | 0x800;
            FPDF_RenderPageBitmap(_bitmap, page, 0, 0, w, h, 0, annotationsAndPrinting);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose() => FPDFBitmap_Destroy(_bitmap);
}
