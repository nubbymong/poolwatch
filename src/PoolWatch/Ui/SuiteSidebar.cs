using System.Drawing.Drawing2D;
using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui;

internal enum SuiteArea { Overview, Memory, Processes, Services, Storage, Changes, Reports, Settings }

/// <summary>The persistent navigation shared by the main window's Simple and Advanced views.</summary>
internal sealed class SuiteSidebar : Panel
{
    private static readonly (SuiteArea Area, string Label, string? WatchName, SetupIcon Icon)[] Links =
    [
        (SuiteArea.Overview, "Overview", null, SetupIcon.Windows),
        (SuiteArea.Memory, "Memory", "Memory Watch", SetupIcon.Chip),
        (SuiteArea.Processes, "Processes", "Process Watch", SetupIcon.Activity),
        (SuiteArea.Services, "Services", "Service Watch", SetupIcon.Wrench),
        (SuiteArea.Storage, "Storage", "Storage Watch", SetupIcon.Drive),
        (SuiteArea.Changes, "Active changes", null, SetupIcon.ShieldCheck),
        (SuiteArea.Reports, "Reports & history", null, SetupIcon.Doc),
        (SuiteArea.Settings, "Settings", null, SetupIcon.Gear),
    ];

    private readonly Func<int, int> _scale;
    private readonly BrandBanner _banner;
    private readonly Panel _divider = new() { AccessibleRole = AccessibleRole.None };
    private readonly NavigationButton[] _buttons;

    public SuiteSidebar(Action<SuiteArea> open, Func<int, int> scale, ToolTip tips)
    {
        _scale = scale;
        Dock = DockStyle.Left;
        AccessibleName = "Main navigation";
        SetStyle(ControlStyles.ResizeRedraw, true);

        _banner = new BrandBanner(scale(176), lockup: true);
        Controls.Add(_banner);
        Controls.Add(_divider);
        _buttons = new NavigationButton[Links.Length];
        for (int i = 0; i < Links.Length; i++)
        {
            var (area, label, watchName, icon) = Links[i];
            var button = _buttons[i] = new NavigationButton(scale, icon)
            {
                AccessibleName = watchName ?? label,
                TabIndex = i,
            };
            button.Click += (_, _) => open(area);
            tips.SetToolTip(button, button.AccessibleName);
            Controls.Add(button);
        }

        ApplyColors();
        FitWidth(scale(1080));
        Highlight(SuiteArea.Overview);
    }

    public void Highlight(SuiteArea area)
    {
        for (int i = 0; i < Links.Length; i++)
            _buttons[i].SetSelected(Links[i].Area == area);
    }

    public void FitWidth(int clientWidth)
    {
        bool compact = clientWidth < _scale(1080);
        SuspendLayout();
        Width = _scale(compact ? 48 : 192);
        int gutter = _scale(compact ? 4 : 8);
        int rowWidth = Width - 2 * gutter;
        int y = _scale(8);

        _banner.Visible = !compact;
        if (!compact)
        {
            _banner.SetBounds(gutter, y, rowWidth, BrandBanner.HeightFor(rowWidth, lockup: true));
            y = _banner.Bottom + _scale(12);
        }

        for (int i = 0; i < Links.Length; i++)
        {
            var (area, label, _, _) = Links[i];
            if (area == SuiteArea.Changes)
            {
                _divider.SetBounds(gutter, y + _scale(5), rowWidth, Math.Max(1, _scale(1)));
                y += _scale(12);
            }
            var button = _buttons[i];
            button.Text = compact ? "" : label;
            int rowHeight = Math.Max(_scale(38), button.GetPreferredSize(Size.Empty).Height);
            button.SetBounds(gutter, y, rowWidth, rowHeight);
            y += rowHeight + _scale(2);
        }

        ResumeLayout();
    }

    public string[] VisibleWatches() => Links.Zip(_buttons)
        .Where(pair => pair.First.WatchName is not null && pair.Second.Visible && ClientRectangle.Contains(pair.Second.Bounds))
        .Select(pair => pair.Second.AccessibleName!)
        .ToArray();

    private void ApplyColors()
    {
        BackColor = SetupTheme.Rail;
        _divider.BackColor = SetupTheme.RailLine;
        Invalidate(invalidateChildren: true);
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        ApplyColors();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var rule = new Pen(SetupTheme.RailLine);
        e.Graphics.DrawLine(rule, Width - 1, 0, Width - 1, Height);
    }

    /// <summary>A native button keeps tab focus and keyboard activation in either rail width.</summary>
    private sealed class NavigationButton : Button
    {
        private const TextFormatFlags TextFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
            | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        private readonly Func<int, int> _scale;
        private readonly SetupIcon _icon;
        private bool _selected, _hover;

        public NavigationButton(Func<int, int> scale, SetupIcon icon)
        {
            _scale = scale;
            _icon = icon;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            AccessibleRole = AccessibleRole.PushButton;
            UseMnemonic = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        }

        public void SetSelected(bool selected)
        {
            if (_selected == selected) return;
            _selected = selected;
            AccessibleDescription = selected ? "Current page." : null;
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            Invalidate();
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            if (Text.Length == 0) return new Size(_scale(32), _scale(32));
            var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFlags);
            return new Size(text.Width + _scale(48), text.Height + _scale(12));
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool highContrast = UiColors.HighContrast;
            var surface = SetupTheme.Rail;
            var fill = surface;
            var ink = highContrast ? SystemColors.ControlText : UiColors.Ink;
            var iconColor = highContrast ? ink : UiColors.Icon;
            if (_selected)
            {
                fill = highContrast ? SystemColors.Highlight : UiColors.AccentSoft;
                ink = iconColor = highContrast ? SystemColors.HighlightText : UiColors.AccentDown;
            }
            else if (_hover)
            {
                fill = highContrast ? SystemColors.Window : Color.White;
                ink = iconColor = highContrast ? SystemColors.WindowText : UiColors.Ink;
            }

            var g = e.Graphics;
            g.Clear(surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            SetupDraw.Fill(g, ClientRectangle, _scale(5), fill);
            if (_selected)
            {
                int barHeight = _scale(16);
                var bar = new RectangleF(_scale(2), (Height - barHeight) / 2f, _scale(3), barHeight);
                SetupDraw.Fill(g, bar, _scale(1), highContrast ? ink : UiColors.Accent);
            }

            int iconSize = _scale(18);
            int iconX = Text.Length == 0 ? (Width - iconSize) / 2 : _scale(12);
            SetupIcons.Draw(g, _icon, new Rectangle(iconX, (Height - iconSize) / 2, iconSize, iconSize), iconColor);
            if (Text.Length > 0)
            {
                int labelLeft = _scale(40);
                var label = new Rectangle(labelLeft, 0, Width - labelLeft - _scale(8), Height);
                TextRenderer.DrawText(g, Text, Font, label, ink, TextFlags);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -_scale(4), -_scale(4)), ink, fill);
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new NavigationAccessibility(this);

        private sealed class NavigationAccessibility(NavigationButton button) : ButtonBaseAccessibleObject(button)
        {
            public override string DefaultAction => "Press";

            public override void DoDefaultAction() => button.PerformClick();

            public override AccessibleStates State => base.State | (button._selected ? AccessibleStates.Selected : AccessibleStates.None);
        }
    }
}
