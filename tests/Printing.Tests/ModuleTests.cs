using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Zapqio.Runner.Core;
using Zapqio.Runner.Module.Printing.Methods;
using Zapqio.Runner.Module.Printing.Models;
using Zapqio.Runner.Module.Printing.Services;

namespace Printing.Tests;

public sealed class ModuleTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("printing-tests-").FullName;
    private PrintingClient Simulator => new(_directory, true);
    private static string Example => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "input.json"));

    private static async Task<string> Invoke(IRunnerMethod method, Guid id, string json)
    {
        using var context = JobContext.Begin(new JobContext(id, Guid.NewGuid(), method.NameMethod()));
        return await method.Run(json);
    }

    [Fact]
    public void ContractUsesPipelineFieldNames()
    {
        var input = JsonSerializer.Deserialize<PrintPdfInput>(Example)!;
        Assert.Equal("Test 100x150", input.PrinterName);
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "examples", "label.pdf"));
        Assert.Equal(bytes, Convert.FromBase64String(input.PdfBase64));
        Assert.Equal("printing-preview-pdf", new PreviewPdf(Simulator).NameMethod());
        Assert.Equal("printing-get-printers", new GetPrinters(Simulator).NameMethod());
        Assert.Equal("printing-print-pdf", new PrintPdf(Simulator).NameMethod());
        Assert.Equal("printing-get-print-job-status", new GetPrintJobStatus(Simulator).NameMethod());
    }

    [Theory]
    [InlineData("path")]
    [InlineData("previewUserSid")]
    [InlineData("printerName")]
    public async Task PipelineCannotSelectThePreviewDestination(string field)
    {
        var input = new JsonObject { ["pdfBase64"] = "AAAA", [field] = "test" };
        var error = await Assert.ThrowsAsync<PrintFailure>(() => new PreviewPdf(Simulator).Run(input.ToJsonString()));
        Assert.Equal("InvalidInput", error.Message);
    }

    [WindowsFact]
    public async Task PreviewIsOptInAndValidatesTheDocumentBeforeConnecting()
    {
        var method = new PreviewPdf(new PrintingClient(_directory, false));
        var settings = Path.Combine(_directory, "printing.json");
        var input = JsonSerializer.Serialize(new PreviewPdfInput("AAAA"));
        File.WriteAllText(settings, """{"allowedPrinters":[]}""");
        var disabled = await Assert.ThrowsAsync<PrintFailure>(() => method.Run(input));
        Assert.Equal("PreviewDisabled", disabled.Message);
        File.WriteAllText(settings, """{"allowedPrinters":[],"previewUserSid":"S-1-0-0"}""");
        var invalid = await Assert.ThrowsAsync<PrintFailure>(() => method.Run(input));
        Assert.Equal("InvalidPdf", invalid.Message);
    }

    [WindowsFact]
    public async Task PreviewChecksTheViewerAndTransfersOnlyThePdfWithoutAQueueOrRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var settings = Path.Combine(_directory, "printing.json");
        var method = new PreviewPdf(new PrintingClient(_directory, false));
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "examples", "labels.pdf"));
        var input = JsonSerializer.Serialize(new PreviewPdfInput(Convert.ToBase64String(bytes)));
        using var server = new NamedPipeServerStream($"Zapq.Printing.Preview.{sid}", PipeDirection.InOut,
            1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        File.WriteAllText(settings, """{"allowedPrinters":[],"previewUserSid":"S-1-0-0"}""");
        var wrongUser = method.Run(input);
        await server.WaitForConnectionAsync(token);
        var rejected = await Assert.ThrowsAsync<PrintFailure>(() => wrongUser.WaitAsync(token));
        Assert.Equal("PreviewUserMismatch", rejected.Message);
        Assert.Equal(-1, server.ReadByte());
        server.Disconnect();

        var owner = server.GetAccessControl().GetOwner(typeof(SecurityIdentifier))!.Value;
        File.WriteAllText(settings, JsonSerializer.Serialize(new { allowedPrinters = Array.Empty<string>(), previewUserSid = owner }));
        var result = method.Run(input);
        await server.WaitForConnectionAsync(token);
        var received = new byte[bytes.Length + sizeof(int)];
        await server.ReadExactlyAsync(received, token);
        Assert.Equal(bytes.Length, BitConverter.ToInt32(received));
        Assert.Equal(bytes, received[sizeof(int)..]);
        Assert.False(result.IsCompleted);
        server.WriteByte(1);
        var reply = JsonSerializer.Deserialize<PreviewPdfOutput>(await result.WaitAsync(token))!;
        Assert.Equal("PreviewRequested", reply.Status);
        Assert.Equal(2, reply.Pages);
        Assert.False(Directory.Exists(Path.Combine(_directory, "Printing")));
    }

    [Fact]
    public async Task MissingContextCannotPrint()
    {
        var error = await Assert.ThrowsAsync<PrintFailure>(() => new PrintPdf(Simulator).Run(Example));
        Assert.Equal("MissingJobContext", error.Message);
    }

    [Theory]
    [InlineData("printerName", "   ", "InvalidPrinter")]
    [InlineData("pdfBase64", "", "InvalidBase64")]
    [InlineData("paperWidthMm", null, "InvalidPaperSize")]
    [InlineData("orientation", "UpsideDown", "InvalidSettings")]
    [InlineData("scaleMode", "Stretch", "InvalidSettings")]
    [InlineData("documentName", "bad\nname", "InvalidDocumentName")]
    [InlineData("simulate", "true", "InvalidInput")]
    [InlineData("pdfOutputDirectory", "custom", "InvalidInput")]
    [InlineData("outputPath", "custom.pdf", "InvalidInput")]
    public async Task RejectsInvalidParametersWithoutDisclosingPdf(string field, string? value, string expected)
    {
        var input = JsonNode.Parse(Example)!;
        input[field] = value;
        var error = await Assert.ThrowsAsync<PrintFailure>(() => Invoke(new PrintPdf(Simulator), Guid.NewGuid(), input.ToJsonString()));
        Assert.Equal(expected, error.Message);
        Assert.DoesNotContain("JVBER", error.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public async Task RejectsInvalidCopies(int copies)
    {
        var input = JsonNode.Parse(Example)!;
        input["copies"] = copies;
        var error = await Assert.ThrowsAsync<PrintFailure>(() => Invoke(new PrintPdf(Simulator), Guid.NewGuid(), input.ToJsonString()));
        Assert.Equal("InvalidSettings", error.Message);
    }

    [Fact]
    public async Task RejectsOversizedBase64BeforeStartingWorker()
    {
        var input = JsonNode.Parse(Example)!;
        input["pdfBase64"] = new string('A', 2800000);
        var error = await Assert.ThrowsAsync<PrintFailure>(() => Invoke(new PrintPdf(Simulator), Guid.NewGuid(), input.ToJsonString()));
        Assert.Equal("LimitExceeded", error.Message);
    }

    [WindowsFact]
    public async Task WorkerRestartsReplayTheSameResultAndStatusUsesOriginalId()
    {
        var printers = JsonSerializer.Deserialize<GetPrintersOutput>(await new GetPrinters(Simulator).Run("{}"))!;
        Assert.Contains(printers.Printers, p => p.PrinterName == "Test 100x150");
        var id = Guid.NewGuid();
        var result = await Invoke(new PrintPdf(Simulator), id, Example);
        var print = JsonSerializer.Deserialize<PrintPdfOutput>(result)!;
        Assert.Equal(id, print.JobId);
        Assert.True(print.PrintJobId > 0);
        Assert.Equal(result, await Invoke(new PrintPdf(Simulator), id, Example));
        var json = JsonSerializer.Serialize(new { jobId = id });
        var status = await Invoke(new GetPrintJobStatus(Simulator), Guid.NewGuid(), json);
        var output = JsonSerializer.Deserialize<GetPrintJobStatusOutput>(status)!;
        Assert.Equal(id, output.JobId);
        Assert.Equal(print.PrintJobId, output.PrintJobId);
        Assert.Equal("Queued", output.SubmissionStatus);
        Assert.Equal("NotInQueue", output.QueueStatus);

        var changed = JsonNode.Parse(Example)!;
        changed["copies"] = 2;
        var error = await Assert.ThrowsAsync<PrintFailure>(() => Invoke(new PrintPdf(Simulator), id, changed.ToJsonString()));
        Assert.Equal("JobConflict", error.Message);
        var another = await Invoke(new PrintPdf(Simulator), Guid.NewGuid(), changed.ToJsonString());
        Assert.Equal(2, JsonSerializer.Deserialize<PrintPdfOutput>(another)!.Copies);
    }

    [WindowsFact]
    public async Task DoesNotRecreateMissingRegistryOrUseDefaultPrinter()
    {
        var client = new PrintingClient(_directory, false);
        File.WriteAllText(Path.Combine(_directory, "printing.json"), """{"allowedPrinters":[]}""");
        var error = await Assert.ThrowsAsync<PrintFailure>(() => Invoke(new PrintPdf(client), Guid.NewGuid(), Example));
        Assert.Equal("RegistryUnavailable", error.Message);
        Assert.False(File.Exists(Path.Combine(_directory, "Printing", "jobs.db")));
    }

    [WindowsFact]
    public async Task RefusesUnknownQueueAndAllowsRetryAfterPreflightError()
    {
        var id = Guid.NewGuid();
        var input = JsonNode.Parse(Example)!;
        input["printerName"] = "Unknown";
        var method = new PrintPdf(Simulator);
        var error = await Assert.ThrowsAsync<PrintFailure>(() => Invoke(method, id, input.ToJsonString()));
        Assert.Equal("PrinterUnavailable", error.Message);
        await Invoke(method, id, Example);
    }

    [WindowsFact]
    public async Task ParallelAttemptsReturnAtMostOneQueueNumberAcrossWorkerProcesses()
    {
        var id = Guid.NewGuid();
        var method = new PrintPdf(Simulator);
        var input = Example;
        async Task<string?> Attempt()
        {
            try
            {
                return await Invoke(method, id, input);
            }
            catch (PrintFailure error) when (error.Message == "JobInProgress")
            {
                return null;
            }
        }

        var calls = await Task.WhenAll(Attempt(), Attempt(), Attempt());
        var completed = calls.Where(value => value != null).ToList();
        Assert.NotEmpty(completed);
        var replay = await Invoke(method, id, input);
        Assert.All(completed, result => Assert.Equal(replay, result));
    }

    [WindowsFact]
    public async Task TwoMiBDocumentPassesThroughTheWorkerPipe()
    {
        var input = JsonSerializer.Deserialize<PrintPdfInput>(Example)!;
        byte[] source = Convert.FromBase64String(input.PdfBase64);
        int start = source.AsSpan().LastIndexOf("startxref"u8);
        var padded = new byte[PrintLimits.MaxBytes];
        Array.Fill(padded, (byte)' ');
        source.AsSpan(0, start).CopyTo(padded);
        source.AsSpan(start).CopyTo(padded.AsSpan(padded.Length - (source.Length - start)));
        var full = input with { PdfBase64 = Convert.ToBase64String(padded) };
        var result = await Invoke(new PrintPdf(Simulator), Guid.NewGuid(), JsonSerializer.Serialize(full));
        Assert.Equal(1, JsonSerializer.Deserialize<PrintPdfOutput>(result)!.Pages);
    }

    public void Dispose() => Directory.Delete(_directory, true);
}

internal sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
        {
            Skip = "The worker and PDFium are Windows x64 binaries.";
        }
    }
}
