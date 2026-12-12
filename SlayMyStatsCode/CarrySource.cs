using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Migrations;
using MegaCrit.Sts2.Core.Saves.Validation;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Reads the standard (unmodded) profile's progress file the way the game itself would, without letting the game touch
/// the file: the text is handed to a private <see cref="MigrationManager"/> whose store is a single in-memory file, so
/// the game's migrations (and its habit of renaming a file it can't read, or writing a repaired copy beside it) can only
/// ever act on memory. The result goes through <see cref="ProgressState.FromSerializable"/> and back, the same cleaning
/// the game gives its own load (duplicates dropped, values clamped, unknown ids kept). Game-only: the probe can't run the
/// game's migrations (they need Godot), so it tests <see cref="CarryMerge"/> on objects built from JSON instead.
/// </summary>
internal static class CarrySource
{
    /// <summary>The standard profile's progress as a save object, or null and why it was skipped.</summary>
    public static (SerializableProgress? Progress, string? Skip, string Note) Read(string path)
    {
        string text = File.ReadAllText(path);
        byte[] before = File.ReadAllBytes(path);
        var store = new OneFileStore("progress.save", text);
        var manager = new MigrationManager(store);
        int latest = manager.GetLatestVersion<SerializableProgress>();

        int? fileVersion = null;
        try { fileVersion = JsonNode.Parse(text)?["schema_version"]?.GetValue<int>(); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { /* the game's load reports it */ }
        if (fileVersion > latest) return (null, $"its schema version {fileVersion} is newer than the {latest} this game version supports", $"schema {fileVersion}");

        ReadSaveResult<SerializableProgress> result = manager.LoadSave<SerializableProgress>("progress.save");
        string note = $"schema {fileVersion?.ToString() ?? "unreadable"} -> {result.SaveData?.SchemaVersion.ToString() ?? "none"}, game status {result.Status}";
        if (store.Touched.Count > 0) note += $", the game tried to change {string.Join("/", store.Touched)} (kept in memory)";
        if (CarryLoad.SkipReason(result.Status, result.SaveData != null, result.ErrorMessage) is { } reason) return (null, reason, note);

        var ctx = new DeserializationContext();
        SerializableProgress cleaned = ProgressState.FromSerializable(result.SaveData!, ctx).ToSerializable();
        if (ctx.Errors.Count > 0) note += $", {ctx.Errors.Count} notes from the game's own cleaning";
        // The file must still be exactly what it was: nothing above can write to it, and this proves it.
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(before)) return (null, "the standard progress file changed while it was being read", note);
        return (cleaned, null, note);
    }

    /// <summary>A save store of one file in memory. Every write, rename and delete is recorded and dropped.</summary>
    private sealed class OneFileStore(string name, string content) : ISaveStore
    {
        public List<string> Touched { get; } = [];
        private void Touch(string what) { if (!Touched.Contains(what)) Touched.Add(what); }

        public string? ReadFile(string path) => path == name ? content : null;
        public Task<string?> ReadFileAsync(string path) => Task.FromResult(ReadFile(path));
        public void WriteFile(string path, string text) => Touch("write");
        public void WriteFile(string path, byte[] bytes) => Touch("write");
        public Task WriteFileAsync(string path, string text) { Touch("write"); return Task.CompletedTask; }
        public Task WriteFileAsync(string path, byte[] bytes) { Touch("write"); return Task.CompletedTask; }
        public bool FileExists(string path) => path == name;
        public bool DirectoryExists(string path) => false;
        public void DeleteFile(string path) => Touch("delete");
        public void RenameFile(string sourcePath, string destinationPath) => Touch("rename");
        public string[] GetFilesInDirectory(string directoryPath) => [];
        public string[] GetDirectoriesInDirectory(string directoryPath) => [];
        public void CreateDirectory(string directoryPath) { }
        public void DeleteDirectory(string directoryPath) => Touch("delete");
        public void DeleteTemporaryFiles(string directoryPath) { }
        public DateTimeOffset GetLastModifiedTime(string path) => DateTimeOffset.MinValue;
        public int GetFileSize(string path) => path == name ? content.Length : 0;
        public void SetLastModifiedTime(string path, DateTimeOffset time) { }
        public string GetFullPath(string filename) => filename;
    }
}
