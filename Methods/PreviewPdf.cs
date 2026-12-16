using Zapqio.Runner.Core;
using Zapqio.Runner.Module.Printing.Models;
using Zapqio.Runner.Module.Printing.Services;

namespace Zapqio.Runner.Module.Printing.Methods;

public sealed class PreviewPdf(PrintingClient client) : IRunnerMethod
{
    public string NameMethod() => "printing-preview-pdf";
    public Type InData() => typeof(PreviewPdfInput);
    public Type OutData() => typeof(PreviewPdfOutput);

    public Task<string> Run(string data)
    {
        var input = PrintingClient.Read<PreviewPdfInput>(data);
        PrintLimits.ValidateBase64(input.PdfBase64);
        return client.InvokeAsync("preview", preview: input);
    }
}
