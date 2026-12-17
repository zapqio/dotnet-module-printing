using Zapqio.Runner.Module.Printing.Models;

namespace Printing.Worker;

internal sealed class SimulatedQueue : IPrintQueue
{
    public PrinterInfo[] List(string[] allowed) => allowed.Select(name => new PrinterInfo(name, false)).ToArray();

    public IPrintDocument Prepare(string printer, PrintPdfInput input)
    {
        var (width, height) = printer == "Test A4" ? (210, 297) : (100, 150);
        if (input.PaperWidthMm != null && (input.PaperWidthMm != width || input.PaperHeightMm != height))
        {
            throw new PrintFailure("PaperMismatch");
        }

        if (input.Orientation == "Landscape")
        {
            (width, height) = (height, width);
        }

        static int Pixels(int mm) => (int)Math.Round(mm * 203 / 25.4);
        return new SimulatedDocument(new PageArea(Pixels(width), Pixels(height), 203, 203));
    }

    public (int Number, string Status)? FindJob(string printer, string marker) => null;

    private sealed class SimulatedDocument(PageArea area) : IPrintDocument
    {
        public PageArea Area => area;
        public int Start(string documentName) => Random.Shared.Next(1, int.MaxValue);
        public void Write(int pageNumber, Raster page) { }
        public void Finish() { }
        public void Dispose() { }
    }
}
