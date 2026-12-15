using System.Drawing.Drawing2D;
using PoolWatch.Ui.Setup;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.Ui;

/// <summary>Only the visible main window supplies readings. The page never starts a check.</summary>
internal sealed class OverviewPanel : Panel
{
    private readonly Func<int, int> _scale;
    private readonly AreaButton[] _areas;
    private readonly WrapLabel _attention = new(), _recent = new();
    private OverviewFacts? _last;
    private StorageOverviewText? _storage;

    public OverviewPanel(Func<int, int> scale, Action<SuiteArea> open)
    {
        _scale = scale;
        Dock = DockStyle.Fill;
        Visible = false;
        AutoScroll = true;
        AccessibleName = "Overview";
        _areas =
        [
            new("Memory", SetupIcon.Chip, scale, () => open(SuiteArea.Memory)),
            new("Process", SetupIcon.Activity, scale, () => open(SuiteArea.Processes)),
            new("Service", SetupIcon.Wrench, scale, () => open(SuiteArea.Services)),
            new("Storage", SetupIcon.Drive, scale, () => open(SuiteArea.Storage))
        ];
        _attention.Visible = false;
        _attention.Padding = _recent.Padding = new Padding(scale(12), scale(8), scale(12), scale(8));
        ApplyColors();
        Controls.Add(_attention);
        for (int i = 0; i < _areas.Length; i++)
        {
            _areas[i].TabIndex = i;
            Controls.Add(_areas[i]);
        }
        Controls.Add(_recent);
    }

    internal string AttentionText => _attention.Text;
    internal string RecentText => _recent.Text;

    public void Display(OverviewFacts facts, StorageOverviewText storage)
    {
        if (facts == _last && storage == _storage) return;
        _last = facts;
        _storage = storage;
        SuspendLayout();
        _attention.Text = facts.Attention is { } issue ? $"Needs attention   {issue}" : "";
        _attention.Visible = _attention.Text.Length > 0;
        _areas[0].ShowFacts(facts.Memory);
        _areas[1].ShowFacts(facts.Processes);
        _areas[2].ShowFacts(facts.Services);
        _areas[3].ShowFacts(new(storage.Reading, storage.Detail, "Inactive"));
        _recent.Text = "Recent activity   " + (facts.Recent ?? "No activity recorded yet.");
        ResumeLayout(false);
        PerformLayout();
    }

    private void ApplyColors()
    {
        BackColor = SetupTheme.Window;
        _attention.BackColor = UiColors.HighContrast ? SystemColors.Window : UiColors.WatchSoft;
        _attention.ForeColor = UiColors.HighContrast ? SystemColors.WindowText : UiColors.Watch;
        _recent.BackColor = SetupTheme.Soft;
        _recent.ForeColor = SetupTheme.Ink;
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        ApplyColors();
        Invalidate(true);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_last is not null) Arrange();
        base.OnLayout(e);
    }

    private void Arrange()
    {
        int gutter = _scale(20), gap = _scale(12);
        int full = ClientSize.Width - gutter * 2;
        if (full <= gap) return;
        int col = (full - gap) / 2;
        int left = gutter + AutoScrollPosition.X;
        int top = _scale(6);
        if (_attention.Text.Length > 0)
        {
            int height = _attention.HeightAt(full);
            _attention.SetBounds(left, top + AutoScrollPosition.Y, full, height);
            top += height + gap;
        }
        int bottom = _recent.HeightAt(full);
        int first = RowHeight(0), second = RowHeight(2);
        int spare = ClientSize.Height - top - first - second - 2 * gap - bottom - gap;
        int grow = Math.Clamp(spare / 2, 0, _scale(48));
        PlaceRow(0, first + grow);
        PlaceRow(2, second + grow);
        _recent.SetBounds(left, top + AutoScrollPosition.Y, full, bottom);

        int RowHeight(int i)
        {
            var a = _areas[i].Sections(col);
            var b = _areas[i + 1].Sections(col);
            int guard = Math.Max(a.Guard, b.Guard);
            _areas[i].AlignGuard(guard);
            _areas[i + 1].AlignGuard(guard);
            return Math.Max(a.Watch, b.Watch) + guard;
        }
        void PlaceRow(int index, int height)
        {
            _areas[index].SetBounds(left, top + AutoScrollPosition.Y, col, height);
            _areas[index + 1].SetBounds(left + col + gap, top + AutoScrollPosition.Y, col, height);
            top += height + gap;
        }
    }

    /// <summary>One native tab stop per area. Measurement and painting share the same text widths.</summary>
    private sealed class AreaButton : Button
    {
        private const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;
        private readonly Func<int, int> _scale;
        private readonly string _watch, _guard;
        private readonly SetupIcon _icon;
        private OverviewArea? _facts;
        private Font? _heading, _value;
        private bool _hover;
        private int _guardHeight;

        public AreaButton(string name, SetupIcon icon, Func<int, int> scale, Action open)
        {
            _scale = scale;
            _icon = icon;
            _watch = name + " Watch";
            _guard = name + " Guard";
            AccessibleName = _watch;
            TabStop = true;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            UseMnemonic = false;
            Click += (_, _) => open();
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void ShowFacts(OverviewArea value)
        {
            if (_facts == value) return;
            _facts = value;
            AccessibleDescription = string.Join(". ", new[] { value.Reading, value.Detail, value.Extra,
                _guard, value.Guard }.Where(text => !string.IsNullOrEmpty(text)));
            Invalidate();
        }

        private Font Heading => _heading ??= new Font("Segoe UI Semibold", Font.SizeInPoints);
        private Font ValueFont => _value ??= new Font("Segoe UI Semibold", Font.SizeInPoints * 1.55f);

        private void ReleaseFonts()
        {
            _heading?.Dispose();
            _value?.Dispose();
            _heading = _value = null;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            ReleaseFonts();
            base.OnFontChanged(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ReleaseFonts();
            base.Dispose(disposing);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            int width = proposedSize.Width is > 0 and < int.MaxValue ? proposedSize.Width : Width;
            var (watch, guard) = Sections(width);
            return new(width, watch + guard);
        }

        public void AlignGuard(int height)
        {
            if (_guardHeight == height) return;
            _guardHeight = height;
            Invalidate();
        }

        public (int Watch, int Guard) Sections(int width) => _facts is null ? default : LayoutFacts(_facts, width, null);

        private (int Watch, int Guard) LayoutFacts(OverviewArea facts, int width, Graphics? graphics)
        {
            int pad = _scale(15), gap = _scale(4), icon = _scale(18), indent = icon + _scale(7);
            int room = Math.Max(1, width - 2 * pad);
            int y = _scale(12);
            Color accent = UiColors.HighContrast ? SystemColors.WindowText : UiColors.AccentDown;
            if (graphics is not null)
            {
                SetupIcons.Draw(graphics, _icon, new Rectangle(pad, y, icon, icon), accent);
                SetupIcons.Draw(graphics, SetupIcon.ChevronRight, new Rectangle(width - pad - icon, y, icon, icon), accent);
            }
            y += Math.Max(icon, Line(_watch, Heading, accent, indent, indent)) + _scale(7);
            y += Line(facts.Reading, ValueFont, SetupTheme.Ink) + gap;
            y += Line(facts.Detail, Font, SetupTheme.Muted);
            if (facts.Extra is { } extra)
            {
                y += gap;
                y += Line(extra, Font, SetupTheme.Muted);
            }
            y += _scale(10);
            int watch = y;
            if (graphics is not null)
            {
                y = Math.Max(y, Height - _guardHeight);
                if (facts.Usage is { } fraction && y - watch >= _scale(12))
                {
                    int h = _scale(5);
                    var track = new Rectangle(pad, watch + (y - watch - h) / 2 - gap, room, h);
                    SetupDraw.Fill(graphics, track, h / 2f, UiColors.HighContrast ? SystemColors.GrayText : UiColors.Track);
                    int filled = (int)Math.Round(room * fraction);
                    if (filled > 0)
                        SetupDraw.Fill(graphics, track with { Width = filled }, Math.Min(h, filled) / 2f, SetupTheme.Accent);
                }
                using var rule = new Pen(SetupTheme.Line);
                graphics.DrawLine(rule, pad, y, width - pad, y);
                SetupIcons.Draw(graphics, SetupIcon.Shield, new Rectangle(pad, y + _scale(9), icon, icon), SetupTheme.Icon);
            }
            y += _scale(9);
            y += Math.Max(icon, Line(_guard, Heading, SetupTheme.Ink, indent)) + gap;
            y += Line(facts.Guard, Font, SetupTheme.Muted);
            return (watch, y + _scale(12) - watch);

            int Line(string text, Font font, Color colour, int start = 0, int end = 0)
            {
                int available = Math.Max(1, room - start - end);
                int height = Measure(text, font, available);
                if (graphics is not null)
                    TextRenderer.DrawText(graphics, text, font, new Rectangle(pad + start, y, available, height), colour, Flags);
                return height;
            }
        }

        private static int Measure(string text, Font font, int width) =>
            TextRenderer.MeasureText(text, font, new Size(Math.Max(1, width), int.MaxValue), Flags).Height;

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var graphics = e.Graphics;
            graphics.Clear(SetupTheme.Window);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var edge = _hover || Focused ? SetupTheme.Accent : SetupTheme.Border;
            SetupDraw.Fill(graphics, ClientRectangle, _scale(8), _hover ? SetupTheme.Soft : SetupTheme.Window);
            SetupDraw.Outline(graphics, ClientRectangle, _scale(8), edge);
            if (_facts is not null) LayoutFacts(_facts, Width, graphics);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -_scale(4), -_scale(4)),
                    SetupTheme.Ink, SetupTheme.Window);
        }
    }
}
