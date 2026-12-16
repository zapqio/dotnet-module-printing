using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Printing.Worker;
using Zapqio.Runner.Module.Printing.Models;

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
try
{
    if (args is ["--initialize", var directory])
    {
        JobStore.Initialize(Path.Combine(Path.GetFullPath(directory), "Printing", "jobs.db"));
        return 0;
    }

    var request = JsonSerializer.Deserialize<WorkerRequest>(Console.ReadLine() ?? "")
        ?? throw new PrintFailure("InvalidInput");
    Console.WriteLine(JsonSerializer.Serialize(Execute(request)));
    return 0;
}
catch (PrintFailure error)
{
    Console.WriteLine(error.Message);
}
catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
{
    Console.WriteLine("RegistryUnavailable");
}
catch
{
    // Do not leak driver, filesystem or PDF details through the host's exception log.
    Console.WriteLine("WorkerFailed");
}

return 1;

static object Execute(WorkerRequest request)
{
    if (request.Operation == "preview" && OperatingSystem.IsWindows())
    {
        return PdfPreview.Send(request);
    }

    IPrintQueue queue = request.Simulate
        ? new SimulatedQueue()
        : new WindowsQueue(request.PdfOutputDirectory, request.JobId);
    if (request.Operation == "list")
    {
        return new GetPrintersOutput(queue.List(request.AllowedPrinters));
    }

    using var lease = new Mutex(false, $"ZapqPrinting-{request.JobId:N}");
    bool acquired;
    try
    {
        acquired = lease.WaitOne(0);
    }
    catch (AbandonedMutexException)
    {
        // The previous worker died. The committed row determines whether retry is safe.
        acquired = true;
    }

    if (!acquired)
    {
        throw new PrintFailure("JobInProgress");
    }

    try
    {
        if (request.Simulate)
        {
            InitializeSimulator(request.Database);
        }

        using var store = new JobStore(request.Database);
        var service = new PrintService(queue, store);
        return request.Operation switch
        {
            "print" => service.Print(request),
            "status" => service.Status(request.JobId, request.AllowedPrinters),
            _ => throw new PrintFailure("InvalidInput")
        };
    }
    finally
    {
        lease.ReleaseMutex();
    }
}

static void InitializeSimulator(string database)
{
    using var gate = new Mutex(false, "ZapqPrinting-SimulatorInit");
    try
    {
        gate.WaitOne();
    }
    catch (AbandonedMutexException)
    {
        // We now own the lock. A broken database will fail closed.
    }

    try
    {
        if (!File.Exists(database))
        {
            JobStore.Initialize(database);
        }
    }
    finally
    {
        gate.ReleaseMutex();
    }
}
