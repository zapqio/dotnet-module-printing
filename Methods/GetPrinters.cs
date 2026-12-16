using Zapqio.Runner.Core;
using Zapqio.Runner.Module.Printing.Models;
using Zapqio.Runner.Module.Printing.Services;

namespace Zapqio.Runner.Module.Printing.Methods;

public sealed class GetPrinters(PrintingClient client) : IRunnerMethod
{
    public string NameMethod() => "printing-get-printers";
    public Type InData() => typeof(GetPrintersInput);
    public Type OutData() => typeof(GetPrintersOutput);

    public Task<string> Run(string data)
    {
        PrintingClient.Read<GetPrintersInput>(data);
        return client.InvokeAsync("list");
    }
}
