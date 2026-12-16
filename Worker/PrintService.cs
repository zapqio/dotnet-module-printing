using System.Security.Cryptography;
using System.Text.Json;
using Zapqio.Runner.Module.Printing.Models;

namespace Printing.Worker;

internal interface IPrintQueue
{
    PrinterInfo[] List(string[] allowed);
    IPrintDocument Prepare(string printer, PrintPdfInput input);
    string Status(SavedJob job);
}

internal interface IPrintDocument : IDisposable
{
    PageArea Area { get; }
    int Start(string documentName);
    void Write(int pageNumber, Raster page);
    void Finish();
}

internal sealed class PrintService(IPrintQueue queue, JobStore store)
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
        var fingerprint = Fingerprint(input, bytes);
        if (store.Find(id) is { } saved)
        {
            return Replay(saved, fingerprint);
        }

        var printer = queue.List(request.AllowedPrinters).FirstOrDefault(p =>
            string.Equals(p.PrinterName, input.PrinterName, StringComparison.OrdinalIgnoreCase))
            ?? throw new PrintFailure("PrinterUnavailable");

        using var pdf = new PdfDocument(bytes, input.Copies);
        using var document = queue.Prepare(printer.PrinterName, input);
        var layouts = pdf.Measure(document.Area, input.ScaleMode);
        var job = new SavedJob(id, fingerprint, printer.PrinterName, $"ZQ-{id:N}",
            layouts.Length, input.Copies, null, "Submitting");

        if (!store.Reserve(job))
        {
            return Replay(store.Find(id) ?? throw new PrintFailure("RegistryUnavailable"), fingerprint);
        }

        int? number = null;
        try
        {
            number = document.Start(input.DocumentName is null ? job.Marker : $"{job.Marker} {input.DocumentName}");
            store.Update(id, number, "Submitting");
            for (var copy = 0; copy < input.Copies; copy++)
            {
                for (var page = 0; page < layouts.Length; page++)
                {
                    using var bitmap = pdf.Render(page, layouts[page]);
                    document.Write(page, bitmap);
                }
            }

            document.Finish();
            store.Update(id, number, "Queued");
            return (job with { PrintJobId = number }).Result();
        }
        catch
        {
            try
            {
                store.Update(id, number, "OutcomeUnknown");
            }
            catch
            {
                // A durable Submitting row already prevents replay after loss of the disk.
            }

            throw new PrintFailure("OutcomeUnknown");
        }
    }

    public GetPrintJobStatusOutput Status(Guid id, string[] allowed)
    {
        var job = store.Find(id) ?? throw new PrintFailure("JobNotFound");
        if (!allowed.Contains(job.Printer, StringComparer.OrdinalIgnoreCase))
        {
            throw new PrintFailure("PrinterUnavailable");
        }

        var status = job.PrintJobId.HasValue ? queue.Status(job) : "Unknown";
        return new(id, job.Printer, job.PrintJobId, job.State == "Submitting" ? "OutcomeUnknown" : job.State, status);
    }

    private static PrintPdfOutput Replay(SavedJob job, string fingerprint)
    {
        if (job.Fingerprint != fingerprint)
        {
            throw new PrintFailure("JobConflict");
        }

        if (job.State != "Queued" || job.PrintJobId is not > 0)
        {
            throw new PrintFailure("OutcomeUnknown");
        }

        return job.Result();
    }

    private static string Fingerprint(PrintPdfInput input, byte[] bytes)
    {
        var normalized = new
        {
            Printer = input.PrinterName.ToUpperInvariant(),
            PdfHash = Convert.ToHexString(SHA256.HashData(bytes)),
            input.DocumentName,
            input.Copies,
            WidthTenths = (int?)(input.PaperWidthMm * 10),
            HeightTenths = (int?)(input.PaperHeightMm * 10),
            input.Orientation,
            input.ScaleMode
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(normalized)));
    }
}
