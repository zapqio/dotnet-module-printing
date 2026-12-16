namespace Zapqio.Runner.Module.Printing.Models;

// Private pipe protocol. The pipeline can only supply the typed method payload.
internal sealed record WorkerRequest(
    string Operation, string[] AllowedPrinters, string Database,
    Guid JobId = default, PrintPdfInput? Document = null, bool Simulate = false,
    PreviewPdfInput? Preview = null, string? PreviewUserSid = null, string? PdfOutputDirectory = null);

internal sealed class PrintFailure(string code) : Exception(code);
