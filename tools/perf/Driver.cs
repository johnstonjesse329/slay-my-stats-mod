using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Timeline;
using MegaCrit.Sts2.Core.Unlocks;
using Steamworks;

namespace SmsPerf;

/// <summary>
/// Drives the headless game through the screens and measures each as a window of frames. A window that is not
/// reached, or whose state is not the one it claims to measure, is recorded as a problem; the run goes on.
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class Driver
{
    private const int Settle = 30, WindowFrames = 240;
    private static string _root = "", _pass = "count", _scenario = "main_a";
    private static SceneTree _tree = null!;
    private static Assembly _mod = null!;
    private static bool _started;
    private static readonly JsonObject Result = new()
        { ["windows"] = new JsonArray(), ["problems"] = new JsonArray(), ["not_reached"] = new JsonObject() };

    public static void Initialize()
    {
        _root = System.Environment.GetEnvironmentVariable("SMSPERF_ROOT") ?? "";
        if (_root.Length == 0) return;
        // The staged mod depends on the profiler, so a bad launch stops before its initializer.
        string user = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ProjectSettings.GlobalizePath("user://")));
        if (!Path.IsPathFullyQualified(_root) ||
            !user.Equals(Path.GetFullPath(Path.Combine(_root, "SlayTheSpire2")), StringComparison.OrdinalIgnoreCase))
        {
            GD.PrintErr("SMSPERF ABORT: the user folder is not inside the run folder");
            System.Environment.Exit(3);
        }
        _pass = System.Environment.GetEnvironmentVariable("SMSPERF_PASS") ?? "count";
        _scenario = System.Environment.GetEnvironmentVariable("SMSPERF_SCENARIO") ?? "main_a";
        new Harmony("SmsPerf").Patch(AccessTools.Method(typeof(SteamUser), nameof(SteamUser.GetSteamID)),
            prefix: new HarmonyMethod(typeof(Driver), nameof(NoSteamId)));
        _tree = (SceneTree)Engine.GetMainLoop();
        _tree.ProcessFrame += Start;
    }

    // Offline there is no Steam; the mod names its checkpoint folder after the Steam id. 0 is nobody.
    private static bool NoSteamId(ref CSteamID __result)
    {
        __result = new CSteamID(0);
        return false;
    }

    private static async void Start()
    {
        if (_started) return;
        _started = true;
        _tree.ProcessFrame -= Start;
        try { await Run(); }
        catch (Exception e) { Problem($"driver stopped: {e}"); }
        Save();
        GD.Print("SMSPERF done");
        _tree.Quit();
    }

    private static void Problem(string what)
    {
        GD.Print("SMSPERF problem: " + what);
        Result["problems"]!.AsArray().Add(what);
    }

    private static void Save() => System.IO.File.WriteAllText(Path.Combine(_root, "result.json"), Result.ToJsonString(new() { WriteIndented = true }));

    private static async Task Frames(int n)
    {
        for (int i = 0; i < n; i++) await _tree.ToSignal(_tree, SceneTree.SignalName.ProcessFrame);
    }

    private static async Task<bool> Until(Func<bool> done, double seconds = 40)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            try { if (done()) return true; }
            catch (Exception) { }
            await Frames(1);
        }
        return false;
    }

    // ---- setup

    private static Action? _canary;

    /// <summary>The mod's launch warm-up runs the advice code on its own thread. It has to be over before counting
    /// starts, or what is counted and which lookups are already kept depends on how fast it was.</summary>
    private static void AwaitWarmup()
    {
        Type? warmup = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "SlayMyStats")
            ?.GetType("SlayMyStats.SlayMyStatsCode.Warmup");
        if (warmup == null) return;
        if (warmup.GetField("Skipped", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(null) is true) return;
        if (warmup.GetField("Launched", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(null) is not Thread thread)
            throw new InvalidOperationException("the mod's warm-up thread was not found");
        if (!thread.Join(TimeSpan.FromSeconds(60))) throw new InvalidOperationException("the mod's warm-up did not finish");
    }

    private static void Instrument()
    {
        _mod = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "SlayMyStats");
        Type[] types = _mod.GetTypes();
        var harmony = new Harmony("SmsPerf");

        // Step 0 (a): every patch class of the mod put at least one patch on the game.
        HashSet<Type> owners = Harmony.GetAllPatchedMethods().SelectMany(m => Harmony.GetPatchInfo(m) is var i
            ? i.Prefixes.Concat(i.Postfixes).Concat(i.Finalizers).Concat(i.Transpilers) : [])
            .Where(p => p.owner == "SlayMyStats").Select(p => p.PatchMethod.DeclaringType!).ToHashSet();
        List<Type> classes = types.Where(t => t.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0).ToList();
        Result["patch_classes"] = classes.Count;
        Result["patch_classes_applied"] = classes.Count(owners.Contains);
        foreach (Type t in classes.Where(t => !owners.Contains(t))) Problem($"patch class did not apply: {t.FullName}");

        Profiler.NameAll(types);
        Result["inventory"] = Profiler.Inventory(_mod, types);
        Canary.ModExists = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>),
            AccessTools.Method(_mod.GetType("SlayMyStats.SlayMyStatsCode.ModFiles", true), "Exists"));
        // One row read through the mod's own parser; a build without it leaves the parse counter at zero, which fails the run.
        Type synergy = _mod.GetType("SlayMyStats.SlayMyStatsCode.Synergy", true)!;
        MethodInfo? parse = AccessTools.DeclaredMethod(synergy, "Parse");
        if (parse != null)
        {
            object item = Activator.CreateInstance(parse.GetParameters()[1].ParameterType, "CARD.SMSPERF", "SMSPERF", false, false, null)!;
            object[] row = [new JsonObject(), item];
            Canary.ModParse = () => parse.Invoke(null, row);
        }
        // The canary loads this back; a missing path would log a game error.
        ResourceSaver.Save(new Resource(), Canary.ResourcePath);
        Canary.Node = new Node { Name = "SmsPerfCanary" };
        _tree.Root.AddChild(Canary.Node);

        Type[] canary = [typeof(Canary), .. typeof(Canary).GetNestedTypes(BindingFlags.NonPublic)];
        var mine = Profiler.AllMethods(canary.Where(t => !t.Name.Contains("Row"))).ToList();
        if (_pass == "count")
        {
            Profiler.Patch(harmony, Profiler.AllMethods(types).Concat(mine));
            Profiler.PatchCounters(harmony, _mod);
        }
        else
        {
            string path = Path.Combine(_root, "entries.txt");
            var entries = System.IO.File.Exists(path)
                ? System.IO.File.ReadAllLines(path).ToHashSet()
                : Result["inventory"]!.AsObject().Select(p => p.Key).ToHashSet();
            Profiler.Patch(harmony, Profiler.AllMethods(types).Where(m => entries.Contains(Profiler.Name(m))).Concat(
                mine.Where(m => m.Name is "Empty" or "Tick")));
        }
        Result["methods_patched"] = Profiler.Count;
        Result["counters_patched"] = Profiler.Counted.DeepClone();
        Result["patch_failures"] = new JsonArray(Profiler.PatchFailures.Select(x => (JsonNode?)x).ToArray());
        Result["skipped"] = new JsonArray(Profiler.Skipped.Select(x => (JsonNode?)x).ToArray());
        Result["jit"] = new JsonObject
        {
            ["DOTNET_JitMinOpts"] = System.Environment.GetEnvironmentVariable("DOTNET_JitMinOpts"),
            ["DOTNET_TieredCompilation"] = System.Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
            ["DOTNET_ReadyToRun"] = System.Environment.GetEnvironmentVariable("DOTNET_ReadyToRun"),
        };
    }

    private static async Task SelfTest()
    {
        _canary = _pass == "count" ? () => Canary.Tick() : () => Canary.Empty();
        void Tick()
        {
            _canary!();
            Canary.Empty();
        }
        await Frames(Settle);
        Transition("before:selftest");
        for (int i = 0; i < WindowFrames; i++)
        {
            Tick();
            Profiler.EndFrame();
            await Frames(1);
        }
        Task deferred = _pass == "count" ? Canary.Deferred() : Task.CompletedTask;
        await Until(() => deferred.IsCompleted, 5);
        var (entries, called) = Profiler.Snapshot();
        Result["canary"] = new JsonObject { ["frames"] = WindowFrames, ["entries"] = entries, ["called"] = called,
            ["per_body"] = new JsonObject(Canary.PerBody.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))), ["shapes"] = Canary.Shapes };
        // What the mod itself did while the self-test ran is budgeted like any other time between windows.
        JsonArray mods = new(entries.Where(e => !Own((string)e!["entry"]!)).Select(e => e!.DeepClone()).ToArray());
        JsonObject ran = [];
        foreach (var (name, n) in called)
            if (!Own(name)) ran[name] = n!.DeepClone();
        Between("selftest", mods, ran);
        Profiler.Clear();
    }

    private static bool Own(string name) => name.StartsWith("SmsPerf.", StringComparison.Ordinal);

    // ---- windows

    /// <summary>Everything done since the last window (screen-open patches, clicks, settle frames) is a named
    /// transition window of its own, budgeted by totals.</summary>
    private static void Transition(string name)
    {
        var (entries, called) = Profiler.Snapshot();
        Profiler.Clear();
        Between(name, entries, called);
    }

    private static void Between(string name, JsonArray entries, JsonObject called)
    {
        if (called.Count == 0 && entries.Count == 0) return;
        Result["windows"]!.AsArray().Add(new JsonObject
            { ["name"] = "transition:" + name, ["transition"] = true, ["frames"] = 0, ["entries"] = entries, ["called"] = called });
    }

    private static async Task Window(string name, int frames = WindowFrames, Func<JsonObject, string?>? state = null, Func<Task>? during = null)
    {
        await Frames(Settle);
        Transition("before:" + name);
        Task? action = during?.Invoke();
        // A window with an action runs on until the action is done, so every frame of it is counted.
        int elapsedFrames = 0;
        while (elapsedFrames < frames || action is { IsCompleted: false })
        {
            await Frames(1);
            Profiler.EndFrame();
            elapsedFrames++;
        }
        if (action != null) await action;
        var (entries, called) = Profiler.Snapshot();
        // Cleared at once, so whatever follows the window lands in the next transition.
        Profiler.Clear();
        JsonObject window = new() { ["name"] = name, ["frames"] = elapsedFrames, ["entries"] = entries, ["called"] = called };
        Result["windows"]!.AsArray().Add(window);
        if (state?.Invoke(window) is { } wrong) Problem($"window {name}: {wrong}");
        GD.Print($"SMSPERF window {name} ({entries.Count} entry points)");
        Save();
    }

    private static long Calls(JsonObject window, string contains) =>
        window["called"]!.AsObject().Where(p => p.Key.Contains(contains)).Sum(p => (long)p.Value!);

    // In the cost pass only entry points are patched, so a called name is an entry there too.
    private static Func<JsonObject, string?> Needs(int min, string method) => w =>
        Calls(w, method) >= min ? null : $"{method} ran {Calls(w, method)} times, expected at least {min}";

    private static object? Static(string type, string field) =>
        AccessTools.Field(_mod.GetType("SlayMyStats.SlayMyStatsCode." + type, true), field).GetValue(null);

    private static Control? Button => Static("AdviceButton", "_button") as Control;
    private static bool Offered => Button is { } b && GodotObject.IsInstanceValid(b) && b.Visible;
    private static string? Words => Static("AdviceButton", "_words") as string;

    private static bool _pointerIn;

    private static void Mouse(Vector2 at, bool? pressed = null)
    {
        Window view = _tree.Root;
        if (!_pointerIn)
        {
            _pointerIn = true;
            view.Notification((int)Node.NotificationWMMouseEnter);
        }
        view.PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at }, true);
        if (pressed is { } down)
            view.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = down, Position = at, GlobalPosition = at,
                ButtonMask = down ? MouseButtonMask.Left : 0 }, true);
    }

    private static Vector2 Centre(Control c) => c.GetGlobalTransformWithCanvas() * (c.Size / 2f);

    private static async Task<bool> Click(Control c)
    {
        Mouse(Centre(c));
        await Frames(5);
        Control? over = c.GetViewport().GuiGetHoveredControl();
        if (over == null || (over != c && !c.IsAncestorOf(over)))
        {
            GD.Print($"SMSPERF click missed {c.Name}: aimed at {Centre(c)}, over {over?.Name ?? "nothing"}, window {_tree.Root.Size}, "
                + $"view {c.GetViewport().GetVisibleRect()}, control {c.GetGlobalRect()}");
            return false;
        }
        Mouse(Centre(c), true);
        await Frames(3);
        Mouse(Centre(c), false);
        await Frames(10);
        return true;
    }

    /// <summary>A suggestion screen: measured with the suggestion off, turned on with a click on the top bar's
    /// question mark, measured again, and turned off.</summary>
    private static async Task Suggestion(string screen, string screenType, Func<JsonObject, string?>? on = null)
    {
        // The window says it measures this screen's suggestion, so the button must be offering for this screen.
        string Active()
        {
            if (Static("AdviceButton", "_active") is not { } active) return "none";
            return active.GetType().GetProperties().First(x => x.PropertyType == typeof(Node)).GetValue(active)!.GetType().Name;
        }
        if (!await Until(() => Offered, 10))
        {
            await Window(screen + "_off");
            Missing(screen + "_on", "the top bar button was not offered on this screen");
            return;
        }
        await Window(screen + "_off", state: _ => Offered && Words == null && Active().Contains(screenType) ? null
            : $"expected the button offered for {screenType} with the suggestion off; active is {Active()}");
        if (!await Click(Button!) || Words == null)
        {
            Problem($"window {screen}_on: clicking the top bar button did not turn the suggestion on");
            return;
        }
        Mouse(new Vector2(5, 700));
        await Window(screen + "_on", state: w => Words == null || !Active().Contains(screenType) ? $"suggestion went off (active is {Active()})" : on?.Invoke(w));
        await Click(Button!);
        Mouse(new Vector2(5, 700));
        await Frames(Settle);
        Transition("toggle_off:" + screen);
    }

    private static void Missing(string window, string why) => Result["not_reached"]![window] = why;

    /// <summary>Hover a control: the pointer is moved on and off it through the viewport, several times.</summary>
    private static async Task Hover(string name, Control? target, Func<JsonObject, string?>? state = null)
    {
        if (target == null) { Problem($"window {name}: nothing to hover"); return; }
        int entered = 0;
        void Count() => entered++;
        target.MouseEntered += Count;
        await Window(name, 120, w => entered == 0 ? "the pointer never reached the control" : state?.Invoke(w), async () =>
        {
            for (int i = 0; i < 4; i++)
            {
                Mouse(Centre(target));
                await Frames(15);
                Mouse(new Vector2(5, 700));
                await Frames(10);
            }
        });
        if (GodotObject.IsInstanceValid(target)) target.MouseEntered -= Count;
    }

    private static IEnumerable<T> All<T>(Node node) where T : Node
    {
        if (node is T t) yield return t;
        foreach (Node child in node.GetChildren())
            foreach (T found in All<T>(child))
                yield return found;
    }

    private static T? Shown<T>() where T : Node => All<T>(_tree.Root).FirstOrDefault(n => n is not CanvasItem c || c.IsVisibleInTree());

    private static DevConsole? _console;

    private static async Task Command(string line)
    {
        CmdResult result = (_console ??= new DevConsole(true)).ProcessCommand(line);
        if (!result.success) Problem($"console command '{line}' failed: {result.msg}");
        if (result.task != null) await Until(() => result.task.IsCompleted);
        await Frames(30);
    }

    private static IRunState State => RunManager.Instance.DebugOnlyGetState()!;

    private static async Task StartRun()
    {
        SaveManager.Instance.SetFtuesEnabled(false);
        SaveManager.Instance.ObtainEpochOverride(EpochModel.GetId<MegaCrit.Sts2.Core.Timeline.Epochs.NeowEpoch>(), MegaCrit.Sts2.Core.Saves.EpochState.Revealed);
        Player player = Player.CreateForNewRun<Ironclad>(new UnlockState(SaveManager.Instance.Progress), 1uL);
        _ = NGame.Instance!.StartNewSingleplayerRun(player, shouldSave: true, ActModel.GetDefaultList(), [], "PERFSEED1",
            MegaCrit.Sts2.Core.Runs.GameMode.Standard, isCustomGame: false);
        if (!await Until(() => State.CurrentRoom != null && NRun.Instance != null)) throw new InvalidOperationException("the run did not start");
        await Frames(120);
    }

    private static async Task OpenMap()
    {
        NMapScreen map = NMapScreen.Instance!;
        map.SetTravelEnabled(true);
        map.Open(false);
        if (!await Until(() => map.IsVisibleInTree(), 10)) Problem("the map did not open");
        await Frames(90);
    }

    private static Task Map(string suffix = "") => MapWindows("map" + suffix);

    /// <summary>The map again with the player nearly dead, so the hints tint elites as well as path dots.</summary>
    private static async Task MapLowHealth()
    {
        var creature = State.Players[0].Creature;
        int health = creature.CurrentHp;
        creature.SetCurrentHpInternal(5);
        await MapWindows("map_lowhp", needElites: true);
        creature.SetCurrentHpInternal(health);
    }

    /// <summary>
    /// The mark on the cost of a relic the bot picked. The profiler runs with the bot off, so the mod's own marker is
    /// handed a made-up pick of the shop's first relic; what is measured is what it then does every frame.
    /// </summary>
    private static async Task ShopItem()
    {
        Type outer = _mod.GetType("SlayMyStats.SlayMyStatsCode.ShopAdvicePatch", true)!;
        Type mark = outer.GetNestedType("ItemMark", BindingFlags.NonPublic)!;
        Type advice = _mod.GetType("SlayMyStats.SlayMyStatsCode.CardAdvicePatch", true)!;
        Type judged = advice.GetNestedType("Judged", BindingFlags.NonPublic)!, pick = advice.GetNestedType("BotCardPick", BindingFlags.NonPublic)!;
        var inventory = RunManager.Instance.MerchantSynchronizer.GetLocalInventory();
        int slot = inventory.AllEntries.ToList().FindIndex(e => e.GetType().Name == "MerchantRelicEntry");
        if (slot < 0 || NMerchantRoom.Instance?.Inventory is not { } screen) { Problem("window shop_item: no relic on the shelf"); return; }
        object Make(Type type, Func<ParameterInfo, object?> value)
        {
            ConstructorInfo c = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .OrderByDescending(x => x.GetParameters().Length).First();
            return c.Invoke(c.GetParameters().Select(value).ToArray());
        }
        object? Default(Type t) => t.IsValueType ? Activator.CreateInstance(t) : null;
        object bot = Make(pick, p => p.Name switch
        {
            "Action" => Make(p.ParameterType, q => q.Name == "Slot" ? slot : q.Name == "Kind" ? "shop_entry" : "RELIC"),
            "Item" => "a relic",
            _ => Default(p.ParameterType),
        });
        object verdict = Make(judged, p => p.Name == "Bot" ? bot : Default(p.ParameterType));
        object marker = Make(mark, p => p.ParameterType == typeof(MegaCrit.Sts2.Core.Entities.Merchant.MerchantInventory) ? inventory : screen);
        MethodInfo paint = AccessTools.Method(mark, "Paint");
        paint.Invoke(marker, [verdict]);
        await Window("shop_item", state: w => Needs(WindowFrames, "ItemMark.Hold")(w));
        paint.Invoke(marker, [null]);
    }

    private static async Task MapWindows(string name, bool needElites = false)
    {
        await OpenMap();
        await Suggestion(name, "NMapScreen", w => Needs(WindowFrames, "Offer.Hold")(w) ?? (needElites
            ? Held("tinted") > 0 ? null : "no elite was tinted"
            : Held("tinted", "single", "shared") > 0 ? null : "no tinted points or path dots"));
        NMapScreen.Instance!.Close(false);
        await Frames(30);
    }

    /// <summary>How many nodes and dots the active map provider holds, read from its closure.</summary>
    private static int Held(params string[] lists)
    {
        if (Static("AdviceButton", "_active") is not { } active) return 0;
        var off = (Delegate)AccessTools.Property(active.GetType(), "Off").GetValue(active)!;
        int n = 0;
        foreach (FieldInfo f in off.Target!.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            if (lists.Contains(f.Name) && f.GetValue(off.Target) is ICollection c) n += c.Count;
        return n;
    }

    private static async Task Shop(string suffix = "")
    {
        await Command("room Shop");
        await Command("gold 999");
        if (!await Until(() => NMerchantRoom.Instance?.Inventory != null, 15)) { Problem("window shop: no merchant room"); return; }
        await Frames(60);
        NMerchantRoom.Instance!.OpenInventory();
        await Frames(90);
        await Suggestion("shop" + suffix, "NMerchantInventory", w => Needs(WindowFrames, "RemovalMark.Hold")(w));
    }

    /// <summary>A card and then a relic bought through the call the shop's slots make, so the mod's purchase hooks
    /// run. It changes the deck, relics and gold, so it comes after every other window of its launch.</summary>
    private static async Task ShopBuy()
    {
        var sync = RunManager.Instance.MerchantSynchronizer;
        var inventory = sync.GetLocalInventory();
        async Task Buy(string what, Func<MerchantEntry?> pick)
        {
            MerchantEntry? entry = pick();
            if (entry == null || !await sync.PurchaseLocalEntry(entry)) Problem($"window shop_buy: the {what} was not bought");
            await Frames(60);
        }
        await Window("shop_buy", state: Needs(2, "ShopBuyingPatch.Prefix"), during: async () =>
        {
            await Buy("card", () => inventory.CardEntries.FirstOrDefault(e => e.IsStocked && e.EnoughGold));
            // A relic that does something on pickup may open a screen nothing here answers.
            await Buy("relic", () => inventory.RelicEntries.FirstOrDefault(e => e.IsStocked && e.EnoughGold
                && e.Model!.GetType().GetMethod(nameof(RelicModel.AfterObtained))!.DeclaringType == typeof(RelicModel)));
        });
    }

    private static async Task CardReward(string suffix = "")
    {
        await Command("room Monster");
        if (!await Until(() => CombatManager.Instance.IsInProgress)) { Problem("window combat_idle: no combat"); return; }
        await Frames(180);
        await Window("combat_idle" + suffix);
        if (suffix.Length == 0)
        {
            await Hover("hover_relic", Shown<NRelicInventoryHolder>(), Needs(1, "CardTipPatch.Prefix"));
            // Something for the combat hooks to see: cards drawn and played, a potion, energy, block and damage.
            await Window("combat_actions", 600, during: async () =>
            {
                foreach (string c in new[] { "block 5", "draw 2", "energy 3", "potion FIRE_POTION", "drink 0 1",
                             "card STRIKE_IRONCLAD Hand", "play STRIKE_IRONCLAD 1", "heal 1", "damage 1" })
                    await Command(c);
            });
        }
        await Command("win");
        if (!await Until(() => Shown<NRewardsScreen>() != null)) { Problem("window card_reward: no rewards screen"); return; }
        await Frames(120);
        await Window("rewards" + suffix);
        NRewardButton? card = All<NRewardButton>(_tree.Root).FirstOrDefault(b => b.Reward is CardReward);
        if (card == null || !await Click(card) || !await Until(() => Shown<NCardRewardSelectionScreen>() != null, 10))
        {
            Problem("window card_reward: the card reward did not open");
            return;
        }
        await Frames(90);
        await Suggestion("card_reward" + suffix, "NCardRewardSelectionScreen");
        if (suffix.Length == 0)
            await Hover("hover_card", All<NCardHolder>(Shown<NCardRewardSelectionScreen>()!).FirstOrDefault()?.Hitbox, Needs(1, "CardTipPatch.Prefix"));
        if (Shown<NCardRewardSelectionScreen>() is { } screen) NOverlayStack.Instance!.Remove(screen);
        if (Shown<NRewardsScreen>() is { } rewards) NOverlayStack.Instance!.Remove(rewards);
        await Frames(30);
    }

    private static async Task RunPanel(string suffix = "")
    {
        var mark = All<Control>(_tree.Root).FirstOrDefault(c => c.Name == "SlayMyStatsStrength" && c.IsVisibleInTree());
        if (mark == null) { Problem("window run_panel: no run rating mark in the top bar"); return; }
        if (suffix.Length == 0) await Hover("hover_mark", mark);
        bool clicked = false;
        await Window("run_panel_open" + suffix, 90, during: async () => clicked = await Click(mark));
        if (!clicked || NCapstoneContainer.Instance?.CurrentCapstoneScreen?.GetType().Name != "RunPanelScreen")
        {
            Problem("window run_panel: the panel did not open");
            return;
        }
        await Window("run_panel" + suffix);
        NCapstoneContainer.Instance.Close();
        await Frames(30);
    }

    private static async Task Ancient()
    {
        await Frames(120);
        if (State.CurrentRoom?.GetType().Name != "EventRoom") { Problem("window ancient: the run did not start on an Ancient"); return; }
        await Suggestion("ancient", "Layout");
    }

    private static async Task Event()
    {
        await Command("event " + ModelDb.AllEvents.First(e => e is not AncientEventModel).Id.Entry);
        await Frames(120);
        await Suggestion("event", "Layout");
    }

    private static async Task Rest()
    {
        await Command("room RestSite");
        await Frames(120);
        await Window("rest");
    }

    private static async Task Run()
    {
        if (!await Until(() => NGame.Instance?.MainMenu?.IsVisibleInTree() == true, 120)) throw new InvalidOperationException("no main menu");
        await Frames(120);
        AwaitWarmup();
        Instrument();
        await SelfTest();
        // The main screens are split over two launches so each stays well inside the cap (see tools/perf/run.py).
        // Windows that depend on each other stay in one launch, in the same order.
        if (_scenario == "main_a") await Window("menu");
        await StartRun();
        if (_scenario == "main_a")
        {
            await Ancient();
            await Shop();
            await ShopItem();
            await RunPanel();
            await ShopBuy();
        }
        else if (_scenario == "main_b")
        {
            // This launch measures nothing on the Ancient; what the run's start did keeps the name it is budgeted under.
            await Frames(120 + Settle);
            Transition("before:ancient_off");
            await CardReward();
            // The maps need a room that is not the Ancient: on it, the suggestion stays the Ancient's.
            await Map();
            await MapLowHealth();
            await Rest();
            await Event();
            await Command("room Treasure");
            await Frames(120);
            await Window("treasure");
            await Window("run_end", 300, during: () => Command("die"));
        }
        else
        {
            foreach (string id in new[] { "STRIKE_IRONCLAD", "DEFEND_IRONCLAD" })
                for (int i = 0; i < 35; i++) await Command($"card {id} Deck");
            foreach (RelicModel relic in ModelDb.AllRelics.Take(25)) await Command($"relic add {relic.Id.Entry}");
            await Command("act 3");
            await Frames(120);
            Result["growth"] = new JsonObject { ["deck"] = State.Players[0].Deck.Cards.Count, ["relics"] = State.Players[0].Relics.Count,
                ["act"] = State.CurrentActIndex + 1 };
            await CardReward("_big");
            await Map("_big");
            await Shop("_big");
            await RunPanel("_big");
        }
        await Frames(Settle);
        Transition("end");
        // Everything the mod ran since it was instrumented; one that is in no window's calls fails the check.
        Result["called_ever"] = Profiler.CalledEver();
    }
}
