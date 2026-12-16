using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Zapqio.Runner.Core;
using Zapqio.Runner.Module.Printing.Models;

namespace Zapqio.Runner.Module.Printing.Services;

public sealed class PrintingClient : IRunnerInjection
{
    private static readonly JsonSerializerOptions Strict = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _configDirectory;
    private readonly bool _simulate;

    public PrintingClient() : this(Path.Combine(AppContext.BaseDirectory, "Config"), false) { }

    internal PrintingClient(string configDirectory, bool simulate)
    {
        _configDirectory = configDirectory;
        _simulate = simulate;
    }

    private sealed record Settings(string[] AllowedPrinters, int TimeoutSeconds = 120,
        string? PreviewUserSid = null, string? PdfOutputDirectory = null);

    internal static T Read<T>(string data) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(data, Strict) ?? throw new PrintFailure("InvalidInput");
        }
        catch (JsonException)
        {
            // The runner logs the entire exception, including any inner exceptions.
            throw new PrintFailure("InvalidInput");
        }
    }

    private Settings LoadSettings()
    {
        if (_simulate)
        {
            return new Settings(["Test 100x150", "Test A4"]);
        }

        try
        {
            var settings = Read<Settings>(File.ReadAllText(Path.Combine(_configDirectory, "printing.json")));
            if (settings.AllowedPrinters is null || settings.AllowedPrinters.Any(string.IsNullOrWhiteSpace) ||
                settings.TimeoutSeconds is < 1 or > 600)
            {
                throw new PrintFailure("InvalidConfiguration");
            }

            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PrintFailure)
        {
            throw new PrintFailure("InvalidConfiguration");
        }
    }

    internal async Task<string> InvokeAsync(string operation, Guid jobId = default, PrintPdfInput? document = null,
        PreviewPdfInput? preview = null)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
        {
            throw new PrintFailure("WindowsX64Required");
        }

        var settings = LoadSettings();
        if (operation == "preview" && string.IsNullOrWhiteSpace(settings.PreviewUserSid))
        {
            throw new PrintFailure("PreviewDisabled");
        }

        var database = Path.Combine(_configDirectory, "Printing", "jobs.db");
        var request = new WorkerRequest(operation, settings.AllowedPrinters, database, jobId, document, _simulate,
            preview, settings.PreviewUserSid, settings.PdfOutputDirectory);
        var directory = Path.GetDirectoryName(typeof(PrintingClient).Assembly.Location)!;
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(Path.Combine(directory, "worker", "Printing.Worker.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8
            }
        };

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        var dispatched = false;
        try
        {
            using var limits = new WorkerLimits();
            process.Start();
            limits.Attach(process);
            var token = timeout.Token;
            var response = process.StandardOutput.ReadToEndAsync(token);
            dispatched = true;
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), token);
            await process.WaitForExitAsync(token);
            var output = (await response).Trim();
            if (process.ExitCode == 0 && output.StartsWith('{'))
            {
                return output;
            }

            if (process.ExitCode == 1 && output.Length is > 0 and < 64 && output.All(char.IsAsciiLetterOrDigit))
            {
                throw new PrintFailure(output);
            }

            throw new IOException();
        }
        catch (PrintFailure)
        {
            throw;
        }
        catch (Exception)
        {
            // Closing the job handle also ends the worker if the host itself is terminated.
            if (dispatched && operation == "print")
            {
                throw new PrintFailure("OutcomeUnknown");
            }

            throw new PrintFailure(timeout.IsCancellationRequested ? "WorkerTimeout" : "WorkerUnavailable");
        }
    }
}
