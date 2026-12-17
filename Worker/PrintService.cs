using Zapqio.Runner.Module.Printing.Models;

namespace Printing.Worker;

internal interface IPrintQueue
{
    PrinterInfo[] List(string[] allowed);
    IPrintDocument Prepare(string printer, PrintPdfInput input);
    (int Number, string Status)? FindJob(string printer, string marker);
}

internal interface IPrintDocument : IDisposable
{
    PageArea Area { get; }
    int Start(string documentName);
    void Write(int pageNumber, Raster page);
    void Finish();
}

internal sealed class PrintService(IPrintQueue queue)
{
    public PrintPdfOutput Print(WorkerRequest request)
    {
        var input = request.Document ?? throw new PrintFailure("InvalidInput");
        var id = request.JobId;
        if (id == Guid.Empty)
        {
            throw new PrintFailure("MissingJobContext");
        }

        var bytes = PdfDocument.Decode(input.PdfBase64);
        var printer = queue.List(request.AllowedPrinters).FirstOrDefault(p =>
            string.Equals(p.PrinterName, input.PrinterName, StringComparison.OrdinalIgnoreCase))
            ?? throw new PrintFailure("PrinterUnavailable");

        using var pdf = new PdfDocument(bytes, input.Copies);
        using var document = queue.Prepare(printer.PrinterName, input);
        var layouts = pdf.Measure(document.Area, input.ScaleMode);
        var marker = Marker(id);
        try
        {
            var number = document.Start(input.DocumentName is null ? marker : $"{marker} {input.DocumentName}");
            for (var copy = 0; copy < input.Copies; copy++)
            {
                for (var page = 0; page < layouts.Length; page++)
                {
                    using var bitmap = pdf.Render(page, layouts[page]);
                    document.Write(page, bitmap);
                }
            }

            document.Finish();
            return new PrintPdfOutput(id, printer.PrinterName, number, layouts.Length, input.Copies);
        }
        catch
        {
            throw new PrintFailure("OutcomeUnknown");
        }
    }

    public GetPrintJobStatusOutput Status(Guid id, string[] allowed)
    {
        var marker = Marker(id);
        foreach (var printer in queue.List(allowed))
        {
            if (queue.FindJob(printer.PrinterName, marker) is { } job)
            {
                return new(id, printer.PrinterName, job.Number, "Queued", job.Status);
            }
        }

        return new(id, null, null, "Unknown", "NotInQueue");
    }

    private static string Marker(Guid id) => $"ZQ-{id:N}";
}
