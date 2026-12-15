using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage.Preparation;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.AppTests;

public class PreparationProgressTests
{
    private static readonly PreparationRun Run = PreparationRun.Begin(Guid.NewGuid(), DateTimeOffset.UnixEpoch,
        "2026-01-01.1", new string('1', 64), []);

    [Fact]
    public void StageWordsContainNoNumbersOrPathsAndOnlyEnteredStagesAreShown()
    {
        foreach (var phase in Enum.GetValues<PreparationPhase>())
        {
            string words = PreparationProgress.Describe(new(Run with { Phase = phase }, PreparationProblem.None, true));
            Assert.DoesNotMatch(@"[\d\\/:]", words);
        }
        Assert.Equal("Looking at drives", PreparationProgress.Describe(new(Run, PreparationProblem.None, true)));
    }

    [Fact]
    public void PressureAndUserPausesHaveDistinctExplanations()
    {
        string For(PreparationPause reason) => PreparationProgress.Describe(new(Run with
            { Status = PreparationStatus.Paused, Pause = reason }, PreparationProblem.None, false));
        Assert.Contains("busy", For(PreparationPause.Pressure));
        Assert.Contains("you", For(PreparationPause.User));
        Assert.NotEqual(For(PreparationPause.User), For(PreparationPause.Sleep));
    }

    [Fact]
    public void AutomaticResumeCannotUndoAUserDecisionOrAnError()
    {
        static PreparationSnapshot Paused(PreparationPause pause) =>
            new(Run with { Status = PreparationStatus.Paused, Pause = pause }, PreparationProblem.None, false);
        Assert.True(PreparationTray.Recover(Paused(PreparationPause.Pressure), LivePicture.Ready));
        Assert.True(PreparationTray.Recover(Paused(PreparationPause.Sleep), LivePicture.Conservative));
        Assert.False(PreparationTray.Recover(Paused(PreparationPause.Pressure), LivePicture.Busy));
        Assert.False(PreparationTray.Recover(Paused(PreparationPause.User), LivePicture.Ready));
        Assert.False(PreparationTray.Recover(Paused(PreparationPause.Sleep) with { Problem = PreparationProblem.Changed }, LivePicture.Ready));
        Assert.False(PreparationTray.Recover(new(Run with { Status = PreparationStatus.Cancelled },
            PreparationProblem.None, false), LivePicture.Ready));
    }

    [Fact]
    public void MissingStaleAndFutureSamplesNeverPermitFullConcurrency()
    {
        Assert.Equal(LivePicture.Conservative, PreparationTray.Load(null, 15_000, 2, false));
        Assert.Equal(LivePicture.Conservative, PreparationTray.Load(500, 15_000, 2, true));
        Assert.Equal(LivePicture.Conservative, PreparationTray.Load(15_001, 15_000, 2, false));
        Assert.Equal(LivePicture.Busy, PreparationTray.Load(14_123, 15_000, 2, true));
        Assert.Equal(LivePicture.Ready, PreparationTray.Load(14_123, 15_000, 2, false));
    }

    [Fact]
    public void OnlyTheFirstGuideCompletionCanOfferAndRecordsMustBeFinished()
    {
        Assert.True(PreparationProgress.Offer(true, true, true, false));
        Assert.False(PreparationProgress.Offer(false, true, true, false));
        Assert.False(PreparationProgress.Offer(true, false, true, false));
        Assert.False(PreparationProgress.Offer(true, true, false, false));
        Assert.False(PreparationProgress.Offer(true, true, true, true));
    }

    [Fact]
    public void AnnouncementsCoalesceButAlwaysFinish()
    {
        var gate = new PreparationAnnouncements();
        Assert.True(gate.Changed("Looking", 30, false));
        Assert.False(gate.Changed("Finding", 35, false));
        Assert.True(gate.Changed("Finished", 40, true));
        Assert.False(gate.Changed("Finished", 500, true));
    }
}
