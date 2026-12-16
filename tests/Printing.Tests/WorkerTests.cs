extern alias Worker;

using System.Text;
using Xunit;
using W = Worker::Printing.Worker;
using M = Worker::Zapqio.Runner.Module.Printing.Models;

namespace Printing.Tests;

public sealed class WorkerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("printing-worker-").FullName;
    private readonly Guid _jobId = Guid.NewGuid();
    private readonly FakeQueue _queue = new();
    private string Database => Path.Combine(_directory, "jobs.db");

    private M.WorkerRequest Request(string file = "examples/labels.pdf", int copies = 3)
    {
        var input = new M.PrintPdfInput
        {
            PrinterName = "Test",
            Copies = copies,
            DocumentName = "TEST-001",
            PdfBase64 = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, file)))
        };
        return new("print", ["Test"], Database, _jobId, input);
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
    public void QueueNumberAloneDoesNotIdentifyAJob()
    {
        var job = new W.SavedJob(_jobId, "hash", "Test", "ZQ-123", 1, 1, 7, "Queued");
        Assert.Equal("Unknown", W.WindowsQueue.MatchStatus(job, 7, "ZQ-1234", 128));
        Assert.Equal("Unknown", W.WindowsQueue.MatchStatus(job, 8, "ZQ-123", 128));
        Assert.Equal("Paused", W.WindowsQueue.MatchStatus(job, 7, "ZQ-123 Test", 1));
        Assert.Equal("Error", W.WindowsQueue.MatchStatus(job, 7, "ZQ-123", 2));
        Assert.Equal("Printing", W.WindowsQueue.MatchStatus(job, 7, "ZQ-123", 16));
        Assert.Equal("ReportedPrinted", W.WindowsQueue.MatchStatus(job, 7, "ZQ-123", 128));
    }

    [Fact]
    public async Task OnlyOneConnectionCanReserveTheJobAndInitializationCannotEraseIt()
    {
        W.JobStore.Initialize(Database);
        var job = new W.SavedJob(_jobId, "hash", "Test", "ZQ-123", 1, 1, null, "Submitting");
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
        {
            using var store = new W.JobStore(Database);
            return store.Reserve(job);
        })));
        Assert.Single(results, x => x);
        Assert.Throws<IOException>(() => W.JobStore.Initialize(Database));
        using var restarted = new W.JobStore(Database);
        Assert.Equal(job, restarted.Find(_jobId));
        Assert.Equal("OutcomeUnknown", new W.PrintService(_queue, restarted).Status(_jobId, ["Test"]).SubmissionStatus);
        Assert.Equal(0, _queue.Starts);
    }

    [Fact]
    public void InvalidPayloadIsRejectedBeforeOpeningTheQueue()
    {
        W.JobStore.Initialize(Database);
        using var store = new W.JobStore(Database);
        var service = new W.PrintService(_queue, store);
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

        Assert.Null(store.Find(_jobId));
        Assert.Equal(0, _queue.Starts);
    }

    [WindowsFact]
    public void SubmitAllCopiesOnceAndReturnSavedResultWithoutConsultingPrinter()
    {
        W.JobStore.Initialize(Database);
        var request = Request();
        M.PrintPdfOutput first;
        using (var store = new W.JobStore(Database))
        {
            first = new W.PrintService(_queue, store).Print(request);
        }

        _queue.Offline = true;
        using (var restarted = new W.JobStore(Database))
        {
            var service = new W.PrintService(_queue, restarted);
            Assert.Equal(first, service.Print(request));
            Assert.Equal("JobConflict", Assert.Throws<M.PrintFailure>(() => service.Print(Request("examples/label.pdf"))).Message);
        }

        Assert.Equal([0, 1, 0, 1, 0, 1], _queue.Pages);
        Assert.Equal(1, _queue.Starts);
        Assert.Equal(1, _queue.Completed);
        string data = Encoding.ASCII.GetString(File.ReadAllBytes(Database));
        Assert.DoesNotContain("TEST-001", data);
        Assert.DoesNotContain("JVBER", data);
        Assert.DoesNotContain("%PDF", data);
    }

    [WindowsFact]
    public void PageFailureSurvivesRestartWithKnownNumberAndNoResubmission()
    {
        W.JobStore.Initialize(Database);
        var request = Request();
        _queue.FailAfterFirst = true;
        using (var store = new W.JobStore(Database))
        {
            var service = new W.PrintService(_queue, store);
            Assert.Equal("OutcomeUnknown", Assert.Throws<M.PrintFailure>(() => service.Print(request)).Message);
        }

        using var restarted = new W.JobStore(Database);
        var retry = new W.PrintService(_queue, restarted);
        Assert.Equal("OutcomeUnknown", Assert.Throws<M.PrintFailure>(() => retry.Print(request)).Message);
        var result = retry.Status(_jobId, ["Test"]);
        Assert.Equal("OutcomeUnknown", result.SubmissionStatus);
        Assert.Equal(79, result.PrintJobId);
        Assert.Equal("NotInQueue", result.QueueStatus);
        Assert.Equal(1, _queue.Starts);
        Assert.Equal(0, _queue.Completed);
        Assert.Single(_queue.Pages);
    }

    [WindowsFact]
    public void CheckRotationEncryptionAndMalformedPdfWithoutSendingAnyPages()
    {
        W.JobStore.Initialize(Database);
        using var store = new W.JobStore(Database);
        var service = new W.PrintService(_queue, store);
        var rotated = Request("fixtures/rotated.pdf", 1);
        var encrypted = Request("fixtures/encrypted.pdf", 1);
        Assert.Equal("InvalidPdf", Assert.Throws<M.PrintFailure>(() => service.Print(encrypted)).Message);
        var broken = rotated with { Document = rotated.Document! with { PdfBase64 = Convert.ToBase64String("%PDF-1.6\n%%EOF"u8) } };
        Assert.Equal("InvalidPdf", Assert.Throws<M.PrintFailure>(() => service.Print(broken)).Message);
        Assert.Equal("PaperMismatch", Assert.Throws<M.PrintFailure>(() => service.Print(rotated)).Message);
        Assert.Equal(0, _queue.Starts);
        Assert.Null(store.Find(_jobId));
        service.Print(rotated with { Document = rotated.Document! with { ScaleMode = "Fit" } });
        Assert.Equal(1, _queue.Completed);
        Assert.True(_queue.LastLayout.Width > _queue.LastLayout.Height);
    }

    [WindowsFact]
    public void FailureDuringStartNeverResubmits()
    {
        W.JobStore.Initialize(Database);
        var request = Request();
        _queue.InterruptAfterStart = true;
        using var store = new W.JobStore(Database);
        var service = new W.PrintService(_queue, store);
        Assert.Equal("OutcomeUnknown", Assert.Throws<M.PrintFailure>(() => service.Print(request)).Message);
        Assert.Null(store.Find(_jobId)!.PrintJobId);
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
        public bool Offline { get; set; }
        public List<int> Pages { get; } = [];
        public W.Layout LastLayout { get; private set; }
        public W.PageArea Area => new(800, 1200, 203, 203);
        public string Status(W.SavedJob job) => "NotInQueue";
        public M.PrinterInfo[] List(string[] allowed) => Offline ? [] : [new("Test", false)];
        public W.IPrintDocument Prepare(string printer, M.PrintPdfInput input) => this;

        public int Start(string documentName)
        {
            Starts++;
            if (InterruptAfterStart)
            {
                throw new IOException();
            }

            return 79;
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
