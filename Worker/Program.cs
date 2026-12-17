using System.Text;
using System.Text.Json;
using Printing.Worker;
using Zapqio.Runner.Module.Printing.Models;

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
try
{
    if (args.Length != 0)
    {
        throw new PrintFailure("InvalidInput");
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
    var service = new PrintService(queue);
    return request.Operation switch
    {
        "list" => new GetPrintersOutput(queue.List(request.AllowedPrinters)),
        "print" => service.Print(request),
        "status" => service.Status(request.JobId, request.AllowedPrinters),
        _ => throw new PrintFailure("InvalidInput")
    };
}
