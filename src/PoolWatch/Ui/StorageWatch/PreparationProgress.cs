using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage.Preparation;

namespace PoolWatch.Ui.StorageWatch;

internal static class PreparationProgress
{
    public static bool Offer(bool firstGuide, bool finished, bool recordsChosen, bool smoke) =>
        firstGuide && finished && recordsChosen && !smoke;

    public static string Describe(PreparationSnapshot state) => state.Problem switch
    {
        PreparationProblem.Loading => "Reading saved progress",
        PreparationProblem.Unavailable => "The account or installation could not be verified.",
        PreparationProblem.Corrupt => "Saved progress could not be read. Start again to replace it.",
        PreparationProblem.Knowledge => "The approved checks could not be loaded. Nothing has started.",
        PreparationProblem.Changed => "The approved checks or locations have changed. Start again to use them.",
        PreparationProblem.Save => "Progress could not be saved. Work has stopped.",
        PreparationProblem.Read => "The check was interrupted. No further work is running.",
        _ when state.Working && state.Run is not { Status: PreparationStatus.Running } => "Preparing the check",
        _ => state.Run switch
        {
            { Status: PreparationStatus.Paused } paused => paused.Pause switch
            {
                PreparationPause.User => "Paused by you. Resume when you’re ready.",
                PreparationPause.Pressure => "Waiting while your PC is busy. Work will resume when the load falls.",
                PreparationPause.Sleep => "Paused for sleep. Work resumes when Windows wakes.",
                _ => "Paused while AI Dev Companion closes."
            },
            { Status: PreparationStatus.Cancelled } => "Cancelled. A new check needs your approval.",
            { Finished: true } run => run.Partial ? "Some locations could not be measured." : "Your overview is ready.",
            { Status: PreparationStatus.Running } run => Phase(run.Phase),
            _ => "Start when you’re ready."
        }
    };

    public static string Phase(PreparationPhase phase) => phase switch
    {
        PreparationPhase.Drives => "Looking at drives",
        PreparationPhase.Harnesses => "Finding coding tools",
        PreparationPhase.Temporary => "Measuring temporary folders",
        PreparationPhase.Markers => "Counting repository and worktree markers",
        PreparationPhase.Caches => "Checking caches",
        PreparationPhase.Consistency => "Checking the results",
        _ => "Putting the picture together"
    };

    public static StorageOverviewText Summary(PreparationSnapshot state)
    {
        if (state.Problem == PreparationProblem.Loading) return new("Local Preparation", "Reading saved progress");
        if (state.Problem != PreparationProblem.None) return new("Needs attention", Describe(state));
        return new(state.Run switch
        {
            { Status: PreparationStatus.Paused } => "Preparation paused",
            { Status: PreparationStatus.Running } => "Preparing locally",
            { Finished: true, Partial: true } => "Partial overview",
            { Finished: true } => "Overview ready",
            _ => "Local Preparation"
        }, Describe(state));
    }
}

internal sealed class PreparationAnnouncements
{
    private long _last;
    private string? _text;
    public bool Changed(string text, long now, bool final)
    {
        if (text == _text || (_text is not null && !final && now - _last < 750)) return false;
        (_last, _text) = (now, text);
        return true;
    }
}
