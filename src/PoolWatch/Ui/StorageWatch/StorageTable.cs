using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>Read-only native tables expose full cells and column names to the keyboard and screen readers.</summary>
internal class StorageTable : DataGridView
{
    private readonly int _focusWidth;
    private int _measuredWidth, _measuredHeight;
    private bool _selectionEnabled, _highContrast;

    public StorageTable(SetupScale scale, SetupFonts fonts, string name, (string Text, int Weight)[] columns, string[][] rows)
    {
        AccessibleName = name;
        Font = fonts.Body;
        BorderStyle = BorderStyle.FixedSingle;
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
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
        DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        DefaultCellStyle.Padding = new Padding(scale.S(8), scale.S(5), scale.S(8), scale.S(5));
        ColumnHeadersDefaultCellStyle.Font = fonts.Bold;
        ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        ColumnHeadersDefaultCellStyle.Padding = DefaultCellStyle.Padding;
        _focusWidth = Math.Max(1, scale.S(2));

        ApplyColors(SystemInformation.HighContrast);
        foreach (var (header, weight) in columns)
            Columns.Add(new DataGridViewTextBoxColumn { HeaderText = header, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
        foreach (var row in rows) Rows.Add(row);
        ClearSelection();
    }

    internal void ApplyColors(bool highContrast)
    {
        _highContrast = highContrast;
        BackgroundColor = highContrast ? SystemColors.Window : Color.White;
        GridColor = highContrast ? SystemColors.WindowFrame : UiColors.RowLine;
        DefaultCellStyle.BackColor = BackgroundColor;
        DefaultCellStyle.ForeColor = highContrast ? SystemColors.WindowText : UiColors.Ink;
        DefaultCellStyle.SelectionBackColor = highContrast ? SystemColors.Highlight : UiColors.AccentSoft;
        DefaultCellStyle.SelectionForeColor = highContrast ? SystemColors.HighlightText : UiColors.Ink;
        ColumnHeadersDefaultCellStyle.BackColor = highContrast ? SystemColors.Window : UiColors.AccentSoft;
        ColumnHeadersDefaultCellStyle.ForeColor = DefaultCellStyle.ForeColor;
        Invalidate();
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        ApplyColors(SystemInformation.HighContrast);
    }

    protected override void OnSelectionChanged(EventArgs e)
    {
        // The grid sets a current cell on creation and on initial focus. Keep that cell available
        // to the keyboard without showing a row as selected until someone interacts with the table.
        if (!_selectionEnabled && (SelectedRows.Count != 0 || SelectedCells.Count != 0)) ClearSelection();
        base.OnSelectionChanged(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && HitTest(e.X, e.Y).Type == DataGridViewHitTestType.Cell)
            _selectionEnabled = true;
        base.OnMouseDown(e);
    }

    protected override bool ProcessDataGridViewKey(KeyEventArgs e)
    {
        EnableKeyboardSelection(e.KeyCode);
        return base.ProcessDataGridViewKey(e);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        EnableKeyboardSelection(keyData & Keys.KeyCode);
        return base.ProcessDialogKey(keyData);
    }

    private void EnableKeyboardSelection(Keys key)
    {
        if (key is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Space)
            _selectionEnabled = true;
        if (key == Keys.Space && CurrentRow is { } row) row.Selected = true;
    }

    internal Color FocusOutline(bool selected) => _highContrast
        ? selected ? SystemColors.HighlightText : SystemColors.WindowText
        : UiColors.Accent;

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        base.OnCellPainting(e);
        if (e.Handled || e.RowIndex < 0 || e.ColumnIndex < 0 || e.Graphics is not { } graphics) return;

        bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
        e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.Focus);
        e.Handled = true;
        if (selected && e.ColumnIndex == 0 && !_highContrast)
        {
            using var stripe = new SolidBrush(UiColors.Accent);
            graphics.FillRectangle(stripe, e.CellBounds.X, e.CellBounds.Y, _focusWidth, e.CellBounds.Height - 1);
        }
        if (Focused && CurrentCellAddress == new Point(e.ColumnIndex, e.RowIndex))
        {
            var bounds = Rectangle.Inflate(e.CellBounds, -2 * _focusWidth, -2 * _focusWidth);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            using var pen = new Pen(FocusOutline(selected), _focusWidth);
            graphics.DrawRectangle(pen, bounds);
        }
    }

    public int MeasureHeight(int width)
    {
        if (width == _measuredWidth) return _measuredHeight;
        Width = width;
        AutoResizeColumnHeadersHeight();
        AutoResizeRows(DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders);
        var heights = Rows.Cast<DataGridViewRow>().Select(row => row.Height).ToArray();
        // Keep at least one complete row visible at higher scaling. Longer lists scroll within the table.
        int visible = Math.Max(heights.Take(6).Sum(), heights.DefaultIfEmpty(RowTemplate.Height).Max());
        _measuredWidth = width;
        return _measuredHeight = ColumnHeadersHeight + visible + 2;
    }
}
