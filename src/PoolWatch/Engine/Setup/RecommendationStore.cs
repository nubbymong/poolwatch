using System.Globalization;
using System.Text.Json;
using PoolWatch.Core.Model;
using PoolWatch.Core.Recommendations;

namespace PoolWatch.Engine.Setup;

/// <summary>
/// What the setup guide remembers between starts, in setup.json in the data root: when the guide was completed, when the
/// owner chose what PoolWatch keeps on disk (the Records step; absent in 1.0.0-beta.2's file), the
/// suggestions the owner hid (key and when, for 30 days on the clock that only goes forward), and the Simple view's feature
/// cards the owner hid (for good). A hide keeps its time on both clocks within a run; the file keeps its time of day, read
/// onto the forward clock as the file is loaded.
/// Thread-safe. The file is read once, as untrusted: a missing, oversize or malformed one counts as empty (the guide opens
/// again), and only well-formed keys and times are kept (of the feature cards, only the keys of cards there are).
/// </summary>
internal sealed class RecommendationStore
{
    public const string FileName = "setup.json";
    private const int MaxBytes = 64 * 1024, MaxKeys = 200, MaxKeyChars = 200;

    private readonly AppPaths _paths;
    private readonly Log _log;
    private readonly Func<Moment> _clock;
    private readonly object _lock = new();
    private DateTime? _completedUtc, _recordsChosenUtc;
    private bool _legacyStorageWelcome;
    private Dictionary<string, Moment> _dismissed = new(StringComparer.Ordinal);
    private HashSet<string> _hiddenFeatures = new(StringComparer.Ordinal);

    /// <param name="clock">Reads the two clocks (<see cref="Moment.Now"/>; a test gives its own): the file's hides are read onto the forward clock at it.</param>
    public RecommendationStore(AppPaths paths, Log log, Func<Moment>? clock = null)
    {
        _paths = paths;
        _log = log;
        _clock = clock ?? Moment.Now;
        Load();
    }

    /// <summary>Always in the data root (never under --out): the guide is about this PC, not one headless run.</summary>
    private string StoreFile => _paths.Guard.CheckReal(Path.Combine(_paths.DataRoot, FileName));

    public bool GuideCompleted { get { lock (_lock) return _completedUtc is not null; } }

    /// <summary>Whether the Storage Watch introduction should recap the earlier app for a returning user.</summary>
    public bool ShowLegacyStorageWelcome { get { lock (_lock) return _legacyStorageWelcome; } }

    public void MarkGuideCompleted(DateTime utc)
    {
        lock (_lock)
        {
            _completedUtc ??= utc;
            Save();
        }
    }

    /// <summary>
    /// The owner chose what PoolWatch keeps on disk (setup's Records step, the step alone after an upgrade, or a Settings
    /// save that changes the record mode or the cleanup days). A setup.json
    /// without it (1.0.0-beta.2's, which had no such step) says no choice was made, so that step opens by itself once setup
    /// was completed, until one is.
    /// </summary>
    public bool RecordsChosen { get { lock (_lock) return _recordsChosenUtc is not null; } }

    public void MarkRecordsChosen(DateTime utc)
    {
        lock (_lock)
        {
            if (_recordsChosenUtc is not null) return;
            _recordsChosenUtc = utc;
            Save();
        }
    }

    /// <summary>A copy of the hidden keys and when each was hidden, on both clocks.</summary>
    public IReadOnlyDictionary<string, Moment> Dismissed { get { lock (_lock) return new Dictionary<string, Moment>(_dismissed, StringComparer.Ordinal); } }

    /// <summary>Hides a suggestion's key at <paramref name="at"/> for <see cref="RecommendationRules.DismissFor"/>; hides older than that are forgotten.</summary>
    public void Dismiss(string key, Moment at)
    {
        if (key.Length is 0 or > MaxKeyChars) return;
        lock (_lock)
        {
            _dismissed[key] = at;
            _dismissed = Bounded(_dismissed, at);
            Save();
        }
    }

    /// <summary>The feature cards hidden (<see cref="DiscoveryCard.Key"/>): hidden for good.</summary>
    public IReadOnlySet<string> HiddenFeatures { get { lock (_lock) return new HashSet<string>(_hiddenFeatures, StringComparer.Ordinal); } }

    /// <summary>Hides a feature card for good (only the key of one of <see cref="Discovery.All"/>).</summary>
    public void HideFeature(string key)
    {
        if (!IsFeatureKey(key)) return;
        lock (_lock)
        {
            if (!_hiddenFeatures.Add(key)) return;
            Save();
        }
    }

    /// <summary>The keys of the feature cards there are: the only keys kept, so the list is never longer than the cards.</summary>
    private static readonly IReadOnlySet<string> FeatureKeys = Discovery.All.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);

    private static bool IsFeatureKey(string? key) => key is not null && FeatureKeys.Contains(key);

    /// <summary>A JSON string's text, or null when it is not valid text (a lone half of a surrogate pair).</summary>
    private static string? TextOf(JsonElement e)
    {
        try { return e.GetString(); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Hides still in force at <paramref name="now"/> on the clock that only goes forward (each hide's <see cref="Moment.Ms"/>),
    /// the newest <see cref="MaxKeys"/>.
    /// </summary>
    private static Dictionary<string, Moment> Bounded(IEnumerable<KeyValuePair<string, Moment>> keys, Moment now) =>
        keys.Where(kv => kv.Key.Length is > 0 and <= MaxKeyChars && now.Ms - kv.Value.Ms < (long)RecommendationRules.DismissFor.TotalMilliseconds)
            .OrderByDescending(kv => kv.Value.Ms).Take(MaxKeys).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    private void Load()
    {
        try
        {
            string file = StoreFile;
            if (!File.Exists(file)) return;
            if (new FileInfo(file).Length > MaxBytes) { _log.Info("setup: setup.json is too large; ignored"); return; }
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty("guideCompletedUtc", out var c) && c.ValueKind == JsonValueKind.String && c.TryGetDateTime(out var completed))
                _completedUtc = completed.ToUniversalTime();
            _legacyStorageWelcome = _completedUtc is not null &&
                (!root.TryGetProperty("legacyStorageWelcome", out var welcome) || welcome.ValueKind == JsonValueKind.True);
            if (root.TryGetProperty("recordsChosenUtc", out var r) && r.ValueKind == JsonValueKind.String && r.TryGetDateTime(out var chosen))
                _recordsChosenUtc = chosen.ToUniversalTime();
            if (root.TryGetProperty("dismissed", out var d) && d.ValueKind == JsonValueKind.Object)
            {
                // Each hide's time of day is read onto the forward clock as the file loads (Moment.Read): its 30 days go on
                // from there on the forward clock. A time after now (the system clock was set back, or the file was edited)
                // is now, so that hide runs out 30 days from now, not 30 days after a time still to come.
                var loaded = _clock();
                _dismissed = Bounded(d.EnumerateObject()
                    .Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.TryGetDateTime(out _))
                    .Select(p => KeyValuePair.Create(p.Name, loaded.Read(p.Value.GetDateTime().ToUniversalTime()))), loaded);
            }
            if (root.TryGetProperty("hiddenFeatures", out var h) && h.ValueKind == JsonValueKind.Array)
                // Only the cards' own keys, each once: never longer than the cards, whatever the file holds (a key given twice,
                // or text that is not valid, is never what drops a real one).
                _hiddenFeatures = h.EnumerateArray().Where(k => k.ValueKind == JsonValueKind.String).Select(TextOf).OfType<string>()
                    .Where(IsFeatureKey).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) { _log.Info("setup: setup.json not read: " + ex.Message); }
    }

    /// <summary>Lock held. Written to a temp file and moved over the old one, through the write policy.</summary>
    private void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(new
            {
                version = 1,
                guideCompletedUtc = _completedUtc?.ToString("o", CultureInfo.InvariantCulture),
                legacyStorageWelcome = _legacyStorageWelcome,
                recordsChosenUtc = _recordsChosenUtc?.ToString("o", CultureInfo.InvariantCulture),
                dismissed = _dismissed.ToDictionary(kv => kv.Key, kv => kv.Value.Utc.ToString("o", CultureInfo.InvariantCulture)),
                hiddenFeatures = _hiddenFeatures.Order(StringComparer.Ordinal).ToList(),
            }, new JsonSerializerOptions { WriteIndented = true });
            string file = StoreFile;
            File.WriteAllText(_paths.Guard.CheckReal(file + ".tmp"), json);
            File.Move(_paths.Guard.CheckReal(file + ".tmp"), _paths.Guard.CheckReal(file), overwrite: true);
        }
        catch (Exception ex) { _log.Info("setup: setup.json not saved: " + ex.Message); }
    }
}
