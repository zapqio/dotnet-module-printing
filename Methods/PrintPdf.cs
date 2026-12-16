using Zapqio.Runner.Core;
using Zapqio.Runner.Module.Printing.Models;
using Zapqio.Runner.Module.Printing.Services;

namespace Zapqio.Runner.Module.Printing.Methods;

public sealed class PrintPdf(PrintingClient client) : IRunnerMethod
{
    public string NameMethod() => "printing-print-pdf";
    public Type InData() => typeof(PrintPdfInput);
    public Type OutData() => typeof(PrintPdfOutput);

    public Task<string> Run(string data)
    {
        var jobId = JobContext.Current?.JobId ?? Guid.Empty;
        if (jobId == Guid.Empty)
        {
            throw new PrintFailure("MissingJobContext");
        }

        var input = PrintingClient.Read<PrintPdfInput>(data);
        if (string.IsNullOrWhiteSpace(input.PrinterName) || input.PrinterName.Length > 256 ||
            input.PrinterName.Any(char.IsControl))
        {
            throw new PrintFailure("InvalidPrinter");
        }

        if (input.DocumentName is { } name &&
            (name.Length > 60 || name.Any(char.IsControl) || string.IsNullOrWhiteSpace(name)))
        {
            throw new PrintFailure("InvalidDocumentName");
        }

        if (input.Copies is < 1 or > 10 || input.ScaleMode is not ("ActualSize" or "Fit") ||
            input.Orientation is not (null or "Portrait" or "Landscape"))
        {
            throw new PrintFailure("InvalidSettings");
        }

        if (input.PaperWidthMm.HasValue != input.PaperHeightMm.HasValue ||
            !ValidDimension(input.PaperWidthMm) || !ValidDimension(input.PaperHeightMm))
        {
            throw new PrintFailure("InvalidPaperSize");
        }

        PrintLimits.ValidateBase64(input.PdfBase64);

        return client.InvokeAsync("print", jobId, input with
        {
            PrinterName = input.PrinterName.Trim(),
            DocumentName = input.DocumentName?.Trim()
        });
    }

    private static bool ValidDimension(decimal? value) =>
        value is null || value is > 0 and <= 3276.7m && decimal.Round(value.Value, 1) == value;
}
