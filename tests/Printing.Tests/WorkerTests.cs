extern alias Worker;

using Xunit;
using W = Worker::Printing.Worker;
using M = Worker::Zapqio.Runner.Module.Printing.Models;

namespace Printing.Tests;

public sealed class WorkerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("printing-worker-").FullName;
    private readonly Guid _jobId = Guid.NewGuid();
    private readonly FakeQueue _queue = new();

    private M.WorkerRequest Request(string file = "examples/labels.pdf", int copies = 3)
    {
        var input = new M.PrintPdfInput
        {
            PrinterName = "Test",
            Copies = copies,
            DocumentName = "TEST-001",
            PdfBase64 = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, file)))
        };
        return new("print", ["Test"], _jobId, input);
    }

    [WindowsFact]
    public void MicrosoftPdfRequiresItsExactQueueDriverAndAnExistingLocalDirectory()
    {
        const string name = "Microsoft Print to PDF";
        const string driver = "Microsoft Print To PDF";
        var queue = new W.WindowsQueue(_directory, _jobId);
        Assert.True(queue.Supports(name, "PORTPROMPT:", driver));
        Assert.False(new W.WindowsQueue(null, _jobId).Supports(name, "PORTPROMPT:", driver));
        Assert.False(new W.WindowsQueue(".", _jobId).Supports(name, "PORTPROMPT:", driver));
        Assert.False(new W.WindowsQueue(Path.Combine(_directory, "missing"), _jobId).Supports(name, "PORTPROMPT:", driver));
        Assert.False(queue.Supports(name, "PORTPROMPT:", "Other driver"));
        Assert.False(queue.Supports(name, "USB001", "Other driver"));
        Assert.False(queue.Supports("Alias", "PORTPROMPT:", driver));
        Assert.False(queue.Supports("Alias", "USB001", driver));
        Assert.False(queue.Supports("Other", "PORTPROMPT:", "Other driver"));
        Assert.False(queue.Supports("Other", "FILE:", "Other driver"));
        Assert.True(queue.Supports("Other", "USB001", "Other driver"));
        Assert.Null(queue.OutputPath("Other"));
    }

    [WindowsFact]
    public void PdfFileIsNamedByJobAndCannotOverwriteAnExistingFile()
    {
        var queue = new W.WindowsQueue(_directory, _jobId);
        var path = Path.Combine(_directory, $"ZQ-{_jobId:N}.pdf");
        Assert.Equal(path, queue.OutputPath("Microsoft Print to PDF"));
        File.WriteAllText(path, "existing");
        var error = Assert.Throws<M.PrintFailure>(() => queue.OutputPath("Microsoft Print to PDF"));
        Assert.Equal("PdfOutputExists", error.Message);
        Assert.Equal("existing", File.ReadAllText(path));
    }

    [Fact]
    public void ActualSizeAndFitUseBothDpiAxes()
    {
        var area = new W.PageArea(1200, 900, 600, 300);
        Assert.Equal(new W.Layout(300, 150, 600, 600), area.Fit(72, 144, "ActualSize"));
        Assert.Equal(new W.Layout(150, 0, 900, 900), area.Fit(144, 288, "Fit"));
        Assert.Equal("PaperMismatch", Assert.Throws<M.PrintFailure>(() => area.Fit(144, 288, "ActualSize")).Message);
        var large = new W.PageArea(10000, 10000, 1000, 1000);
        Assert.Equal("LimitExceeded", Assert.Throws<M.PrintFailure>(() => large.Fit(720, 720, "Fit")).Message);
    }

    [Fact]
    public void QueueStatusRequiresTheExactJobMarker()
    {
        const string marker = "ZQ-123";
        Assert.Null(W.WindowsQueue.MatchStatus(marker, null, 128));
        Assert.Null(W.WindowsQueue.MatchStatus(marker, "ZQ-1234", 128));
        Assert.Null(W.WindowsQueue.MatchStatus(marker, "Other ZQ-123", 128));
        Assert.Equal("Paused", W.WindowsQueue.MatchStatus(marker, "ZQ-123 Test", 1));
        Assert.Equal("Error", W.WindowsQueue.MatchStatus(marker, "ZQ-123", 2));
        Assert.Equal("Printing", W.WindowsQueue.MatchStatus(marker, "ZQ-123", 16));
        Assert.Equal("ReportedPrinted", W.WindowsQueue.MatchStatus(marker, "ZQ-123", 128));
    }

    [Fact]
    public void StatusOnlySearchesAllowedQueuesAndDoesNotInventHistory()
    {
        var service = new W.PrintService(_queue);
        _queue.Title = $"ZQ-{_jobId:N} TEST-001";
        var hidden = service.Status(_jobId, ["Other"]);
        Assert.Equal("NotInQueue", hidden.QueueStatus);
        Assert.Null(hidden.PrinterName);
        Assert.Equal(0, _queue.Lookups);

        var active = service.Status(_jobId, ["Test"]);
        Assert.Equal(_jobId, active.JobId);
        Assert.Equal(79, active.PrintJobId);
        Assert.Equal("Test", active.PrinterName);
        Assert.Equal("Printing", active.QueueStatus);

        _queue.Title = null;
        var gone = service.Status(_jobId, ["Test"]);
        Assert.Equal("NotInQueue", gone.QueueStatus);
        Assert.Equal("Unknown", gone.SubmissionStatus);
        Assert.Null(gone.PrintJobId);
        Assert.Null(gone.PrinterName);
    }

    [Fact]
    public void InvalidPayloadIsRejectedBeforeOpeningTheQueue()
    {
        var service = new W.PrintService(_queue);
        var request = Request();
        foreach (var (value, code) in new[]
        {
            ("not-a-pdf!", "InvalidBase64"),
            ("data:application/pdf;base64,JVBERi0=", "InvalidBase64"),
            ("YWJjZA==", "InvalidPdf"),
            (Convert.ToBase64String(new byte[M.PrintLimits.MaxBytes + 1]), "LimitExceeded")
        })
        {
            var invalid = request with { Document = request.Document! with { PdfBase64 = value } };
            Assert.Equal(code, Assert.Throws<M.PrintFailure>(() => service.Print(invalid)).Message);
        }

        Assert.Equal(0, _queue.Starts);
    }

    [WindowsFact]
    public void EachAttemptSubmitsOneJobWithAllCopiesInOrder()
    {
        var request = Request();
        var service = new W.PrintService(_queue);
        var first = service.Print(request);
        Assert.Equal(_jobId, first.JobId);
        Assert.Equal(79, first.PrintJobId);
        Assert.Equal(2, first.Pages);
        Assert.Equal(3, first.Copies);
        Assert.Equal($"ZQ-{_jobId:N} TEST-001", _queue.Title);
        Assert.Equal([0, 1, 0, 1, 0, 1], _queue.Pages);

        var retry = service.Print(request);
        Assert.Equal(80, retry.PrintJobId);
        Assert.Equal(2, _queue.Starts);
        Assert.Equal(2, _queue.Completed);
    }

    [WindowsFact]
    public void AFailedPageReportsUncertaintyAndDoesNotBlockAnotherAttempt()
    {
        var request = Request();
        var service = new W.PrintService(_queue);
        _queue.FailAfterFirst = true;
        Assert.Equal("OutcomeUnknown", Assert.Throws<M.PrintFailure>(() => service.Print(request)).Message);
        Assert.Equal(0, _queue.Completed);
        Assert.Single(_queue.Pages);

        _queue.FailAfterFirst = false;
        service.Print(request);
        Assert.Equal(2, _queue.Starts);
        Assert.Equal(1, _queue.Completed);
    }

    [WindowsFact]
    public void CheckRotationEncryptionAndMalformedPdfWithoutSendingAnyPages()
    {
        var service = new W.PrintService(_queue);
        var rotated = Request("fixtures/rotated.pdf", 1);
        var encrypted = Request("fixtures/encrypted.pdf", 1);
        Assert.Equal("InvalidPdf", Assert.Throws<M.PrintFailure>(() => service.Print(encrypted)).Message);
        var broken = rotated with { Document = rotated.Document! with { PdfBase64 = Convert.ToBase64String("%PDF-1.6\n%%EOF"u8) } };
        Assert.Equal("InvalidPdf", Assert.Throws<M.PrintFailure>(() => service.Print(broken)).Message);
        Assert.Equal("PaperMismatch", Assert.Throws<M.PrintFailure>(() => service.Print(rotated)).Message);
        Assert.Equal(0, _queue.Starts);
        service.Print(rotated with { Document = rotated.Document! with { ScaleMode = "Fit" } });
        Assert.Equal(1, _queue.Completed);
        Assert.True(_queue.LastLayout.Width > _queue.LastLayout.Height);
    }

    [WindowsFact]
    public void FailureDuringStartDoesNotRetryAutomatically()
    {
        var request = Request();
        _queue.InterruptAfterStart = true;
        var service = new W.PrintService(_queue);
        Assert.Equal("OutcomeUnknown", Assert.Throws<M.PrintFailure>(() => service.Print(request)).Message);
        Assert.Equal(1, _queue.Starts);
        Assert.Empty(_queue.Pages);
    }

    public void Dispose() => Directory.Delete(_directory, true);

    private sealed class FakeQueue : W.IPrintQueue, W.IPrintDocument
    {
        public int Starts { get; private set; }
        public int Completed { get; private set; }
        public bool InterruptAfterStart { get; set; }
        public bool FailAfterFirst { get; set; }
        public string? Title { get; set; }
        public int Lookups { get; private set; }
        public List<int> Pages { get; } = [];
        public W.Layout LastLayout { get; private set; }
        public W.PageArea Area => new(800, 1200, 203, 203);
        public (int Number, string Status)? FindJob(string printer, string marker)
        {
            Lookups++;
            var status = W.WindowsQueue.MatchStatus(marker, Title, 16);
            return status is null ? null : (79, status);
        }

        public M.PrinterInfo[] List(string[] allowed) => allowed.Contains("Test") ? [new("Test", false)] : [];
        public W.IPrintDocument Prepare(string printer, M.PrintPdfInput input) => this;

        public int Start(string documentName)
        {
            Title = documentName;
            Starts++;
            if (InterruptAfterStart)
            {
                throw new IOException();
            }

            return 78 + Starts;
        }

        public void Write(int pageNumber, W.Raster page)
        {
            LastLayout = page.Layout;
            Pages.Add(pageNumber);
            if (FailAfterFirst)
            {
                throw new IOException();
            }
        }

        public void Finish() => Completed++;
        public void Dispose() { }
    }
}
