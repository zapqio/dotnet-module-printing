using Zapqio.Runner.Module.Printing.Models;

namespace Printing.Worker;

internal readonly record struct Layout(int X, int Y, int Width, int Height);

internal readonly record struct PageArea(int Width, int Height, int DpiX, int DpiY)
{
    internal Layout Fit(double pointsX, double pointsY, string mode)
    {
        if (Width <= 0 || Height <= 0 || DpiX <= 0 || DpiY <= 0)
        {
            throw new PrintFailure("PaperMismatch");
        }

        double x = pointsX * DpiX / 72;
        double y = pointsY * DpiY / 72;
        if (!double.IsFinite(x) || !double.IsFinite(y) || x <= 0 || y <= 0)
        {
            throw new PrintFailure("InvalidPdf");
        }

        if (mode == "Fit")
        {
            double ratio = Math.Min(Width / x, Height / y);
            x *= ratio;
            y *= ratio;
        }

        if (Math.Round(x) > Width || Math.Round(y) > Height)
        {
            throw new PrintFailure("PaperMismatch");
        }

        var width = (int)Math.Round(x);
        var height = (int)Math.Round(y);
        if (width <= 0 || height <= 0 || (long)width * height > PrintLimits.MaxPixels)
        {
            throw new PrintFailure("LimitExceeded");
        }

        // GDI's origin is the printable area's top-left corner, excluding hard margins.
        return new Layout((Width - width) / 2, (Height - height) / 2, width, height);
    }
}
