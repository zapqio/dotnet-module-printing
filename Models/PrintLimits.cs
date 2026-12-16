namespace Zapqio.Runner.Module.Printing.Models;

internal static class PrintLimits
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxPages = 20;
    public const int MaxPrintedPages = 50;
    public const int MaxPixels = 40_000_000;

    public static void ValidateBase64(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Any(char.IsWhiteSpace))
        {
            throw new PrintFailure("InvalidBase64");
        }

        if (value.Length > (PrintLimits.MaxBytes + 2) / 3 * 4)
        {
            throw new PrintFailure("LimitExceeded");
        }
    }
}
