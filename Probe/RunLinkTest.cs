using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test of the run-end screen's button: the address (<see cref="RunLink"/>: slug and run start, https, never a
/// Steam ID), where the slug is read from, and the button's state machine (<see cref="RunLinkState"/>) on made-up
/// uploader notes and site lists, with a fake clock. Needs no game, Steam or network.
/// </summary>
public static class RunLinkTest
{
    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool pass)
        {
            Console.WriteLine(pass ? $"ok   {what}" : $"FAIL {what}");
            ok &= pass;
        }

        const string steamId = "7656119" + "8012345678";  // built in two parts: a made-up id, not a real one
        string? url = RunLink.Url("splitswigs", 1766000000);
        Check("url: slug and start", url == "https://slay-my-stats.com/u/splitswigs#detail/1766000000");
        Check("url: https", url != null && url.StartsWith("https://"));
        Check("url: slug with suffix", RunLink.Url("bob-2", 5) == "https://slay-my-stats.com/u/bob-2#detail/5");
        Check("url: no steam id", url != null && !url.Contains(steamId) && !url.Contains("7656119"));
        foreach (string? bad in new[] { null, "", "Bob", "a/b", "a b", "a#b", "a?b", "-x", "x-", "../x", "javascript:x", new string('a', 65) })
            Check($"url: refuses slug '{bad}'", RunLink.Url(bad, 5) == null);
        Check("url: refuses no start", RunLink.Url("bob", 0) == null);

        Check("headless: no uploads", !RunLink.UploadsAllowedFor(["SlayTheSpire2.exe", "--headless"]));
        Check("headless: no uploads, other args too", !RunLink.UploadsAllowedFor(["--fast-mp", "--HEADLESS", "--x"]));
        Check("normal: uploads allowed", RunLink.UploadsAllowedFor(["SlayTheSpire2.exe", "--fast-mp"]));
        Check("normal: no args", RunLink.UploadsAllowedFor([]));

        Check("slug in answer", UploadResult.SlugOf("""{"status":"done","slug":"splitswigs","added":1}""") == "splitswigs");
        Check("slug null in answer", UploadResult.SlugOf("""{"slug":null,"maxBytes":5}""") == null);
        Check("slug missing", UploadResult.SlugOf("""{"status":"done"}""") == null);
        Check("slug junk", UploadResult.SlugOf("not json") == null && UploadResult.SlugOf(null) == null);
        Check("slug of wrong kind", UploadResult.SlugOf("""{"slug":5}""") == null && UploadResult.SlugOf("""{"slug":"A/B"}""") == null);

        // Uploader: keeps the slug beside its queue, and says whether uploads are on for a run's profile.
        string dir = Path.Combine(Path.GetTempPath(), "SlayMyStatsProbe", "runlink-" + Guid.NewGuid().ToString("N"));
        try
        {
            UploadSettings on = new(true, null, true, null), off = new(false, null, true, null), only2 = new(true, ["profile2"], true, null);
            UploadSettings current = on;
            Uploader Make() => new(new Uri("https://example.invalid/mod"), dir, () => throw new NotSupportedException(), _ => { }, "0", () => current);
            Uploader up = Make();
            Check("uploader: no slug at first", up.Slug == null);
            Check("uploads on for profile", up.UploadsOn("profile1"));
            current = off;
            Check("uploads off hides", !up.UploadsOn("profile1"));
            current = only2;
            Check("profile not listed hides", !up.UploadsOn("profile1") && up.UploadsOn("profile2"));
            File.WriteAllText(Path.Combine(dir, "slug.txt"), "splitswigs\n");
            Check("uploader: slug read back after a restart", Make().Slug == "splitswigs");
            File.WriteAllText(Path.Combine(dir, "slug.txt"), "Not A Slug");
            Check("uploader: ignores a bad saved slug", Make().Slug == null);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        ok &= StateTests(Check);

        Console.WriteLine(ok ? "PASS" : "FAIL");
        return ok ? 0 : 1;
    }

    private static bool StateTests(Action<string, bool> check)
    {
        bool ok = true;
        void Check(string what, bool pass)
        {
            check(what, pass);
            ok &= pass;
        }

        const long ts = 1766000000, other = 1765000000;
        DateTime clock = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        List<string> log = [];
        RunLinkState Make(string? slug = "bob") => new("profile1", slug, ts, () => clock, log.Add);
        UploadNote Note(UploadNoteKind kind, params long[] starts) => new(kind, starts);
        UploadNote Result(int added, int duplicates, int rejected, int held, params long[] starts) =>
            new(UploadNoteKind.Result, starts, Added: added, Duplicates: duplicates, Rejected: rejected, Held: held);
        // One lookup the way the poller does it: only when due, answered with the site's list (null = it failed).
        bool Lookup(RunLinkState s, string? slug, long[]? runs)
        {
            if (!s.BeginLookup()) return false;
            s.LookupDone(slug, runs);
            return true;
        }
        void Wait(double seconds) => clock += TimeSpan.FromSeconds(seconds);

        Check("labels are exact",
            RunLinkState.LabelUploading == "Uploading run\u2026" && RunLinkState.LabelPublishing == "Publishing run\u2026"
            && RunLinkState.LabelQueued == "Run queued" && RunLinkState.LabelReady == "View run online"
            && RunLinkState.LabelUnavailable == "Run unavailable" && RunLinkState.LabelUnverified == "Couldn't verify run");

        // Uploading -> Publishing -> Ready, and only the site's list enables it.
        {
            RunLinkState s = Make();
            Check("start: Uploading, shown, disabled", s.Snapshot() is { Stage: RunLinkStage.Uploading, Show: true, Enabled: false, Url: null });
            s.Apply(Note(UploadNoteKind.Sending, ts));
            s.Apply(Note(UploadNoteKind.Stored, ts));
            Check("stored: Publishing, disabled", s.Snapshot() is { Stage: RunLinkStage.Publishing, Enabled: false, Url: null, Label: "Publishing run\u2026" });
            Check("lookup right when stored", Lookup(s, "bob", [other]));
            Wait(9);
            Check("no lookup before the first interval", !s.BeginLookup());
            Wait(1);
            Check("lookup after 10 s", Lookup(s, "bob", [other]));
            Check("not listed: still Publishing", s.Snapshot().Stage == RunLinkStage.Publishing);
            Check("no second lookup straight away", !s.BeginLookup());
            Wait(20);
            Check("listed: lookup", Lookup(s, "bob", [other, ts]));
            RunLinkSnapshot ready = s.Snapshot();
            Check("listed: Ready, enabled, url", ready is { Stage: RunLinkStage.Ready, Enabled: true, Label: "View run online" }
                && ready.Url == "https://slay-my-stats.com/u/bob#detail/1766000000");
            Check("settled once listed", s.Settled());
            Check("logged each label once", log.SequenceEqual(["Run link: Uploading run\u2026", "Run link: Publishing run\u2026", "Run link: View run online"]));
        }

        // Retry -> Run queued -> Uploading -> Ready.
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Sending, ts));
            s.Apply(Note(UploadNoteKind.Retry, ts));
            Check("retry: Run queued, disabled", s.Snapshot() is { Stage: RunLinkStage.Queued, Enabled: false, Label: "Run queued" });
            Check("queued: no lookups", !s.BeginLookup());
            s.Apply(Note(UploadNoteKind.Sending, ts));
            Check("sending again: Uploading", s.Snapshot().Stage == RunLinkStage.Uploading);
            s.Apply(Note(UploadNoteKind.Stored, ts));
            Lookup(s, "bob", [ts]);
            Check("then listed: Ready", s.Snapshot().Stage == RunLinkStage.Ready);
        }

        // The result file never arrives: the list alone makes it Ready.
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Stored, ts));
            Lookup(s, "bob", []);
            Wait(10);
            Lookup(s, "bob", [ts]);
            Check("no receipt, listed: Ready", s.Snapshot().Stage == RunLinkStage.Ready);
        }

        // The receipt makes the next lookup come at once.
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Stored, ts));
            s.Apply(Result(1, 0, 0, 0, ts));
            Check("receipt: lookup due at once", s.BeginLookup());
            s.LookupDone("bob", [ts]);
            Check("receipt then listed: Ready", s.Snapshot().Stage == RunLinkStage.Ready);
        }

        // Held in a batch of several runs while the listing is late: pending, then Ready.
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Stored, ts, other));
            s.Apply(Result(1, 0, 0, 1, ts, other));
            Check("multi-run batch with a held run: still Publishing", s.Snapshot().Stage == RunLinkStage.Publishing);
            Check("lookup due after receipt", Lookup(s, "bob", [other]));
            Check("unlisted yet: still Publishing", s.Snapshot().Stage == RunLinkStage.Publishing);
            Wait(10);
            Lookup(s, "bob", [other, ts]);
            Check("listing arrives late: Ready", s.Snapshot().Stage == RunLinkStage.Ready);
        }
        // Held in a multi-run batch and never listed: unavailable only at the deadline, with the list known.
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Stored, ts, other));
            s.Apply(Result(1, 0, 1, 0, ts, other));
            Wait(100);
            Lookup(s, "bob", [other]);
            Wait(81);
            s.Tick();
            Check("multi-run, never listed, list known: Run unavailable at the deadline", s.Snapshot().Stage == RunLinkStage.Unavailable);
        }
        // A batch of this run alone that the site held: unavailable at once (a listing would still win).
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Stored, ts));
            s.Apply(Result(0, 0, 0, 1, ts));
            Check("single-run batch held: Run unavailable", s.Snapshot() is { Stage: RunLinkStage.Unavailable, Enabled: false, Label: "Run unavailable" });
            Lookup(s, "bob", [ts]);
            Check("single-run held but listed: Ready", s.Snapshot().Stage == RunLinkStage.Ready);
        }

        // Deadline with the list never answered: Couldn't verify run, and no more lookups.
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Stored, ts));
            int count = 0;
            for (int i = 0; i < 179; i++)
            {
                if (Lookup(s, "bob", null)) count++;
                Wait(1);
            }
            Check($"failed lookups are unknown, not unavailable", s.Snapshot().Stage == RunLinkStage.Publishing);
            Check($"no answer over the whole deadline: at most 8 lookups (made {count})", count is >= 1 and <= 8);
            Wait(1);
            s.Tick();
            Check("deadline, unknown: Couldn't verify run", s.Snapshot() is { Stage: RunLinkStage.Unverified, Enabled: false, Label: "Couldn't verify run" });
            Check("deadline: no more lookups, settled", !s.BeginLookup() && s.Settled());
            Wait(10);
            Check("a late listing still wins", s.Snapshot().Stage == RunLinkStage.Unverified);
        }

        // Receipt: its lookup still happens right after the stored-time one, and none overlap.
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Stored, ts));
            Check("stored: first lookup", s.BeginLookup());
            Check("no overlap: second begin refused while one is out", !s.BeginLookup());
            s.Apply(Result(1, 0, 0, 0, ts));
            Check("no overlap: receipt does not start a second while one is out", !s.BeginLookup());
            s.LookupDone("bob", []);
            Wait(1);
            Check("receipt lookup still happens right after an answer", s.BeginLookup());
            s.LookupDone("bob", []);
            Wait(2);
            Check("scheduled lookup skipped soon after an answer", !s.BeginLookup());
        }

        // The first-ever upload: no slug yet, nothing shows; it appears with the slug.
        {
            RunLinkState s = Make(null);
            Check("no slug: not shown", s.Snapshot() is { Show: false, Enabled: false });
            s.Apply(Note(UploadNoteKind.Stored, ts));
            Wait(10);
            Lookup(s, null, [ts]);
            Check("listed but no slug to build from: not Ready", s.Snapshot() is { Show: false, Enabled: false, Url: null });
            s.Apply(new UploadNote(UploadNoteKind.Slug, [], "newbie"));
            Check("slug arrives: shown, still not Ready", s.Snapshot() is { Show: true, Stage: RunLinkStage.Publishing, Enabled: false });
            Wait(10);
            Lookup(s, "newbie", [ts]);
            RunLinkSnapshot late = s.Snapshot();
            Check("late slug: Ready with that slug", late.Stage == RunLinkStage.Ready && late.Url == "https://slay-my-stats.com/u/newbie#detail/1766000000");
        }

        // Stale and foreign notes.
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Stored, ts));
            Wait(10);
            Lookup(s, "bob", [ts]);
            RunLinkSnapshot before = s.Snapshot();
            s.Apply(Note(UploadNoteKind.Retry, ts));
            s.Apply(Note(UploadNoteKind.Stopped, ts));
            s.Apply(Note(UploadNoteKind.Sending, ts));
            s.Apply(Result(0, 0, 1, 0, ts));
            s.Apply(new UploadNote(UploadNoteKind.Slug, [], "someone-else"));
            s.LookupDone("someone-else", []);
            Check("stale notes after Ready change nothing", s.Snapshot() == before && before.Stage == RunLinkStage.Ready);
        }
        {
            RunLinkState s = Make();
            RunLinkSnapshot before = s.Snapshot();
            foreach (UploadNoteKind kind in Enum.GetValues<UploadNoteKind>().Where(k => k != UploadNoteKind.Slug))
                s.Apply(Note(kind, other));
            Check("notes about another run change nothing", s.Snapshot() == before);
            s.Apply(Note(UploadNoteKind.Stored, ts));
            s.Apply(Note(UploadNoteKind.Retry, ts));
            Check("a retry note after the run was stored is stale", s.Snapshot().Stage == RunLinkStage.Publishing);
        }
        // A stopped upload: unavailable unless the list has the run (a duplicate from an earlier upload).
        {
            RunLinkState s = Make();
            s.Apply(Note(UploadNoteKind.Sending, ts));
            s.Apply(Note(UploadNoteKind.Stopped, ts));
            Check("stopped: Run unavailable", s.Snapshot().Stage == RunLinkStage.Unavailable);
            Check("stopped: one look at the site at once", Lookup(s, "bob", [ts]));
            Check("stopped but already listed: Ready", s.Snapshot().Stage == RunLinkStage.Ready);
        }

        // The address comes from the tuple that was verified, not from a slug learned afterwards.
        {
            RunLinkState s = Make("old-name");
            s.Apply(Note(UploadNoteKind.Stored, ts));
            Wait(10);
            Lookup(s, "bob", [ts]);
            s.Apply(new UploadNote(UploadNoteKind.Slug, [], "renamed"));
            RunLinkSnapshot ready = s.Snapshot();
            Check("url: from the verified slug, run and profile", ready.Url == "https://slay-my-stats.com/u/bob#detail/1766000000"
                && ready.Slug == "bob" && ready.Start == ts && ready.Profile == "profile1");
            Check("url: later slug changes can't move it", ready.Url != null && !ready.Url.Contains("renamed") && !ready.Url.Contains("old-name"));
        }

        // Two threads at once (notes and lookups) leave a sane, final state.
        {
            RunLinkState s = Make();
            Parallel.For(0, 200, i =>
            {
                if (i % 3 == 0) s.Apply(Note(UploadNoteKind.Retry, ts));
                else if (i % 3 == 1) s.Apply(Note(UploadNoteKind.Stored, ts));
                else s.Snapshot();
            });
            Wait(10);
            Lookup(s, "bob", [ts]);
            Parallel.For(0, 100, _ => s.Apply(Note(UploadNoteKind.Retry, ts)));
            Check("concurrent notes: Ready sticks", s.Snapshot().Stage == RunLinkStage.Ready);
        }

        // The uploader's result file becomes a note with the batch's counts.
        {
            UploadNote? n = UploadResult.Note("""{"status":"done","added":1,"duplicates":2,"rejected":3,"held":4}""", [ts, other]);
            Check("result note: counts", n is { Kind: UploadNoteKind.Result, Added: 1, Duplicates: 2, Rejected: 3, Held: 4, Failed: false } && n.Starts.Count == 2);
            Check("result note: a failed status is the whole batch", UploadResult.Note("""{"status":"error","code":"x"}""", [ts]) is { Failed: true });
            Check("result note: unreadable is none", UploadResult.Note("not json", [ts]) == null && UploadResult.Note(null, [ts]) == null
                && UploadResult.Note("""{"status":"done"}""", [ts]) == null);
        }
        return ok;
    }
}
