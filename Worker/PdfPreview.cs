using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using Zapqio.Runner.Module.Printing.Models;

namespace Printing.Worker;

[SupportedOSPlatform("windows")]
internal static class PdfPreview
{
    internal static PreviewPdfOutput Send(WorkerRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.PreviewUserSid))
        {
            throw new PrintFailure("PreviewDisabled");
        }

        var input = request.Preview ?? throw new PrintFailure("InvalidInput");
        var bytes = PdfDocument.Decode(input.PdfBase64);
        using var pdf = new PdfDocument(bytes, 1);
        using var identity = WindowsIdentity.GetCurrent();
        using var pipe = new NamedPipeClientStream(".", $"Zapq.Printing.Preview.{identity.User}",
            PipeDirection.InOut, PipeOptions.None,
            TokenImpersonationLevel.Identification, HandleInheritability.None);
        try
        {
            pipe.Connect(2000);
            // Do not disclose a PDF to an unrelated desktop listening under the same name.
            var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
            if (owner?.Value != request.PreviewUserSid)
            {
                throw new PrintFailure("PreviewUserMismatch");
            }

            pipe.Write(BitConverter.GetBytes(bytes.Length));
            pipe.Write(bytes);
            if (pipe.ReadByte() != 1)
            {
                throw new PrintFailure("PreviewOpenFailed");
            }

            return new PreviewPdfOutput(pdf.PageCount, "PreviewRequested");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            throw new PrintFailure("PreviewUnavailable");
        }
    }
}
