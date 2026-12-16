using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>One out-of-combat card-selection prompt the game raised (a CardSelectCmd.From* call), as the bot's screen needs it, plus what the mod keeps for it.</summary>
public sealed class CapturedSelect
{
    public CardSelectPrompt Prompt { get; } = new();

    /// <summary>The Task the outermost From* call returned (null while that call is still on the stack).</summary>
    public Task? Task { get; set; }

    /// <summary>The overload a wrapper will call next, set by the wrapper's prefix so the inner prefix joins this prompt instead of making a second one.</summary>
    public string? AwaitingInner { get; set; }

    /// <summary>The screen the prompt was shown on, once it is built.</summary>
    public object? Screen { get; set; }

    /// <summary>The help entry's options (card id of each candidate class) and floor, set when the entry is made; they find it again when the prompt ends.</summary>
    public IReadOnlyList<string>? Ids { get; set; }
    public int Floor { get; set; }
}

/// <summary>Harmony's state for one patched From* call: restores the caller's prompt after the call returns.</summary>
public sealed class CardSelectScope
{
    public CapturedSelect Prompt = null!;
    public CapturedSelect? Previous;
    public bool Created;
}

/// <summary>
/// Captures what the game tells <c>CardSelectCmd.From*</c> about an out-of-combat card selection (kind, prefs, the model that asked, the enchantment...), which the
/// screen that shows the cards does not get, so the bot's screen can be built from it (<see cref="BotNetLive.OnCardSelect"/>). The same capture as the bot's own driver:
/// a prefix on each From* overload stores the prompt in an AsyncLocal (the screen's creation, which runs inside that call's state machine, reads it back), a wrapper's
/// prompt is joined by its inner overload, and the source model is read from the call stack by <see cref="CardSelectSource"/>. Reads only; nothing is changed.
/// The "add cards" grid (FromSimpleGridForRewards, the host's SimpleGridRewards prompt: Brain Leech's Share Knowledge, relic and event card choices) is captured the same way, as screen
/// kind "grid" (<see cref="OnGridScreen"/>), and its answer is shown by <see cref="CardGridAdvicePatch"/>. Same source attribution as the bot's own driver (the choice context's model, no stack search).
/// Hand and combat-pile prompts, and any prompt while a fight is on, are not captured (the bot has none there). Never throws into the game.
/// </summary>
[HarmonyPatch]
public static class BotNetCardSelect
{
    private static readonly AsyncLocal<CapturedSelect?> CurrentPrompt = new();

    /// <summary>The prompt of the From* call the current async flow is inside of, or null.</summary>
    public static CapturedSelect? Current => CurrentPrompt.Value;

    /// <summary>How many of the From* overloads were patched; checked once at launch and logged loudly when it is not <see cref="Expected"/>.</summary>
    public static int Patched { get; private set; }

    public const int Expected = 7;

    private static MethodBase Find(string name, params Type[] args) =>
        AccessTools.Method(typeof(CardSelectCmd), name, args) ?? throw new MissingMethodException(typeof(CardSelectCmd).FullName, name);

    /// <summary>The overloads patched, FromDeckGeneric before the removal wrapper that calls it (a callee patched after its caller can be inlined into it and its prefix never runs).</summary>
    public static IEnumerable<MethodBase> TargetMethods()
    {
        Type player = typeof(Player), prefs = typeof(CardSelectorPrefs), cards = typeof(IReadOnlyList<CardModel>);
        List<MethodBase> found = [];
        foreach (Func<MethodBase> get in new Func<MethodBase>[]
        {
            () => Find(nameof(CardSelectCmd.FromDeckGeneric), player, prefs, typeof(Func<CardModel, bool>), typeof(Func<CardModel, int>)),
            () => Find(nameof(CardSelectCmd.FromDeckForRemoval), player, prefs, typeof(Func<CardModel, bool>)),
            () => Find(nameof(CardSelectCmd.FromDeckForUpgrade), player, prefs),
            () => Find(nameof(CardSelectCmd.FromDeckForTransformation), player, prefs, typeof(Func<CardModel, CardTransformation>)),
            () => Find(nameof(CardSelectCmd.FromDeckForEnchantment), cards, typeof(EnchantmentModel), typeof(int), prefs),
            () => Find(nameof(CardSelectCmd.FromChooseACardScreen), typeof(PlayerChoiceContext), cards, player, typeof(bool)),
            () => Find(nameof(CardSelectCmd.FromSimpleGridForRewards), typeof(PlayerChoiceContext), typeof(List<CardCreationResult>), player, prefs),
        })
        {
            try
            {
                found.Add(get());
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Bot picks: a CardSelectCmd overload is missing, its prompts get no bot pick: {e.Message}");
            }
        }
        Patched = found.Count;
        if (found.Count != Expected) MainFile.Logger.Error($"Bot picks: patched {found.Count} of {Expected} CardSelectCmd.From* overloads.");
        return found;
    }

    [HarmonyPrefix]
    public static void Prefix(MethodBase __originalMethod, object[] __args, out CardSelectScope? __state)
    {
        __state = null;
        try
        {
            string name = __originalMethod.Name;
            // The "add cards" grid is its own screen kind ("grid"): it is switched on and counted apart from the deck's card selections.
            if (!BotPicks.Enabled || !BotKinds.IsOn(name == nameof(CardSelectCmd.FromSimpleGridForRewards) ? "grid" : "card_select") || CombatManager.Instance.IsInProgress) return;
            CardSelectScope scope = Enter(name, __args);
            __state = scope;
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't capture a card selection prompt: {e}");
        }
    }

    [HarmonyPostfix]
    public static void Postfix(object __result, CardSelectScope? __state)
    {
        if (__state == null) return;
        try
        {
            CurrentPrompt.Value = __state.Previous;
            if (!__state.Created) return;
            CapturedSelect captured = __state.Prompt;
            captured.Task = __result as Task;
            if (captured.Task is { } task)
                task.ContinueWith(t => Callable.From(() => Finished(captured, t)).CallDeferred(), TaskScheduler.Default);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't follow a card selection prompt: {e}");
        }
    }

    private static CardSelectScope Enter(string name, object[] a)
    {
        CapturedSelect? previous = CurrentPrompt.Value;
        CapturedSelect prompt;
        bool created;
        if (name == nameof(CardSelectCmd.FromDeckGeneric) && previous is { Task: null, AwaitingInner: nameof(CardSelectCmd.FromDeckGeneric) } &&
            ReferenceEquals(previous.Prompt.Player, a[0]))
        {
            prompt = previous;
            prompt.AwaitingInner = null;
            created = false;
        }
        else
        {
            prompt = new CapturedSelect();
            created = true;
        }
        CardSelectPrompt p = prompt.Prompt;
        CardSelectorPrefs? prefs;
        switch (name)
        {
            case nameof(CardSelectCmd.FromChooseACardScreen):
                p.Kind = CardSelectKind.ChooseACard;
                p.Player = (Player)a[2];
                p.CanSkip = (bool)a[3];
                p.RawOptions = (IReadOnlyList<CardModel>)a[1];
                p.SourceModel = CardSelectSource.InferDeckSource(p.Player, ((PlayerChoiceContext?)a[0])?.LastInvolvedModel);
                break;
            case nameof(CardSelectCmd.FromSimpleGridForRewards):
                // As the bot's own driver captures it (SelectionCapture.PreSimpleGridForRewards): the kind, the prefs, the cards as handed over, and the source the choice context names (no stack search).
                p.Kind = CardSelectKind.SimpleGridRewards;
                p.Player = (Player)a[2];
                p.Prefs = (CardSelectorPrefs)a[3];
                p.RawOptions = ((List<CardCreationResult>)a[1]).Select(r => r.Card).ToList();
                p.SourceModel = ((PlayerChoiceContext?)a[0])?.LastInvolvedModel ?? (a[0] switch
                {
                    HookPlayerChoiceContext hook => hook.Source,
                    BranchingPlayerChoiceContext branching => branching.Source,
                    _ => null,
                });
                break;
            case nameof(CardSelectCmd.FromDeckForUpgrade):
                p.Kind = CardSelectKind.DeckUpgrade;
                p.Player = (Player)a[0];
                p.Prefs = (CardSelectorPrefs)a[1];
                p.Pile = PileType.Deck;
                p.SourceModel ??= CardSelectSource.InferDeckSource(p.Player);
                break;
            case nameof(CardSelectCmd.FromDeckForTransformation):
                p.Kind = CardSelectKind.DeckTransform;
                p.Player = (Player)a[0];
                p.Prefs = (CardSelectorPrefs)a[1];
                p.Pile = PileType.Deck;
                p.CardToTransformation = (Func<CardModel, CardTransformation>?)a[2];
                p.SourceModel ??= CardSelectSource.InferDeckSource(p.Player, p.CardToTransformation?.Target as AbstractModel);
                break;
            case nameof(CardSelectCmd.FromDeckForEnchantment):
                // The innermost overload: the chooser is the owner of the cards.
                IReadOnlyList<CardModel> cards = (IReadOnlyList<CardModel>)a[0];
                p.Kind = CardSelectKind.DeckEnchant;
                p.Player = cards.Count > 0 ? cards[0].Owner : null!;
                p.Enchantment = (EnchantmentModel)a[1];
                p.EnchantmentAmount = (int)a[2];
                p.Prefs = (CardSelectorPrefs)a[3];
                p.Pile = PileType.Deck;
                p.RawOptions = cards;
                p.SourceModel ??= CardSelectSource.InferDeckSource(p.Player) ?? p.Enchantment;
                break;
            case nameof(CardSelectCmd.FromDeckForRemoval):
                p.Kind = CardSelectKind.DeckRemoval;
                p.Player = (Player)a[0];
                p.Prefs = (CardSelectorPrefs)a[1];
                p.Pile = PileType.Deck;
                p.SourceModel ??= CardSelectSource.InferDeckSource(p.Player);
                prompt.AwaitingInner = nameof(CardSelectCmd.FromDeckGeneric);
                break;
            case nameof(CardSelectCmd.FromDeckGeneric):
                if (created)
                {
                    p.Kind = CardSelectKind.DeckGeneric;
                    p.Player = (Player)a[0];
                }
                prefs = (CardSelectorPrefs)a[1];
                p.Prefs = prefs;
                p.Pile = PileType.Deck;
                p.SourceModel ??= CardSelectSource.InferDeckSource(p.Player);
                break;
            default:
                throw new InvalidOperationException("unexpected CardSelectCmd overload " + name);
        }
        CardSelectScope scope = new() { Prompt = prompt, Previous = previous, Created = created };
        CurrentPrompt.Value = prompt;
        return scope;
    }

    /// <summary>The prompt's task ended on the game thread: the cards the player took are "taken" in the help log, and the screen's wait for the bot ends.</summary>
    private static void Finished(CapturedSelect prompt, Task task)
    {
        try
        {
            if (prompt.Screen is { } screen) BotPicks.Chosen(screen);
            if (task.Status != TaskStatus.RanToCompletion || prompt.Ids == null) return;
            object? result = task.GetType().GetProperty("Result")?.GetValue(task);
            IEnumerable<CardModel> taken = result switch
            {
                IEnumerable<CardModel> many => many,
                CardModel one => [one],
                _ => [],
            };
            CardSelectAdvicePatch.Taken(prompt, taken.Select(c => c.Id.Category + "." + c.Id.Entry).ToList());
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't note the cards taken from the selection: {e}");
        }
    }

    /// <summary>A card-selection screen was built inside a captured From* call: it gets the candidates the game gave it, and the bot is asked about it.</summary>
    internal static void OnScreen(Control screen, IReadOnlyList<CardModel> cards)
    {
        try
        {
            if (!BotPicks.Enabled || !BotKinds.IsOn("card_select")) return;
            CapturedSelect? prompt = Current;
            if (prompt == null || prompt.Screen != null) return;
            prompt.Screen = screen;
            prompt.Prompt.RawOptions = cards;
            BotNetLive.OnCardSelect(screen, prompt.Prompt);
            CardSelectAdvicePatch.Open(screen, prompt);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't open the card selection screen: {e}");
        }
    }

    /// <summary>The "add cards" grid was built inside a captured FromSimpleGridForRewards call: the bot is asked about it; the grid's own patch (<see cref="CardGridAdvicePatch"/>) shows the answer when the screen is ready.</summary>
    internal static void OnGridScreen(Control screen)
    {
        try
        {
            if (!BotPicks.Enabled || !BotKinds.IsOn("grid")) return;
            CapturedSelect? prompt = Current;
            if (prompt == null || prompt.Prompt.Kind != CardSelectKind.SimpleGridRewards || prompt.Screen != null) return;
            prompt.Screen = screen;
            BotNetLive.OnGrid(screen, prompt.Prompt);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't open the card grid: {e}");
        }
    }
}

[HarmonyPatch(typeof(NSimpleCardSelectScreen), nameof(NSimpleCardSelectScreen.Create), [typeof(IReadOnlyList<CardCreationResult>), typeof(CardSelectorPrefs)])]
public static class BotNetGridScreenPatch
{
    [HarmonyPostfix]
    public static void Postfix(NSimpleCardSelectScreen? __result)
    {
        if (__result != null) BotNetCardSelect.OnGridScreen(__result);
    }
}

// The screens the captured prompts are shown on. Each hook only hands the screen and its candidate cards to BotNetCardSelect.OnScreen.

[HarmonyPatch(typeof(NChooseACardSelectionScreen), nameof(NChooseACardSelectionScreen.ShowScreen))]
public static class BotNetChooseACardScreenPatch
{
    [HarmonyPostfix]
    public static void Postfix(NChooseACardSelectionScreen? __result, IReadOnlyList<CardModel> cards)
    {
        if (__result != null) BotNetCardSelect.OnScreen(__result, cards);
    }
}

[HarmonyPatch(typeof(NDeckUpgradeSelectScreen), nameof(NDeckUpgradeSelectScreen.ShowScreen))]
public static class BotNetUpgradeScreenPatch
{
    [HarmonyPostfix]
    public static void Postfix(NDeckUpgradeSelectScreen? __result, IReadOnlyList<CardModel> cards)
    {
        if (__result != null) BotNetCardSelect.OnScreen(__result, cards);
    }
}

[HarmonyPatch(typeof(NDeckTransformSelectScreen), nameof(NDeckTransformSelectScreen.ShowScreen))]
public static class BotNetTransformScreenPatch
{
    [HarmonyPostfix]
    public static void Postfix(NDeckTransformSelectScreen? __result, IReadOnlyList<CardModel> cards)
    {
        if (__result != null) BotNetCardSelect.OnScreen(__result, cards);
    }
}

[HarmonyPatch(typeof(NDeckEnchantSelectScreen), nameof(NDeckEnchantSelectScreen.ShowScreen))]
public static class BotNetEnchantScreenPatch
{
    [HarmonyPostfix]
    public static void Postfix(NDeckEnchantSelectScreen? __result, IReadOnlyList<CardModel> cards)
    {
        if (__result != null) BotNetCardSelect.OnScreen(__result, cards);
    }
}

[HarmonyPatch(typeof(NDeckCardSelectScreen), nameof(NDeckCardSelectScreen.Create))]
public static class BotNetDeckCardScreenPatch
{
    [HarmonyPostfix]
    public static void Postfix(NDeckCardSelectScreen? __result, IReadOnlyList<CardModel> cards)
    {
        if (__result != null) BotNetCardSelect.OnScreen(__result, cards);
    }
}
