using System.Runtime.InteropServices;

namespace Printing.Worker;

internal static class Pdfium
{
    private const string Library = "pdfium.dll";

    [DllImport(Library)] internal static extern void FPDF_InitLibrary();
    [DllImport(Library)] internal static extern void FPDF_DestroyLibrary();
    [DllImport(Library)] internal static extern nint FPDF_LoadMemDocument64(nint data, nuint length, nint password);
    [DllImport(Library)] internal static extern int FPDF_GetSecurityHandlerRevision(nint document);
    [DllImport(Library)] internal static extern int FPDF_DocumentHasValidCrossReferenceTable(nint document);
    [DllImport(Library)] internal static extern int FPDF_GetPageCount(nint document);
    [DllImport(Library)] internal static extern void FPDF_CloseDocument(nint document);
    [DllImport(Library)] internal static extern nint FPDF_LoadPage(nint document, int index);
    [DllImport(Library)] internal static extern float FPDF_GetPageWidthF(nint page);
    [DllImport(Library)] internal static extern float FPDF_GetPageHeightF(nint page);
    [DllImport(Library)] internal static extern void FPDF_ClosePage(nint page);
    [DllImport(Library)] internal static extern nint FPDFBitmap_Create(int width, int height, int alpha);
    [DllImport(Library)] internal static extern nint FPDFBitmap_GetBuffer(nint bitmap);
    [DllImport(Library)] internal static extern int FPDFBitmap_GetStride(nint bitmap);
    [DllImport(Library)] internal static extern int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [DllImport(Library)] internal static extern void FPDFBitmap_Destroy(nint bitmap);
    [DllImport(Library)] internal static extern void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y,
        int width, int height, int rotation, int flags);
}
