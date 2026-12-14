using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>The same watch destinations are available from the Simple and Advanced views.</summary>
internal sealed class WatchNavigation : FlowLayoutPanel
{
    public WatchNavigation(Action memory, Action storage, Func<int, int> scale)
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        Margin = new Padding(scale(12), 0, 0, 0);
        AccessibleName = "Watches";
        Add("Memory Watch", "Open the memory dashboard in your current view.", memory, active: true);
        Add("Storage Watch", "Set up Storage Watch, resume setup or open saved findings.", storage, active: false);

        void Add(string name, string description, Action open, bool active)
        {
            var button = new Button
            {
                Text = name, AccessibleName = name, AccessibleDescription = description,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 0, scale(4), 0), Padding = new Padding(scale(4), 0, scale(4), 0),
                FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                BackColor = active ? SetupTheme.AccentSoft : SetupTheme.Window,
                ForeColor = SetupTheme.Accent,
            };
            button.FlatAppearance.BorderColor = active ? SetupTheme.AccentLine : SetupTheme.Border;
            button.Click += (_, _) => open();
            Controls.Add(button);
        }
    }
}
