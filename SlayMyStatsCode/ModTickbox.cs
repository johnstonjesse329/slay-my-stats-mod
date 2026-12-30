using System.Text.Json.Nodes;
using Godot;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>The game's settings tickbox, bound to one true/false key of the player's config.json.</summary>
public partial class ModTickbox : NSettingsTickbox
{
    private string _path = "";
    private string _key = "";
    // config.json as read for this settings screen, shared by its tickboxes; let go once shown.
    private JsonObject? _built;

    public static ModTickbox Create(PackedScene scene, string path, string key, JsonObject? config)
    {
        ModTickbox box = new()
        {
            Name = "SettingsTickbox",
            _path = path,
            _key = key,
            _built = config,
            CustomMinimumSize = new Vector2(320, 64),
            SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            FocusMode = FocusModeEnum.All,
            MouseFilter = MouseFilterEnum.Pass,
        };
        // The scene's root carries no script of its own, so its parts move under ours.
        Node parts = scene.Instantiate();
        foreach (Node part in parts.GetChildren())
        {
            part.Owner = null;
            parts.RemoveChild(part);
            box.AddChild(part);
            part.Owner = box;
        }
        parts.Free();
        return box;
    }

    /// <summary>config.json for the settings screen: once when it is built or opened, shared by all its tickboxes.</summary>
    public static JsonObject? ReadForScreen(string path) => ConfigEditor.Read(path);

    public override void _Ready()
    {
        ConnectSignals();
        Show(_built);
        _built = null;
    }

    /// <summary>Tick as the file says: an absent key is on, and a file that can't be read (null) is off.</summary>
    public void Show(JsonObject? config)
    {
        IsTicked = config != null && !(config[_key] is { } node && node.ToJsonString() == "false");
    }

    protected override void OnTick() => Save(true);

    protected override void OnUntick() => Save(false);

    private void Save(bool value)
    {
        if (ConfigEditor.SetFlag(_path, _key, value))
        {
            MainFile.Logger.Info($"Settings: {_key} = {(value ? "true" : "false")}");
            LiveRun.ChangedSettings();
            return;
        }
        MainFile.Logger.Error($"Settings: couldn't write {_key} to {_path}");
        // The box goes back to what the file says, after the game's own toggle has finished.
        Callable.From(() => Show(ConfigEditor.Read(_path))).CallDeferred();
    }
}
