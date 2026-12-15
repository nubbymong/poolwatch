using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PoolWatch.Ui;

/// <summary>Full banner for About and setup, transparent artwork for the main navigation. Only an open window owns a display-sized copy.</summary>
internal sealed class BrandBanner : Control
{
    private Bitmap? _image;
    private Size _prepared;
    private readonly bool _lockup;

    internal BrandBanner(int width, bool lockup = false)
    {
        _lockup = lockup;
        SetStyle(ControlStyles.Selectable, false);
        SetStyle(ControlStyles.ResizeRedraw, true);
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
        Text = AccessibleName = Setup.SetupText.Brand;
        Size = new Size(width, HeightFor(width, _lockup));
    }

    private static double Ratio(bool lockup) => lockup ? 206d / 760 : 250d / 840;

    internal static int HeightFor(int width, bool lockup = false) => (int)Math.Round(width * Ratio(lockup));

    // The setup rail can be narrower than its normal width on a small display.
    internal static Size Fit(Size bounds, bool lockup = false)
    {
        int width = HeightFor(bounds.Width, lockup) <= bounds.Height
            ? bounds.Width : (int)Math.Round(bounds.Height / Ratio(lockup));
        return new Size(width, HeightFor(width, lockup));
    }

    internal static Bitmap? Render(Size size, bool highContrast, string resource = "companion-banner.png")
    {
        if (highContrast || size.Width < 1 || size.Height < 1) return null;
        using var stream = typeof(BrandBanner).Assembly.GetManifestResourceStream(resource);
        return stream is null ? null : ScaleArtwork(stream, size);
    }

    internal static Bitmap ScaleArtwork(Stream stream, Size size)
    {
        using var source = Image.FromStream(stream);
        var copy = new Bitmap(size.Width, size.Height);
        try
        {
            using var g = Graphics.FromImage(copy);
            using var edges = new ImageAttributes();
            edges.SetWrapMode(WrapMode.TileFlipXY);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(Point.Empty, size), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, edges);
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    protected override void OnBackColorChanged(EventArgs e)
    {
        if (_lockup) _prepared = Size.Empty;
        base.OnBackColorChanged(e);
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        _prepared = Size.Empty;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var target = Fit(ClientSize, _lockup);
        bool highContrast = SystemInformation.HighContrast;
        if (_prepared != target)
        {
            _image?.Dispose();
            _image = null;
            _prepared = target;
            string resource = !_lockup ? "companion-banner.png"
                : BackColor.GetBrightness() < .5f ? "companion-lockup-dark.png" : "companion-lockup-light.png";
            _image = Render(target, highContrast, resource);
        }
        if (_image is null || highContrast)
        {
            e.Graphics.Clear(SystemColors.Window);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, SystemColors.WindowText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }
        e.Graphics.DrawImageUnscaled(_image, (Width - _image.Width) / 2, (Height - _image.Height) / 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _image?.Dispose();
        base.Dispose(disposing);
    }
}
