using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Zapqio.Runner.Module.Printing.Models;

namespace Printing.Worker;

internal sealed class WindowsQueue(string? pdfOutputDirectory, Guid jobId) : IPrintQueue
{
    private const string PdfPrinter = "Microsoft Print to PDF";
    private const int InsufficientBuffer = 122;
    private const int InvalidParameter = 87;

    public PrinterInfo[] List(string[] allowed)
    {
        const int localAndConnections = 2 | 4;
        if (EnumPrintersW(localAndConnections, 0, 2, 0, 0, out var size, out _))
        {
            return [];
        }

        if (Marshal.GetLastWin32Error() != InsufficientBuffer || size <= 0)
        {
            throw new PrintFailure("SpoolerUnavailable");
        }

        var memory = Marshal.AllocHGlobal(size);
        try
        {
            if (!EnumPrintersW(localAndConnections, 0, 2, memory, size, out _, out var count))
            {
                throw new PrintFailure("SpoolerUnavailable");
            }

            var capacity = 512;
            var buffer = new StringBuilder(capacity);
            var defaultPrinter = GetDefaultPrinterW(buffer, ref capacity) ? buffer.ToString() : null;
            var printers = new List<PrinterInfo>();
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<PrinterInfo2>(memory + i * Marshal.SizeOf<PrinterInfo2>());
                var name = Marshal.PtrToStringUni(info.Name);
                var port = Marshal.PtrToStringUni(info.Port);
                var driver = Marshal.PtrToStringUni(info.Driver);
                if (name is null || !allowed.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                    !Supports(name, port, driver))
                {
                    continue;
                }

                printers.Add(new PrinterInfo(name, string.Equals(name, defaultPrinter, StringComparison.OrdinalIgnoreCase)));
            }

            return printers.ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    internal bool Supports(string name, string? port, string? driver)
    {
        if (string.IsNullOrWhiteSpace(port) || string.IsNullOrWhiteSpace(driver))
        {
            return false;
        }

        // Only this exact queue/driver pair receives a non-interactive output path.
        if (name.Equals(PdfPrinter, StringComparison.OrdinalIgnoreCase))
        {
            return driver.Equals(PdfPrinter, StringComparison.OrdinalIgnoreCase) &&
                port.Equals("PORTPROMPT:", StringComparison.OrdinalIgnoreCase) && HasPdfDirectory();
        }

        return !port.Split(',').Any(value => value.Trim().ToUpperInvariant() is "FILE:" or "PORTPROMPT:" or "XPSPORT:" or "FAX:") &&
            driver.ToUpperInvariant() is not ("MICROSOFT PRINT TO PDF" or "MICROSOFT XPS DOCUMENT WRITER" or "MICROSOFT SHARED FAX DRIVER");
    }

    private bool HasPdfDirectory() =>
        !string.IsNullOrWhiteSpace(pdfOutputDirectory) && Path.IsPathFullyQualified(pdfOutputDirectory) &&
        pdfOutputDirectory[1] == ':' && Directory.Exists(pdfOutputDirectory);

    internal string? OutputPath(string printer)
    {
        if (!printer.Equals(PdfPrinter, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (jobId == Guid.Empty || !HasPdfDirectory())
        {
            throw new PrintFailure("PdfOutputUnavailable");
        }

        var path = Path.Combine(pdfOutputDirectory!, $"ZQ-{jobId:N}.pdf");
        if (Path.Exists(path))
        {
            throw new PrintFailure("PdfOutputExists");
        }

        return path;
    }

    public IPrintDocument Prepare(string printer, PrintPdfInput input)
    {
        using var handle = Open(printer);
        return new WindowsDocument(handle, printer, input, OutputPath(printer));
    }

    private static PrinterHandle Open(string name)
    {
        if (!OpenPrinterW(name, out var handle, 0))
        {
            throw new PrintFailure("PrinterUnavailable");
        }

        return handle;
    }

    public string Status(SavedJob job)
    {
        using var handle = Open(job.Printer);
        int number = job.PrintJobId!.Value;
        GetJobW(handle, number, 1, 0, 0, out var size);
        int error = Marshal.GetLastWin32Error();
        if (error == InvalidParameter)
        {
            return "NotInQueue";
        }

        if (error != InsufficientBuffer || size <= 0)
        {
            throw new PrintFailure("QueueReadFailed");
        }

        var memory = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetJobW(handle, number, 1, memory, size, out _))
            {
                return Marshal.GetLastWin32Error() == InvalidParameter
                    ? "NotInQueue" : throw new PrintFailure("QueueReadFailed");
            }

            var info = Marshal.PtrToStructure<JobInfo1>(memory);
            return MatchStatus(job, info.Number, Marshal.PtrToStringUni(info.Document), info.Status);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    internal static string MatchStatus(SavedJob job, int number, string? title, uint status)
    {
        if (number != job.PrintJobId || title is null ||
            !(title == job.Marker || title.StartsWith(job.Marker + " ", StringComparison.Ordinal)))
        {
            return "Unknown";
        }

        const uint paused = 1, error = 2, printing = 16, offline = 32, noPaper = 64, printed = 128;
        const uint blocked = 512, intervention = 1024, deleting = 4, deleted = 256;
        if ((status & (error | offline | noPaper | blocked | intervention)) != 0)
        {
            return "Error";
        }

        if ((status & (deleting | deleted)) != 0)
        {
            return "NotInQueue";
        }

        if ((status & paused) != 0)
        {
            return "Paused";
        }

        if ((status & printed) != 0)
        {
            return "ReportedPrinted";
        }

        return (status & printing) != 0 ? "Printing" : "Queued";
    }

    // Only the fields used by the worker are named. Sizes include the unused tail on Windows x64.
    [StructLayout(LayoutKind.Explicit, Size = 136)]
    private struct PrinterInfo2
    {
        [FieldOffset(8)] public nint Name;
        [FieldOffset(24)] public nint Port;
        [FieldOffset(32)] public nint Driver;
    }

    [StructLayout(LayoutKind.Explicit, Size = 96)]
    private struct JobInfo1
    {
        [FieldOffset(0)] public int Number;
        [FieldOffset(32)] public nint Document;
        [FieldOffset(56)] public uint Status;
    }

    internal sealed class PrinterHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public PrinterHandle() : base(true) { }
        protected override bool ReleaseHandle() => ClosePrinter(handle);
    }

    private const string Spooler = "winspool.drv";

    [DllImport(Spooler, ExactSpelling = true, SetLastError = true)]
    private static extern bool EnumPrintersW(int flags, nint name, int level, nint printers, int size, out int needed, out int count);

    [DllImport(Spooler, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool GetDefaultPrinterW(StringBuilder printer, ref int length);

    [DllImport(Spooler, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool OpenPrinterW(string printer, out PrinterHandle handle, nint defaults);

    [DllImport(Spooler)]
    private static extern bool ClosePrinter(nint handle);

    [DllImport(Spooler, ExactSpelling = true, SetLastError = true)]
    private static extern bool GetJobW(PrinterHandle handle, int id, int level, nint job, int size, out int needed);
}
