using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Zapqio.Runner.Module.Printing.Models;

[SupportedOSPlatform("windows")]
internal static class DesktopPreview
{
    public static async Task ListenAsync(string serviceName)
    {
        var service = (SecurityIdentifier)new NTAccount("NT SERVICE", serviceName)
            .Translate(typeof(SecurityIdentifier));
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException();
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(service, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        using var pipe = NamedPipeServerStreamAcl.Create($"Zapq.Printing.Preview.{service}", PipeDirection.InOut,
            1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        Console.Title = $"ZapQ PDF Preview ({serviceName})";
        Console.WriteLine($"PDF preview for {serviceName}. Press Ctrl+C to stop.");
        Console.WriteLine($"Set previewUserSid in printing.json to {user.Value}.");
        while (true)
        {
            await pipe.WaitForConnectionAsync();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await ReceiveAsync(pipe, timeout.Token);
                await pipe.WriteAsync(new byte[] { 1 }, timeout.Token);
                Console.WriteLine($"{DateTime.Now:T} PDF sent to the default viewer.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Console.Error.WriteLine($"Preview failed ({ex.GetType().Name}). Check the PDF viewer and try again.");
            }
            finally
            {
                pipe.Disconnect();
            }
        }
    }

    private static async Task ReceiveAsync(Stream pipe, CancellationToken token)
    {
        var header = new byte[sizeof(int)];
        await pipe.ReadExactlyAsync(header, token);
        var length = BitConverter.ToInt32(header);
        if (length is < 5 or > PrintLimits.MaxBytes)
        {
            throw new IOException();
        }

        var bytes = new byte[length];
        await pipe.ReadExactlyAsync(bytes, token);
        if (!bytes.AsSpan().StartsWith("%PDF-"u8) || bytes.AsSpan().LastIndexOf("%%EOF"u8) < 0)
        {
            throw new IOException();
        }

        var folder = Directory.CreateDirectory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zapqio", "PrintPreview"));
        foreach (var old in folder.EnumerateFiles("preview-*.pdf"))
        {
            if (old.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1) &&
                Guid.TryParseExact(Path.GetFileNameWithoutExtension(old.Name)[8..], "N", out _))
            {
                try
                {
                    old.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A viewer may still hold the previous document open.
                }
            }
        }

        // Neither the file name nor the shell command comes from the pipeline.
        var path = Path.Combine(folder.FullName, $"preview-{Guid.NewGuid():N}.pdf");
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await file.WriteAsync(bytes, token);
        }

        using var viewer = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
    }
}
