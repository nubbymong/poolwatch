using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using PoolWatch.Core.Model;
using PoolWatch.Core.Updates;

namespace PoolWatch.Engine;

/// <summary>A stable PoolWatch release newer than the one running.</summary>
/// <param name="Version">"1.2.0".</param>
/// <param name="PageUrl">Its release page on GitHub (<see cref="ReleasePage.IsValid"/>).</param>
internal sealed record UpdateRelease(string Version, string PageUrl)
{
    /// <summary>What the window and the tray say.</summary>
    public string Text => $"AI Dev Companion {Version} is available";
}

internal enum UpdateOutcome { UpToDate, Newer, Failed }

/// <summary>The last check: when it ran and what it found.</summary>
internal sealed record UpdateResult(DateTime CheckedUtc, UpdateOutcome Outcome);

/// <summary>
/// Shares one daily timer between release notices and optional knowledge checks. For release notices, PoolWatch asks GitHub for its
/// latest stable release (one GET without authentication or cookies: nothing about the PC is sent, GitHub sees the
/// address the request comes from) and, when that release is newer than the one running, raises <see cref="Found"/>
/// with its version and release page. It never downloads or runs anything. The answer is kept in the cache folder, so
/// the notice survives a restart and a restart does not bring the next check forward. Every failure (offline, GitHub's
/// rate limit, a malformed or oversized answer, a page that is not PoolWatch's) is quiet: the first is logged, the rest
/// only after a check works again. <see cref="Available"/> and <see cref="LastResult"/> are immutable records swapped
/// whole, so any thread may read them.
/// </summary>
internal sealed class UpdateCheck : IDisposable
{
    /// <summary>
    /// The number stays with the repository through a rename or a transfer, so whoever holds the name later cannot
    /// answer for PoolWatch. Only the two exact release paths in <see cref="ReleasePage"/> are accepted.
    /// </summary>
    public const string RepositoryId = "1435312349";
    public const string LatestUrl = "https://api.github.com/repositories/" + RepositoryId + "/releases/latest";
    /// <summary>GitHub's answer for one release, notes included, is tens of kilobytes; a longer one is refused.</summary>
    internal const int MaxResponseBytes = 1024 * 1024;
    /// <summary>The most of a message's text that goes into the log (<see cref="OneLine"/>).</summary>
    internal const int MaxLoggedChars = 200;
    internal const string StateName = "update-check.json";
    private const int MaxStateBytes = 4096;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    /// <summary>The first check waits at least this long after start-up (start-up is busy), and up to twice it.</summary>
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    /// <summary>Added at random to each day, so PCs that start together do not all ask at the same moment.</summary>
    private static readonly TimeSpan IntervalJitter = TimeSpan.FromHours(1);
    /// <summary>
    /// The longest the timer waits before it looks at the clock again. A timer counts only the time the PC is awake, so a
    /// wait of a whole day would make the check a night late on a PC that sleeps, or days late on a laptop.
    /// </summary>
    private static readonly TimeSpan MaxWait = TimeSpan.FromHours(6);

    private readonly AppPaths _paths;
    private readonly Log _log;
    private readonly Func<bool> _enabled;
    private readonly Func<HttpMessageHandler> _newHandler;
    private readonly SemVersion _running;
    /// <summary>Both clocks: a check is stamped with the time of day and scheduled on the clock that only goes forward.</summary>
    private readonly Func<Moment> _clock;
    private readonly TimeSpan _timeout;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private readonly object _stateLock = new();
    private readonly IKnowledgeUpdates? _knowledge;
    private readonly Func<bool>? _knowledgeEnabled;
    private System.Threading.Timer? _timer;
    private bool _disposed;
    /// <summary>When the next check is due, on the clock that only goes forward. Before <see cref="Start"/> it is due at once.</summary>
    private long _dueMs = long.MinValue;
    private long _knowledgeDueMs = long.MinValue;
    private DateTime? _knowledgeCheckedUtc;
    private bool _stateLoaded;
    private Task? _knowledgeRun;
    private CancellationTokenSource? _knowledgeStop;
    private Task? _knowledgeCancellation;
    /// <summary>The latest stable release GitHub reported; kept when a later check fails.</summary>
    private (SemVersion version, string page)? _latest;
    private bool _failureLogged;

    public UpdateCheck(AppPaths paths, Log log, Func<bool> enabled, IKnowledgeUpdates knowledge, Func<bool> knowledgeEnabled)
        : this(paths, log, enabled, NewHandler, RunningVersion(), Moment.Now, DefaultTimeout, knowledge, knowledgeEnabled) { }

    /// <param name="enabled">The setting, read at each due time: while it is off nothing is sent.</param>
    /// <param name="newHandler">A new HTTP handler for each check, disposed after it. Tests pass a fake: no test reaches GitHub.</param>
    /// <param name="running">The version running (default: <see cref="RunningVersion"/>).</param>
    internal UpdateCheck(AppPaths paths, Log log, Func<bool> enabled, Func<HttpMessageHandler> newHandler, SemVersion running,
        Func<Moment> clock, TimeSpan timeout, IKnowledgeUpdates? knowledge = null, Func<bool>? knowledgeEnabled = null)
    {
        _paths = paths;
        _log = log;
        _enabled = enabled;
        _newHandler = newHandler;
        _running = running;
        _clock = clock;
        _timeout = timeout;
        _knowledge = knowledge;
        _knowledgeEnabled = knowledgeEnabled;
    }

    /// <summary>
    /// Raised on a thread-pool thread when a check finds a release newer than the one running and later than the latest
    /// one known before: once per version, also across restarts (a restored one is in <see cref="Available"/> from
    /// <see cref="Start"/> on).
    /// </summary>
    public event Action<UpdateRelease>? Found;
    public event Action? KnowledgeStatusChanged;

    private bool KnowledgeAllowed => _knowledge is not null && _knowledgeEnabled?.Invoke() == true;

    /// <summary>
    /// The newer release to tell the user about, or null (up to date, or not checked yet). It can change without
    /// <see cref="Found"/> (a release taken back gives the older one, or null when none is newer), so the window reads it
    /// each time it draws the notice.
    /// </summary>
    public UpdateRelease? Available { get; private set; }

    /// <summary>The last check, or null before the first one.</summary>
    public UpdateResult? LastResult { get; private set; }

    private string StateFile => _paths.Guard.CheckReal(Path.Combine(_paths.EnsureDir(_paths.CacheDir), StateName));

    /// <summary>The running version: the informational version ("1.0.0+78b1fec"), else the assembly version.</summary>
    internal static SemVersion RunningVersion()
    {
        var assembly = typeof(UpdateCheck).Assembly;
        if (SemVersion.TryParse(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion, out var v)) return v;
        var n = assembly.GetName().Version ?? new Version(0, 0, 0);
        return new SemVersion(n.Major, n.Minor, Math.Max(n.Build, 0));
    }

    /// <summary>
    /// When the first check after start-up is due: a day after the last one, but never within a few minutes of start-up.
    /// Never checked, or the last check is in the future (the clock went back): a few minutes from now.
    /// </summary>
    /// <param name="jitter">From 0 to 1.</param>
    internal static TimeSpan FirstDelay(DateTime? lastUtc, DateTime nowUtc, double jitter)
    {
        var soonest = StartDelay * (1 + jitter);
        if (lastUtc is not { } last || last > nowUtc) return soonest;
        var due = last + Interval - nowUtc;
        return due > soonest ? due : soonest;
    }

    /// <summary>
    /// How long the timer waits before it looks at the clock again: until the check is due (both on the clock that only goes
    /// forward), but never longer than <see cref="MaxWait"/>.
    /// </summary>
    internal static TimeSpan NextWake(long dueMs, long nowMs) =>
        dueMs > nowMs && dueMs - nowMs < (long)MaxWait.TotalMilliseconds ? TimeSpan.FromMilliseconds(dueMs - nowMs) : MaxWait;

    /// <summary>Restores the saved answer and arms the first check. Only the first call does anything, and none after Dispose.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_disposed || _timer is not null) return;
            var now = _clock();
            double jitter = Random.Shared.NextDouble();
            // The last check comes back from the file as a time of day, so how long ago it was is read on the system clock;
            // the delay that gives is timed on the forward clock.
            lock (_stateLock)
            {
                Load();
                _dueMs = now.Ms + (long)FirstDelay(LastResult?.CheckedUtc, now.Utc, jitter).TotalMilliseconds;
                if (_knowledgeRun is null)
                    _knowledgeDueMs = now.Ms + (long)FirstDelay(_knowledgeCheckedUtc, now.Utc, jitter).TotalMilliseconds;
            }
            _timer = new System.Threading.Timer(_ => _ = RunDue(), null, WakeAfter(now.Ms), Timeout.InfiniteTimeSpan);
        }
    }

    private TimeSpan WakeAfter(long nowMs)
    {
        var release = _enabled() ? NextWake(_dueMs, nowMs) : MaxWait;
        var knowledge = !KnowledgeAllowed ? MaxWait :
            nowMs >= _knowledgeDueMs ? TimeSpan.FromSeconds(1) : NextWake(_knowledgeDueMs, nowMs);
        return release < knowledge ? release : knowledge;
    }

    private static long NextDue(long nowMs) =>
        nowMs + (long)(Interval + IntervalJitter * Random.Shared.NextDouble()).TotalMilliseconds;

    /// <summary>
    /// Starts each due check whose setting allows it and makes that check due again a day later. A check that is off
    /// stays due. Then the next wake follows the earliest enabled schedule.
    /// </summary>
    internal async Task RunDue()
    {
        Task knowledge;
        bool release;
        lock (_lock)
        {
            if (_disposed) return;
            long nowMs = _clock().Ms;
            release = nowMs >= _dueMs && _enabled();
            if (release) _dueMs = NextDue(nowMs);
            knowledge = nowMs >= _knowledgeDueMs ? StartKnowledgeCheck(nowMs) : Task.CompletedTask;
        }
        try
        {
            if (release) await CheckNow(_stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
        catch (Exception ex) { LogFailure($"update check failed: {ex.GetType().Name}: {ex.Message}"); }
        await knowledge.ConfigureAwait(false);
        lock (_lock) if (!_disposed) _timer?.Change(WakeAfter(_clock().Ms), Timeout.InfiniteTimeSpan);
    }

    public Task CheckKnowledgeNow()
    {
        lock (_lock) return StartKnowledgeCheck(_clock().Ms);
    }

    public Task<(KnowledgeStatus Storage, KnowledgeStatus Memory)> ReadKnowledgeStatusAsync() =>
        Task.Run(() => (Storage: ReadKnowledgeStatus(KnowledgeKind.Storage), Memory: ReadKnowledgeStatus(KnowledgeKind.Memory)));

    private KnowledgeStatus ReadKnowledgeStatus(KnowledgeKind kind)
    {
        try { return _knowledge?.ReadStatus(kind) ?? new(null, null, null); }
        catch (Exception ex)
        {
            _log.Info($"{kind} knowledge status unavailable ({ex.GetType().Name})");
            return new(null, null, KnowledgeOutcome.Unavailable);
        }
    }

    /// <summary>Called when Settings applies the preference. Cancels the active request without waiting on the UI thread.</summary>
    public void KnowledgePreferenceChanged()
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (!KnowledgeAllowed) CancelKnowledgeCheck();
            _timer?.Change(WakeAfter(_clock().Ms), Timeout.InfiniteTimeSpan);
        }
    }

    private void CancelKnowledgeCheck()
    {
        if (_knowledgeStop is { } stop) _knowledgeCancellation ??= stop.CancelAsync();
    }

    // Called under _lock. A manual click during a scheduled check joins that check and never starts another pair.
    private Task StartKnowledgeCheck(long nowMs)
    {
        if (_disposed || !KnowledgeAllowed) return Task.CompletedTask;
        if (_knowledgeRun is { } running) return running;
        long previousDueMs = _knowledgeDueMs;
        _knowledgeDueMs = NextDue(nowMs);
        var stop = _knowledgeStop = new CancellationTokenSource();
        return _knowledgeRun = Task.Run(() => RunKnowledgeCheck(stop, previousDueMs));
    }

    private async Task RunKnowledgeCheck(CancellationTokenSource stop, long previousDueMs)
    {
        try
        {
            await Task.WhenAll(Task.Run(() => CheckKnowledgeChannel(KnowledgeKind.Storage, stop.Token)),
                Task.Run(() => CheckKnowledgeChannel(KnowledgeKind.Memory, stop.Token))).ConfigureAwait(false);
            if (!stop.IsCancellationRequested)
            {
                lock (_stateLock)
                {
                    Load();
                    _knowledgeCheckedUtc = _clock().Utc;
                    Save();
                }
            }
            KnowledgeStatusChanged?.Invoke();
        }
        catch (Exception ex) { _log.Info($"knowledge check failed ({ex.GetType().Name})"); }
        finally
        {
            Task? cancellation;
            lock (_lock)
            {
                cancellation = _knowledgeCancellation;
                _knowledgeCancellation = null;
                _knowledgeStop = null;
                _knowledgeRun = null;
                if (stop.IsCancellationRequested) _knowledgeDueMs = previousDueMs;
                if (!_disposed) _timer?.Change(WakeAfter(_clock().Ms), Timeout.InfiniteTimeSpan);
            }
            try { if (cancellation is not null) await cancellation.ConfigureAwait(false); }
            catch (Exception ex) { _log.Info($"knowledge check cancellation failed ({ex.GetType().Name})"); }
            finally { stop.Dispose(); }
        }
    }

    private async Task CheckKnowledgeChannel(KnowledgeKind kind, CancellationToken stop)
    {
        // The data layer bounds each channel's own requests and honours cancellation at promotion.
        if (!KnowledgeAllowed || stop.IsCancellationRequested) return;
        try { await _knowledge!.CheckAsync(kind, stop).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { _log.Info($"{kind} knowledge check failed ({ex.GetType().Name})"); }
    }

    /// <summary>One check: asks GitHub, then updates <see cref="Available"/>, <see cref="LastResult"/> and the saved answer.</summary>
    internal async Task<UpdateResult> CheckNow(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var answer = await Ask(stop);
        UpdateRelease? found = null;
        UpdateResult result;
        lock (_stateLock)
        {
            UpdateOutcome outcome;
            if (answer.Failure is { } why)
            {
                outcome = UpdateOutcome.Failed;
                LogFailure("update check failed: " + why);
            }
            else
            {
                _failureLogged = false;
                var previous = _latest?.version;
                if (answer.Version is { } version) _latest = (version, answer.Page!);
                var newer = NewerThanRunning();
                // Only a release later than the latest one known before is announced: when a release is taken back and GitHub's
                // latest goes back to an older one, that one is not announced again.
                if (newer is not null && answer.Version?.CompareTo(previous) > 0) found = newer;
                Available = newer;
                outcome = newer is null ? UpdateOutcome.UpToDate : UpdateOutcome.Newer;
            }
            result = new UpdateResult(_clock().Utc, outcome);
            LastResult = result;
            Save();
        }
        if (found is not null)
        {
            _log.Info($"update check: {found.Text} ({found.PageUrl})");
            try { Found?.Invoke(found); } catch (Exception ex) { _log.Info(OneLine("update notice failed: " + ex.Message)); }
        }
        return result;
    }

    /// <summary>What GitHub said: the latest stable release, <see cref="NotStable"/>, or why not.</summary>
    private readonly record struct Answer(SemVersion? Version, string? Page, string? Failure)
    {
        /// <summary>The latest release is a pre-release or a draft: nothing to offer, and not a failure.</summary>
        public static readonly Answer NotStable = new(null, null, null);

        public static Answer Fail(string why) => new(null, null, why);
    }

    private async Task<Answer> Ask(CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(_timeout);
        // HttpMessageInvoker rather than HttpClient: it hands back the body unread, so ReadBounded can stop at the limit,
        // and the handler goes with it after the check, so nothing stays open between checks.
        using var http = new HttpMessageInvoker(_newHandler(), disposeHandler: true);
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("PoolWatch", _running.ToString()));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        try
        {
            using var response = await http.SendAsync(request, timeout.Token);
            if (RateLimited(response)) return Answer.Fail("GitHub's rate limit was reached");
            if (response.StatusCode == HttpStatusCode.Forbidden) return Answer.Fail("the request was refused (403), by GitHub or by a proxy on the way");
            // GitHub's answer when the repository has no release yet, and also when it does not know that address any more.
            if (response.StatusCode == HttpStatusCode.NotFound) return Answer.Fail("not found (404): no release yet, or GitHub no longer answers this address");
            if (response.StatusCode != HttpStatusCode.OK) return Answer.Fail($"GitHub answered {(int)response.StatusCode}");
            var body = await ReadBounded(response.Content, timeout.Token);
            return body is null ? Answer.Fail("the answer was too large") : ParseRelease(body);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return Answer.Fail($"no answer within {_timeout.TotalSeconds:0.#} s"); }
        // Only the kind of error: its text can quote what the server or a proxy sent.
        catch (HttpRequestException ex) { return Answer.Fail($"GitHub could not be reached ({ex.HttpRequestError})"); }
        catch (IOException ex) { return Answer.Fail($"the answer was cut off ({(ex is HttpIOException h ? h.HttpRequestError.ToString() : ex.GetType().Name)})"); }
    }

    /// <summary>GitHub's rate limit: 429, or a 403 that says no requests are left.</summary>
    private static bool RateLimited(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.TooManyRequests ||
        (response.StatusCode == HttpStatusCode.Forbidden &&
         response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.FirstOrDefault() == "0");

    /// <summary>The body, or null when it is longer than <see cref="MaxResponseBytes"/> (refused unread when its length says so).</summary>
    private static async Task<byte[]?> ReadBounded(HttpContent content, CancellationToken stop)
    {
        if (content.Headers.ContentLength > MaxResponseBytes) return null;
        await using var stream = await content.ReadAsStreamAsync(stop);
        using var body = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int n;
        while ((n = await stream.ReadAsync(chunk, stop)) > 0)
        {
            if (body.Length + n > MaxResponseBytes) return null;
            body.Write(chunk, 0, n);
        }
        return body.ToArray();
    }

    /// <summary>
    /// GitHub's latest release: a stable SemVer tag and that release's own page (<see cref="ReleasePage.IsFor"/>, so a notice
    /// never names one release and opens another), or why not.
    /// </summary>
    private static Answer ParseRelease(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Answer.Fail("the answer is not a release");
            string? tag = Text(root, "tag_name");
            if (!SemVersion.TryParse(tag, out var version)) return Answer.Fail("the release tag is not a version");
            if (version.IsPreRelease || Flag(root, "prerelease") || Flag(root, "draft")) return Answer.NotStable;
            string? page = Text(root, "html_url");
            return ReleasePage.IsFor(page, tag)
                ? new(version, page, null)
                : Answer.Fail("the release page is not PoolWatch's page for that release");
        }
        catch (JsonException) { return Answer.Fail("the answer is not valid JSON"); }
        // JsonDocument checks the text of a string only when it is read: GetString throws on bytes that are not UTF-8,
        // and on half of a surrogate pair written as an escape ("\ud800").
        catch (InvalidOperationException) { return Answer.Fail("the answer holds text that is not valid Unicode"); }

        static bool Flag(JsonElement o, string name) => o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
    }

    private static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private UpdateRelease? NewerThanRunning() =>
        _latest is { } l && l.version.CompareTo(_running) > 0 ? new UpdateRelease(l.version.ToString(), l.page) : null;

    /// <summary>Failures are quiet: the first is logged, later ones only after a check has worked again.</summary>
    private void LogFailure(string message)
    {
        if (_failureLogged) return;
        _failureLogged = true;
        _log.Info(OneLine(message) + " (not logged again until a check works)");
    }

    /// <summary>
    /// A message for the log as one line of visible characters, as an error's text can come from the network: every
    /// control character (a carriage return, an escape, C1 codes), line and paragraph separator and formatting character
    /// (such as a direction override, or a tag character beyond U+FFFF, which a reader does not see) becomes "?", and so
    /// does a surrogate without its pair. Judged by Unicode character, not UTF-16 unit, and cut at
    /// <see cref="MaxLoggedChars"/> without splitting one.
    /// </summary>
    internal static string OneLine(string text)
    {
        var line = new StringBuilder(Math.Min(text.Length, MaxLoggedChars) + 3);
        var rest = text.AsSpan();
        while (!rest.IsEmpty)
        {
            bool whole = Rune.DecodeFromUtf16(rest, out var rune, out int used) == System.Buffers.OperationStatus.Done;
            bool hidden = !whole || Rune.IsControl(rune) ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Format;
            if (line.Length + (hidden ? 1 : used) > MaxLoggedChars) return line.Append("...").ToString();
            if (hidden) line.Append('?');
            else line.Append(rest[..used]);
            rest = rest[used..];
        }
        return line.ToString();
    }

    /// <summary>Saves the two schedules and the last release result together. Call with _stateLock held.</summary>
    private void Save()
    {
        try
        {
            var state = new Dictionary<string, string?>
            {
                ["checked"] = LastResult?.CheckedUtc.ToString("o", CultureInfo.InvariantCulture), ["result"] = LastResult?.Outcome.ToString(),
                ["latest"] = _latest?.version.ToString(), ["page"] = _latest?.page,
            };
            if (_knowledgeCheckedUtc is { } knowledgeUtc) state["knowledgeChecked"] = knowledgeUtc.ToString("o", CultureInfo.InvariantCulture);
            string json = JsonSerializer.Serialize(state);
            File.WriteAllText(_paths.Guard.CheckReal(StateFile + ".tmp"), json);
            File.Move(_paths.Guard.CheckReal(StateFile + ".tmp"), _paths.Guard.CheckReal(StateFile), overwrite: true);
        }
        catch (Exception ex) { _log.Info(OneLine("update check result not saved: " + ex.Message)); }
    }

    /// <summary>
    /// Reads the size-bounded cache once, validating the knowledge timestamp and release record independently.
    /// Call with _stateLock held.
    /// </summary>
    private void Load()
    {
        if (_stateLoaded) return;
        _stateLoaded = true;
        try
        {
            if (ReadState(StateFile) is not { } bytes) return;
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            const DateTimeStyles utc = DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal;
            if (DateTime.TryParse(Text(root, "knowledgeChecked"), CultureInfo.InvariantCulture, utc, out var knowledgeUtc))
                _knowledgeCheckedUtc = knowledgeUtc;
            if (!DateTime.TryParse(Text(root, "checked"), CultureInfo.InvariantCulture, utc, out var checkedUtc) ||
                !Enum.TryParse(Text(root, "result"), out UpdateOutcome saved) || !Enum.IsDefined(saved)) return;
            string? latestText = Text(root, "latest"), page = Text(root, "page");
            if (latestText is not null || page is not null) // none yet when no check has worked
            {
                if (!SemVersion.TryParse(latestText, out var latest) || latest.IsPreRelease || !IsPageOf(latest, page)) return;
                _latest = (latest, page!);
            }
            Available = NewerThanRunning();
            _failureLogged = saved == UpdateOutcome.Failed;
            // A newer release saved before PoolWatch itself was updated is no longer newer.
            var outcome = saved == UpdateOutcome.Failed ? saved : Available is null ? UpdateOutcome.UpToDate : UpdateOutcome.Newer;
            LastResult = new UpdateResult(checkedUtc, outcome);
        }
        catch (Exception ex)
        {
            _log.Info(OneLine("update check: the saved result was not read: " + ex.Message));
        }
    }

    /// <summary>
    /// The cache file's bytes, or null when there is no file or it holds more than <see cref="MaxStateBytes"/>. Its size
    /// is not asked of the file before the read: at most that many bytes and one more are read, through the handle the
    /// file was opened with, so a file that grows, or stands in another's place, after a look at its size is never read
    /// past the bound.
    /// </summary>
    private static byte[]? ReadState(string file)
    {
        FileStream stream;
        try { stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (FileNotFoundException) { return null; }
        using (stream) return ReadState(stream);
    }

    /// <summary>
    /// At most <see cref="MaxStateBytes"/> bytes and one more from <paramref name="stream"/>: its bytes, or null when it
    /// holds more. Its length is never asked: the bound is on the bytes read.
    /// </summary>
    internal static byte[]? ReadState(Stream stream)
    {
        var bytes = new byte[MaxStateBytes + 1];
        int read = 0, n;
        while (read < bytes.Length && (n = stream.Read(bytes, read, bytes.Length - read)) > 0) read += n;
        return read > MaxStateBytes ? null : bytes[..read];
    }

    /// <summary>
    /// The cache saves the version without its tag prefix. The saved page must match that version under either
    /// repository name, with the prefix "v", "V" or none.
    /// </summary>
    private static bool IsPageOf(SemVersion version, string? page) =>
        ReleasePage.IsFor(page, "v" + version) || ReleasePage.IsFor(page, "V" + version) ||
        ReleasePage.IsFor(page, version.ToString());

    /// <summary>A plain handler for the one request: no cookies, and no redirects (the address is fixed, so one is a failure, never followed).</summary>
    internal static SocketsHttpHandler NewHandler() => new() { AllowAutoRedirect = false, UseCookies = false };

    /// <summary>Stops the timer and a check in flight.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            CancelKnowledgeCheck();
        }
        // Cancelled, not disposed: a check that is just finishing may still read its token.
        _stop.Cancel();
    }
}
