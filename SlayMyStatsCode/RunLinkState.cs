namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What the uploader tells anyone watching, one note per step of sending the queue.</summary>
public enum UploadNoteKind
{
    /// <summary>A pass over the queue is starting; <see cref="UploadNote.Starts"/> are the runs it will try.</summary>
    Sending,
    /// <summary>The pass failed in a way worth retrying; the runs stay queued and are tried again after a delay.</summary>
    Retry,
    /// <summary>Uploads are paused (the config says so); the runs stay queued.</summary>
    Held,
    /// <summary>The site refused for good; nothing more is sent until the game is restarted.</summary>
    Stopped,
    /// <summary>The site accepted the file with these runs; it still has to process it.</summary>
    Stored,
    /// <summary>The site's result file for an upload that held these runs (counts only).</summary>
    Result,
    /// <summary>The site told the uploader the player's slug.</summary>
    Slug,
}

/// <summary>One note from <see cref="Uploader"/>. <paramref name="Starts"/> are the start times of the runs it is
/// about (empty for a slug). The counts are the whole batch's, never one run's.</summary>
public sealed record UploadNote(UploadNoteKind Kind, IReadOnlyList<long> Starts, string? Slug = null,
    int Added = 0, int Duplicates = 0, int Rejected = 0, int Held = 0, bool Failed = false);

/// <summary>Where the run stands, which is also what the run-end button says.</summary>
public enum RunLinkStage { Uploading, Publishing, Queued, Ready, Unavailable, Unverified }

/// <summary>
/// Everything the button needs, in one value: who the run is (profile, player's slug, run start: the identity the
/// state was verified for), what to say, and whether it can be clicked. <see cref="Url"/> is only ever set when
/// <see cref="Stage"/> is Ready, and is built from that identity, never from whatever the uploader knows later.
/// </summary>
public sealed record RunLinkSnapshot(string? Profile, string? Slug, long Start, RunLinkStage Stage, string Label,
    bool Show, bool Enabled, string? Url);

/// <summary>
/// The run-end screen's button for the run that just ended, as pure logic with no Godot or game code (the probe
/// tests it: "runlink"). It follows the uploader's notes and the site's own runs list, and only reaches Ready, the
/// one state with a click, once that list contains this run for this player. A link to a run the site doesn't
/// have yet would open the wrong page, so nothing but the site's own list is allowed to enable it.
///
/// Rules it keeps:
/// <list type="bullet">
/// <item>Notes arrive on any thread and in any order. Each is matched to the run by start time, and a note about
/// another run changes nothing. Once the run is stored, older notes about sending it (retry, stop) are stale and
/// ignored; once the run is listed (Ready) every later note is ignored, so it never goes back.</item>
/// <item>Verification starts when the run is stored, not when the result file arrives; the result file only
/// makes the next lookup come at once. Lookups back off (10, 20, 40, 80 s, then every 60 s) until a deadline. A lookup that failed says
/// nothing: it is "unknown", never "unavailable".</item>
/// <item>The site's counts are per batch. In a batch of several runs a rejected or held count can't be pinned on
/// this run while its listing may only be late, so the run stays pending until the deadline. In a batch of this
/// run alone the counts are about it, and it shows as unavailable (a later listing still wins).</item>
/// <item>No slug yet (the very first upload hasn't answered) means nothing shows; it appears once a note or a
/// lookup brings the slug.</item>
/// </list>
/// </summary>
public sealed class RunLinkState
{
    public const string LabelUploading = "Uploading run…";
    public const string LabelPublishing = "Publishing run…";
    public const string LabelQueued = "Run queued";
    public const string LabelReady = "View run online";
    public const string LabelUnavailable = "Run unavailable";
    // Draft wording: not yet approved.
    public const string LabelUnverified = "Couldn't verify run";

    /// <summary>The longest label, which the button's width is made for.</summary>
    public static readonly string[] AllLabels =
        [LabelUploading, LabelPublishing, LabelQueued, LabelReady, LabelUnavailable, LabelUnverified];

    /// <summary>Gaps after each answered lookup: 10, 20, 40, 80 s, then every 60 s (the lookups share the mod's small hourly request budget).</summary>
    private static readonly double[] BackoffSeconds = [10, 20, 40, 80];
    private const double SteadySeconds = 60;
    /// <summary>A scheduled lookup is skipped when one answered less than this ago.</summary>
    private static readonly TimeSpan JustAnswered = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Deadline = TimeSpan.FromMinutes(3);

    private readonly object _gate = new();
    private readonly Func<DateTime> _now;
    private readonly Action<string>? _log;
    private readonly string? _profile;
    private readonly long _start;
    private string? _slug;
    private string? _verifiedSlug;
    private bool _stored, _queued, _stopped, _listed, _problem, _alone, _lastKnown, _inFlight, _receiptDue;
    private int _answers;
    private DateTime? _lastAnswer;
    private DateTime? _deadline;
    private DateTime _nextLookup = DateTime.MaxValue;
    private RunLinkSnapshot? _last;

    /// <summary>Raised (outside the lock, on whatever thread caused it) when what the button shows changed. A
    /// listener must read <see cref="Snapshot"/> again rather than trust a payload: calls can overtake each other.</summary>
    public event Action<RunLinkSnapshot>? Changed;

    public RunLinkState(string? profile, string? slug, long start, Func<DateTime>? now = null, Action<string>? log = null)
    {
        _profile = profile;
        _start = start;
        _slug = RunLink.IsSlug(slug) ? slug : null;
        _now = now ?? (() => DateTime.UtcNow);
        _log = log;
    }

    public long Start => _start;

    /// <summary>The state right now, computed fresh (the deadline passes with time, not with a note).</summary>
    public RunLinkSnapshot Snapshot()
    {
        lock (_gate) return Compute();
    }

    private RunLinkSnapshot Compute()
    {
        DateTime now = _now();
        RunLinkStage stage;
        if (_listed) stage = RunLinkStage.Ready;
        else if (_stopped) stage = RunLinkStage.Unavailable;
        else if (_stored)
        {
            bool past = _deadline is { } d && now >= d;
            if (_problem && _alone) stage = RunLinkStage.Unavailable;
            else if (past) stage = _problem && _lastKnown ? RunLinkStage.Unavailable : RunLinkStage.Unverified;
            else stage = RunLinkStage.Publishing;
        }
        else stage = _queued ? RunLinkStage.Queued : RunLinkStage.Uploading;

        string label = stage switch
        {
            RunLinkStage.Ready => LabelReady,
            RunLinkStage.Publishing => LabelPublishing,
            RunLinkStage.Queued => LabelQueued,
            RunLinkStage.Unavailable => LabelUnavailable,
            RunLinkStage.Unverified => LabelUnverified,
            _ => LabelUploading,
        };
        string? slug = stage == RunLinkStage.Ready ? _verifiedSlug : _slug;
        string? url = stage == RunLinkStage.Ready ? RunLink.Url(_verifiedSlug, _start) : null;
        return new RunLinkSnapshot(_profile, slug, _start, stage, label, RunLink.IsSlug(slug), url != null, url);
    }

    /// <summary>Take in a note from the uploader. A note that isn't about this run changes nothing.</summary>
    public void Apply(UploadNote note)
    {
        lock (_gate)
        {
            if (_listed) return;
            DateTime now = _now();
            bool mine = note.Starts.Contains(_start);
            switch (note.Kind)
            {
                case UploadNoteKind.Slug:
                    if (RunLink.IsSlug(note.Slug)) _slug = note.Slug;
                    break;
                case UploadNoteKind.Sending:
                    if (mine && !_stored) _queued = false;
                    break;
                case UploadNoteKind.Retry:
                case UploadNoteKind.Held:
                    if (mine && !_stored) _queued = true;
                    break;
                case UploadNoteKind.Stopped:
                    if (mine && !_stored)
                    {
                        _stopped = true;
                        // One more look at the site: the run may be there already (an earlier upload, a duplicate).
                        _deadline ??= now + Deadline;
                        _nextLookup = now;
                    }
                    break;
                case UploadNoteKind.Stored:
                    if (mine && !_stored)
                    {
                        _stored = true;
                        _stopped = false;
                        _queued = false;
                        _deadline = now + Deadline;
                        _nextLookup = now;   // look as soon as it is stored; later looks back off
                    }
                    break;
                case UploadNoteKind.Result:
                    if (mine && _stored)
                    {
                        if (note.Rejected > 0 || note.Held > 0 || note.Failed)
                        {
                            _problem = true;
                            _alone = note.Starts.Count == 1;
                        }
                        _nextLookup = now;
                        _receiptDue = true;   // the receipt's own lookup is never skipped
                    }
                    break;
            }
        }
        Publish();
    }

    /// <summary>
    /// Whether to ask the site for its runs list now, and if so, remember one is out (so two never overlap). Only
    /// while the run is stored (or its upload stopped) and the deadline hasn't passed. Answer it with <see cref="LookupDone"/>.
    /// </summary>
    public bool BeginLookup()
    {
        lock (_gate)
        {
            if (_listed || _inFlight || _deadline is not { } d) return false;
            DateTime now = _now();
            if (now >= d || now < _nextLookup) return false;
            if (!_receiptDue && _lastAnswer is { } last && now - last < JustAnswered) return false;
            _receiptDue = false;
            _inFlight = true;
            return true;
        }
    }

    /// <summary>The answer to a lookup: the site's slug for the player and every run start it lists, or null runs when
    /// the lookup failed (unknown, which changes nothing but the next try). The run is verified only when the list
    /// holds its start and the answer carries a slug to build the page from.</summary>
    public void LookupDone(string? slug, IReadOnlyCollection<long>? runs)
    {
        lock (_gate)
        {
            _inFlight = false;
            DateTime now = _now();
            _lastAnswer = now;
            double gap = _answers < BackoffSeconds.Length ? BackoffSeconds[_answers] : SteadySeconds;
            _answers++;
            _nextLookup = _receiptDue ? now : now + TimeSpan.FromSeconds(gap);   // a receipt that came while this was out is looked up next
            if (_listed) return;
            if (runs == null)
            {
                _lastKnown = false;
            }
            else
            {
                _lastKnown = true;
                if (RunLink.IsSlug(slug)) _slug = slug;
                if (runs.Contains(_start) && RunLink.IsSlug(slug ?? _slug))
                {
                    _listed = true;
                    _verifiedSlug = slug ?? _slug;
                }
            }
        }
        Publish();
    }

    /// <summary>Whether looking is over: the run is listed, or its deadline has passed.</summary>
    public bool Settled()
    {
        lock (_gate) return _listed || (_deadline is { } d && _now() >= d);
    }

    /// <summary>Re-check the clock (the deadline) and raise <see cref="Changed"/> if the button now says something else.</summary>
    public void Tick() => Publish();

    private void Publish()
    {
        RunLinkSnapshot snapshot;
        lock (_gate)
        {
            snapshot = Compute();
            if (snapshot == _last) return;
            bool labelChanged = _last == null || _last.Label != snapshot.Label || _last.Show != snapshot.Show;
            _last = snapshot;
            if (labelChanged)
                _log?.Invoke(snapshot.Show ? $"Run link: {snapshot.Label}" : "Run link: not shown yet, the site hasn't given the player's name.");
        }
        Changed?.Invoke(snapshot);
    }
}
