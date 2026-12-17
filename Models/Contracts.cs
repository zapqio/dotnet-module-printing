using System.Text.Json.Serialization;

namespace Zapqio.Runner.Module.Printing.Models;

public sealed record GetPrintersInput;
public sealed record PrinterInfo(
    [property: JsonPropertyName("printerName")] string PrinterName,
    [property: JsonPropertyName("isDefault")] bool IsDefault);
public sealed record GetPrintersOutput([property: JsonPropertyName("printers")] PrinterInfo[] Printers);

public sealed record PreviewPdfInput([property: JsonPropertyName("pdfBase64")] string PdfBase64);
public sealed record PreviewPdfOutput(
    [property: JsonPropertyName("pages")] int Pages,
    [property: JsonPropertyName("status")] string Status);

public sealed record PrintPdfInput
{
    [JsonPropertyName("printerName")]
    public required string PrinterName { get; init; }

    [JsonPropertyName("pdfBase64")]
    public required string PdfBase64 { get; init; }

    [JsonPropertyName("documentName")]
    public string? DocumentName { get; init; }

    [JsonPropertyName("copies")]
    public int Copies { get; init; } = 1;

    [JsonPropertyName("paperWidthMm")]
    public decimal? PaperWidthMm { get; init; }

    [JsonPropertyName("paperHeightMm")]
    public decimal? PaperHeightMm { get; init; }

    [JsonPropertyName("orientation")]
    public string? Orientation { get; init; }

    [JsonPropertyName("scaleMode")]
    public string ScaleMode { get; init; } = "ActualSize";
}

public sealed record PrintPdfOutput(
    [property: JsonPropertyName("jobId")] Guid JobId,
    [property: JsonPropertyName("printerName")] string PrinterName,
    [property: JsonPropertyName("printJobId")] int PrintJobId,
    [property: JsonPropertyName("pages")] int Pages,
    [property: JsonPropertyName("copies")] int Copies)
{
    [JsonPropertyName("success")]
    public bool Success => true;

    [JsonPropertyName("status")]
    public string Status => "Queued";
}

public sealed record GetPrintJobStatusInput([property: JsonPropertyName("jobId")] Guid JobId);
public sealed record GetPrintJobStatusOutput(
    [property: JsonPropertyName("jobId")] Guid JobId,
    [property: JsonPropertyName("printerName")] string? PrinterName,
    [property: JsonPropertyName("printJobId")] int? PrintJobId,
    [property: JsonPropertyName("submissionStatus")] string SubmissionStatus,
    [property: JsonPropertyName("queueStatus")] string QueueStatus);
