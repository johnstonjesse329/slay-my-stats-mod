using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test of the run-end screen's link (<see cref="RunLink"/>): the text, the address (slug and run start, https,
/// never a Steam ID), when the line shows, and where the slug is read from. Needs no game, Steam or network.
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
        Check("text is exact", RunLink.Text == "See this run on slay-my-stats.com");
        string? url = RunLink.Url("splitswigs", 1766000000);
        Check("url: slug and start", url == "https://slay-my-stats.com/u/splitswigs#detail/1766000000");
        Check("url: https", url != null && url.StartsWith("https://"));
        Check("url: slug with suffix", RunLink.Url("bob-2", 5) == "https://slay-my-stats.com/u/bob-2#detail/5");
        Check("url: no steam id", url != null && !url.Contains(steamId) && !url.Contains("7656119"));
        foreach (string? bad in new[] { null, "", "Bob", "a/b", "a b", "a#b", "a?b", "-x", "x-", "../x", "javascript:x", new string('a', 65) })
            Check($"url: refuses slug '{bad}'", RunLink.Url(bad, 5) == null);
        Check("url: refuses no start", RunLink.Url("bob", 0) == null);

        Check("show: uploads on + slug", RunLink.ShouldShow(true, "bob"));
        Check("hide: uploads off", !RunLink.ShouldShow(false, "bob"));
        Check("hide: no slug", !RunLink.ShouldShow(true, null));
        Check("hide: off and no slug", !RunLink.ShouldShow(false, null));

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

        Console.WriteLine(ok ? "PASS" : "FAIL");
        return ok ? 0 : 1;
    }
}
