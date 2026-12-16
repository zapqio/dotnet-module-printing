using System.Text.Json;
using Zapqio.Runner.Core;
using Zapqio.Runner.Module.Printing.Methods;
using Zapqio.Runner.Module.Printing.Services;

// Local tests always use the simulator and a separate, persistent database.
var client = new PrintingClient(Path.Combine(AppContext.BaseDirectory, "simulation"), true);
try
{
    IRunnerMethod method;
    string input;
    Guid id = Guid.NewGuid();
    switch (args)
    {
        case ["preview", var serviceName] when OperatingSystem.IsWindows():
            await DesktopPreview.ListenAsync(serviceName);
            return 0;
        case ["list"]:
            method = new GetPrinters(client);
            input = "{}";
            break;
        case ["status", var job]:
            method = new GetPrintJobStatus(client);
            input = JsonSerializer.Serialize(new { jobId = Guid.Parse(job) });
            break;
        case []:
        case [_]:
        case [_, _]:
            method = new PrintPdf(client);
            var file = args.Length == 0 ? Path.Combine(AppContext.BaseDirectory, "examples", "input.json") : args[0];
            input = await File.ReadAllTextAsync(file);
            if (args.Length == 2)
            {
                id = Guid.Parse(args[1]);
            }

            break;
        default:
            Console.Error.WriteLine("Usage: LocalRunner preview <serviceName> | list | status <jobId> | <input.json> [jobId]");
            return 2;
    }

    using var context = JobContext.Begin(new JobContext(id, Guid.NewGuid(), method.NameMethod()));
    Console.Error.WriteLine($"Simulation, attempt {JobContext.Current!.AttemptId}");
    Console.WriteLine(await method.Run(input));
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex is Zapqio.Runner.Module.Printing.Models.PrintFailure ? ex.Message : "Invalid local invocation");
    return 1;
}
