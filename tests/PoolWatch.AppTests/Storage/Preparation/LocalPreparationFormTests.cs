using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage.Preparation;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.AppTests;

[Collection(nameof(WholeWindowLayout))]
public sealed class LocalPreparationFormTests
{
    private sealed class Session : IPreparationSession
    {
        public int Calls;
        public event Action? Changed;
        public PreparationSnapshot Snapshot { get; private set; } = new(null, PreparationProblem.None, false);
        public Task Start() { Calls++; return Task.CompletedTask; }
        public Task Resume() => Start();
        public void Pause() => Calls++;
        public void Cancel() => Calls++;
        public void Defer() => Calls++;
        public void Set(PreparationRun run)
        {
            Snapshot = new(run, PreparationProblem.None, run.Status == PreparationStatus.Running);
            Changed?.Invoke();
        }
    }

    private static IEnumerable<Control> All(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void ExplanationIsPassiveAndTheFooterRemainsReachable(float scale)
    {
        var session = new Session();
        using var form = new LocalPreparationForm(session, text: scale);
        form.FitTo(new Rectangle(0, 0, 1210, 750));
        Assert.Equal(FormBorderStyle.Sizable, form.FormBorderStyle);
        Assert.True(form.Width <= 1210 && form.Height <= 750);
        Assert.Contains(All(form), c => c.Text == "Start" && c.Enabled);
        Assert.DoesNotContain(All(form), c => c.Text.Contains("knowledge updates", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, session.Calls);
        var run = PreparationRun.Begin(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "2026-01-01.1", new string('a', 64), []);
        session.Set(run);
        Assert.Contains(All(form), c => c.Text == "Pause");
        Assert.Contains(All(form), c => c.Text == "Cancel");
        Assert.Contains(All(form), c => c is ProgressBar { Style: ProgressBarStyle.Marquee });
        session.Set(run with { Status = PreparationStatus.Paused, Pause = PreparationPause.User });
        Assert.Contains(All(form), c => c.Text == "Resume");
        Assert.DoesNotContain(All(form), c => c is ProgressBar { MarqueeAnimationSpeed: > 0 });
        Assert.All(All(form).OfType<Button>(), b => Assert.False(string.IsNullOrWhiteSpace(b.AccessibleName)));
        Assert.Equal(0, session.Calls);
    }
}
