using Zapqio.Runner.Core;
using Zapqio.Runner.Module.Printing.Models;
using Zapqio.Runner.Module.Printing.Services;

namespace Zapqio.Runner.Module.Printing.Methods;

public sealed class GetPrintJobStatus(PrintingClient client) : IRunnerMethod
{
    public string NameMethod() => "printing-get-print-job-status";
    public Type InData() => typeof(GetPrintJobStatusInput);
    public Type OutData() => typeof(GetPrintJobStatusOutput);

    public Task<string> Run(string data)
    {
        var input = PrintingClient.Read<GetPrintJobStatusInput>(data);
        if (input.JobId == Guid.Empty)
        {
            throw new PrintFailure("InvalidJobId");
        }

        return client.InvokeAsync("status", input.JobId);
    }
}
