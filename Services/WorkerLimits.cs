using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Zapqio.Runner.Module.Printing.Services;

// Attach before sending the request. No worker may reach StartDoc outside this job.
internal sealed class WorkerLimits : IDisposable
{
    private const uint KillOnClose = 0x2000;
    private const uint ProcessMemory = 0x100;
    private const int ExtendedLimitInformation = 9;
    private readonly SafeFileHandle _job = CreateJobObjectW(0, null);

    public void Attach(Process process)
    {
        var limits = new ExtendedLimits
        {
            Flags = KillOnClose | ProcessMemory,
            ProcessMemoryLimit = 512 * 1024 * 1024
        };

        if (_job.IsInvalid || !SetInformationJobObject(_job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>()) ||
            !AssignProcessToJobObject(_job, process.SafeHandle))
        {
            process.Kill();
            throw new InvalidOperationException();
        }
    }

    public void Dispose() => _job.Dispose();

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, Windows x64 only.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct ExtendedLimits
    {
        [FieldOffset(16)] public uint Flags;
        [FieldOffset(112)] public nuint ProcessMemoryLimit;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits limits, int length);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
