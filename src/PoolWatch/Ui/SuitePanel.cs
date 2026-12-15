namespace PoolWatch.Ui;

/// <summary>Report commands and their descriptions.</summary>
internal sealed class SuitePanel : Panel
{
    private readonly Panel _rows = new();
    private readonly List<(Panel Row, Button Link, WrapLabel Description)> _links = [];

    private readonly Func<int, int> _scale;
    public SuitePanel(Func<int, int> scale)
    {
        _scale = scale;
        AutoScroll = true;
        Dock = DockStyle.Fill;
        Visible = false;
        Padding = new Padding(scale(20), scale(4), scale(20), scale(12));
        Controls.Add(_rows);
    }

    public void AddLink(string title, string description, Action open)
    {
        var row = new Panel { BackColor = UiColors.HighContrast ? SystemColors.Window : UiColors.Panel };
        var button = new Button
        {
            Text = title, UseMnemonic = false, AccessibleName = title, AccessibleDescription = description,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            ForeColor = UiColors.HighContrast ? SystemColors.HotTrack : UiColors.Accent,
            Padding = new Padding(_scale(4)), Margin = Padding.Empty,
        };
        button.FlatAppearance.BorderSize = 0;
        button.Click += (_, _) => open();
        var text = new WrapLabel { Text = description, ForeColor = UiColors.Text };
        row.Controls.AddRange([button, text]);
        _links.Add((row, button, text));
        _rows.Controls.Add(row);
        PerformLayout();
    }

    // Measure at the actual column width. Two nested auto-sizing tables can measure a
    // description as a single character per line and push every link below the fold.
    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_links is { Count: > 0 }) ArrangeLinks();
        base.OnLayout(e);
    }

    private void ArrangeLinks()
    {
        int rowWidth = Math.Max(1, ClientSize.Width - Padding.Horizontal);
        int pad = _scale(12), linkWidth = _scale(190), gap = _scale(9);
        int x = pad + linkWidth + _scale(8);
        int width = rowWidth - x - pad;
        if (width < 1) return;
        int top = 0;
        foreach (var (row, link, text) in _links)
        {
            int textHeight = text.HeightAt(width);
            int height = Math.Max(textHeight, link.GetPreferredSize(new Size(linkWidth, 0)).Height);
            row.SetBounds(0, top, rowWidth, height + 2 * pad);
            link.SetBounds(pad, pad, linkWidth, height);
            text.SetBounds(x, pad + (height - textHeight) / 2, width, textHeight);
            top = row.Bottom + gap;
        }
        _rows.SetBounds(Padding.Left + AutoScrollPosition.X, Padding.Top + AutoScrollPosition.Y, rowWidth, top);
    }

}

/// <summary>The page heading and local choice of what can start in the background.</summary>
internal sealed class SuiteHeading : Panel
{
    private readonly Label _name = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _guard = new() { Dock = DockStyle.Right, Text = "Memory Guard", TextAlign = ContentAlignment.MiddleRight };
    private readonly FlowLayoutPanel _scope = new() { AutoSize = true, Dock = DockStyle.Right, WrapContents = false };
    private readonly Button _services, _startup;
    private readonly Font _titleFont = new("Segoe UI Semibold", 12f);
    public SuiteHeading(Func<int, int> scale, Action<bool> services)
    {
        Dock = DockStyle.Top;
        Height = scale(44);
        Padding = new Padding(scale(20), scale(5), scale(20), scale(2));
        _name.Font = _titleFont;
        _guard.Width = scale(155);
        _guard.ForeColor = UiColors.HighContrast ? SystemColors.WindowText : UiColors.Accent;
        _services = Choice("Services", false);
        _startup = Choice("Startup apps and scheduled tasks", true);
        _scope.Controls.AddRange([_services, _startup]);
        Controls.AddRange([_name, _scope, _guard]);

        Button Choice(string text, bool startup)
        {
            var b = new Button
            {
                Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat,
                Padding = new Padding(scale(6), 0, scale(6), 0), Margin = new Padding(scale(4), 0, 0, 0),
            };
            b.Click += (_, _) => services(startup);
            return b;
        }
    }

    public void Display(SuiteView view)
    {
        _name.Text = view.Area switch
        {
            SuiteArea.Memory => "Memory Watch",
            SuiteArea.Services => "Services",
            SuiteArea.Processes => "Processes",
            SuiteArea.Reports => "Reports & history",
            _ => "Overview",
        };
        _name.UseMnemonic = false;
        _guard.Visible = view.ShowsGraph;
        _scope.Visible = view.Area == SuiteArea.Services;
        if (view.Area == SuiteArea.Services)
        {
            Style(_services, !view.Startup);
            Style(_startup, view.Startup);
        }
        static void Style(Button b, bool selected)
        {
            b.BackColor = !selected ? SystemColors.Window : UiColors.HighContrast ? SystemColors.Highlight : UiColors.AccentSoft;
            b.ForeColor = !selected ? SystemColors.WindowText : UiColors.HighContrast ? SystemColors.HighlightText : UiColors.Accent;
            b.FlatAppearance.BorderColor = selected ? b.ForeColor : UiColors.Rule;
            b.AccessibleDescription = selected ? "Selected" : "";
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _titleFont.Dispose();
        base.Dispose(disposing);
    }
}
