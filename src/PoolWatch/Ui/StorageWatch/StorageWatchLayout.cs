using System.Buffers.Binary;
using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>Content in the Storage Watch wizard wraps before it scrolls. The same inset is used on every page.</summary>
internal sealed class StorageColumn(int gap) : Panel
{
    public int Arrange(int width)
    {
        int y = Padding.Top;
        foreach (Control child in Controls)
        {
            var margin = child.Margin;
            int room = Math.Max(1, width - Padding.Horizontal - margin.Horizontal);
            // Action buttons have their own natural width. Editors, text and tables get the full column.
            if (child is SetupButton button) room = Math.Min(room, button.Needed.Width);
            int height = StorageLayout.Height(child, room);
            y += margin.Top;
            child.SetBounds(Padding.Left + margin.Left, y, room, height);
            y += height + margin.Bottom + gap;
        }
        return Math.Max(Padding.Vertical, y - gap + Padding.Bottom);
    }
}

/// <summary>A row of fixed-width icons and weighted columns. Negative values give fixed widths in pixels.</summary>
internal sealed class StorageRow(int gap, params int[] tracks) : Panel
{
    public int Arrange(int width)
    {
        int flexible = tracks.Where(track => track > 0).Sum();
        int room = Math.Max(0, width - gap * (tracks.Length - 1) + tracks.Where(track => track < 0).Sum());
        int x = 0, height = 0;
        for (int i = 0; i < Controls.Count; i++)
        {
            var child = Controls[i];
            int w = tracks[i] < 0 ? -tracks[i] : room * tracks[i] / flexible;
            int h = StorageLayout.Height(child, w);
            child.SetBounds(x, 0, w, h);
            x += w + gap;
            height = Math.Max(height, h);
        }
        return height;
    }
}

internal static class StorageLayout
{
    public static int Height(Control control, int width) => control switch
    {
        StorageColumn column => column.Arrange(width),
        StorageRow row => row.Arrange(width),
        TextBlock text => text.Measure(width),
        BrandBanner => BrandBanner.HeightFor(width),
        StorageTable table => table.MeasureHeight(width),
        _ => control.MinimumSize.Height > 0 ? control.MinimumSize.Height : control.GetPreferredSize(new Size(width, 0)).Height,
    };

    public static void CheckText(Control root, List<string> problems, Func<Control, bool> shown)
    {
        foreach (Control child in root.Controls)
        {
            if (!shown(child)) continue;
            if (child is TextBlock text && text.Measure(text.Width) > text.Height + 1)
                problems.Add($"\"{text.Text}\" is too tall for its space");
            CheckText(child, problems, shown);
        }
    }
}

internal sealed class StorageGlyph : Control
{
    private readonly SetupIcon _icon;
    private readonly int _size;

    public StorageGlyph(SetupIcon icon, int size)
    {
        _icon = icon;
        _size = size;
        MinimumSize = new Size(0, size);
        ForeColor = SetupTheme.Accent;
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int extent = Math.Min(Width, _size);
        SetupIcons.Draw(e.Graphics, _icon, new RectangleF((Width - extent) / 2f, 0, extent, extent), ForeColor);
    }
}

internal sealed class StorageAppMark : Control
{
    private readonly Bitmap _artwork;

    public StorageAppMark(int size, bool previous = false)
    {
        MinimumSize = new Size(0, size);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = previous ? "PoolWatch app icon" : "AI Dev Companion app icon";
        _artwork = LoadArtwork(new Size(size, size), previous);
    }

    private static Bitmap LoadArtwork(Size size, bool previous)
    {
        string name = previous ? "poolwatch-emblem.png" : "poolwatch.ico";
        using var resource = typeof(StorageAppMark).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The embedded artwork {name} is missing.");
        if (previous) return BrandBanner.ScaleArtwork(resource, size);

        // Read the PNG directly. Icon selects frames using their dimension bytes, where 256 is stored as zero.
        Span<byte> header = stackalloc byte[6];
        Span<byte> entry = stackalloc byte[16];
        resource.ReadExactly(header);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
        int directoryEnd = header.Length + count * entry.Length;
        for (int i = 0; i < count; i++)
        {
            resource.ReadExactly(entry);
            if (entry[0] != 0 || entry[1] != 0) continue;

            int length = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);
            if (length <= 0 || offset < directoryEnd || (long)offset + length > resource.Length) break;

            byte[] png = new byte[length];
            resource.Position = offset;
            resource.ReadExactly(png);
            using var frame = new MemoryStream(png, writable: false);
            return BrandBanner.ScaleArtwork(frame, size);
        }
        throw new InvalidDataException("The embedded app icon has no 256-pixel PNG frame.");
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int size = _artwork.Width;
        int extent = Math.Min(Width, size);
        if (extent <= 0) return;
        int left = (Width - extent) / 2;
        if (extent == size) e.Graphics.DrawImageUnscaled(_artwork, left, 0);
        else e.Graphics.DrawImage(_artwork, new Rectangle(left, 0, extent, extent));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _artwork.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Read-only native tables expose full cells and column names to the keyboard and screen readers.</summary>
internal sealed class StorageTable : DataGridView
{
    private int _measuredWidth, _measuredHeight;

    public StorageTable(SetupScale scale, SetupFonts fonts, string name, (string Text, int Weight)[] columns, string[][] rows)
    {
        AccessibleName = name;
        Font = fonts.Body;
        BackgroundColor = SetupTheme.Window;
        BorderStyle = BorderStyle.FixedSingle;
        GridColor = SetupTheme.Line;
        ReadOnly = true;
        AllowUserToAddRows = false;
        AllowUserToDeleteRows = false;
        AllowUserToResizeRows = false;
        AllowUserToResizeColumns = false;
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        EnableHeadersVisualStyles = false;
        RowHeadersVisible = false;
        MultiSelect = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        ScrollBars = ScrollBars.Vertical;
        DefaultCellStyle.BackColor = SetupTheme.Window;
        DefaultCellStyle.ForeColor = SetupTheme.Ink;
        DefaultCellStyle.SelectionBackColor = SystemColors.Highlight;
        DefaultCellStyle.SelectionForeColor = SystemColors.HighlightText;
        DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        DefaultCellStyle.Padding = new Padding(scale.S(5), scale.S(4), scale.S(5), scale.S(4));
        AlternatingRowsDefaultCellStyle.BackColor = SetupTheme.Soft;
        ColumnHeadersDefaultCellStyle.BackColor = SetupTheme.Soft;
        ColumnHeadersDefaultCellStyle.ForeColor = SetupTheme.Ink;
        ColumnHeadersDefaultCellStyle.Font = fonts.Bold;
        ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        foreach (var (header, weight) in columns)
            Columns.Add(new DataGridViewTextBoxColumn { HeaderText = header, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
        foreach (var row in rows) Rows.Add(row);
        ClearSelection();
    }

    public int MeasureHeight(int width)
    {
        if (width == _measuredWidth) return _measuredHeight;
        Width = width;
        AutoResizeColumnHeadersHeight();
        AutoResizeRows(DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders);
        var heights = Rows.Cast<DataGridViewRow>().Select(row => row.Height).ToArray();
        // Read at least one complete row when it wraps at higher scaling. Larger grids scroll after the first few rows.
        int visible = Math.Max(heights.Take(6).Sum(), heights.DefaultIfEmpty(RowTemplate.Height).Max());
        _measuredWidth = width;
        return _measuredHeight = ColumnHeadersHeight + visible + 2;
    }
}

internal sealed class StorageHeading : TextBlock
{
    public StorageHeading()
    {
        SetStyle(ControlStyles.Selectable, true);
        TabStop = false;
    }
}
