using MegaCrit.Sts2.Core.Modding;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>The mod's storage as the game gives it: <c>ModStorage.For(id)</c>, the per-mod data folder, plus
/// <c>ReadModFolderText</c> for the files the mod shipped with. Every call here answers false or null instead of
/// throwing when the game refuses, as ModStorage does. Not linked into the probe (it needs the game's assembly);
/// see <see cref="ModFiles"/> for how the rest of the mod reaches it.</summary>
internal sealed class GameStore(ModStorage storage) : IModStore
{
    public static GameStore Open(string modId) => new(ModStorage.For(modId));

    public byte[]? ReadBytes(string name) => storage.Exists(name) ? storage.ReadBytes(name) : null;
    public bool WriteBytes(string name, byte[] bytes) => storage.WriteBytes(name, bytes);
    public bool AppendBytes(string name, byte[] bytes) => storage.AppendBytes(name, bytes);
    public bool Exists(string name) => storage.Exists(name);
    public bool FolderExists(string name) => storage.FolderExists(name);
    public bool CreateFolder(string name) => storage.CreateFolder(name);
    public bool Delete(string name) => storage.Delete(name);
    public bool Move(string from, string to) => storage.Move(from, to);
    public IReadOnlyList<string> List(string folder) => folder.Length == 0 ? storage.List() : storage.List(folder);
    public byte[]? ReadShippedBytes(string name) => storage.ModFolderFileExists(name) ? storage.ReadModFolderBytes(name) : null;
    public bool ShippedExists(string name) => storage.ModFolderFileExists(name);
    public string? ReadShippedText(string name) => storage.ModFolderFileExists(name) ? storage.ReadModFolderText(name) : null;
}
