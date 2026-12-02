using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;

namespace Sts2.SeedFinder.Core;

/// <summary>
/// The Steam branch a prediction is for. They run different game builds at the same time (main
/// v0.111, beta v0.113 when this was written), and a seed generates differently on each, so the
/// branch is a confounder like player count: an explicit input, never assumed.
/// </summary>
public enum GameBranch { Main, Beta }

/// <summary>
/// Everything that differs between game branches, in one object a search carries: the branch's
/// generated tables, and the handful of draw-order rules a patch changed. Two instances exist,
/// <see cref="Main"/> and <see cref="Beta"/>, built once.
///
/// The rules are named for WHAT changed rather than for a version, so when main catches up to a
/// beta change it is one flag flipped, and a future beta that changes one more seam adds one more.
/// Each was found by porting v0.113 over v0.111; GAME_MECHANICS.md has the detail of every one.
///
/// Hot-path cost is a field read and a predictable branch per shuffle. Nothing here allocates.
/// </summary>
public sealed class GameRules
{
    // The order the list was hand-kept in before branches existed. Nothing reads it positionally
    // except the unlock code's legacy layouts, which sort anyway, so this is for a stable diff.
    // Declared before Main and Beta: static fields initialise in order, and their constructor reads it.
    private static readonly Character[] EpochOrder =
        [Character.Silent, Character.Regent, Character.Necrobinder, Character.Defect, Character.Fool];

    public static readonly GameRules Main = new(
        GameBranch.Main, ActData.Main, RelicPoolData.Main, CardPoolData.Main,
        oneDrawShuffle: false, chestAwardShuffles: false, bonesOnNonCombatGeneration: false,
        newMapRules: false);

    public static readonly GameRules Beta = new(
        GameBranch.Beta, ActData.Beta, RelicPoolData.Beta, CardPoolData.Beta,
        oneDrawShuffle: true, chestAwardShuffles: true, bonesOnNonCombatGeneration: true,
        newMapRules: true);

    public static IReadOnlyList<GameRules> All { get; } = [Main, Beta];

    public static GameRules For(GameBranch branch) => branch == GameBranch.Main ? Main : Beta;

    /// <summary>"main" or "beta", case-insensitively, or null for anything else.</summary>
    public static GameRules? Parse(string? text) =>
        string.Equals(text, "main", StringComparison.OrdinalIgnoreCase) ? Main
        : string.Equals(text, "beta", StringComparison.OrdinalIgnoreCase) ? Beta
        : null;

    private GameRules(
        GameBranch branch, ActTables acts, RelicTables relics, CardTables cards,
        bool oneDrawShuffle, bool chestAwardShuffles, bool bonesOnNonCombatGeneration,
        bool newMapRules)
    {
        Branch = branch;
        Acts = acts;
        Relics = relics;
        Cards = cards;
        OneDrawShuffle = oneDrawShuffle;
        ChestAwardShuffles = chestAwardShuffles;
        BonesOnNonCombatGeneration = bonesOnNonCombatGeneration;
        NewMapRules = newMapRules;
        CharacterEpochs = relics.Characters
            .Where(c => c != Character.Ironclad)
            .OrderBy(c => Array.IndexOf(EpochOrder, c))
            .Select(c => $"{c}1Epoch")
            .ToArray();
    }

    public GameBranch Branch { get; }

    /// <summary>"main" or "beta", as the API and presets spell it.</summary>
    public string Slug => Branch == GameBranch.Main ? "main" : "beta";

    /// <summary>"Main" or "Beta", as the UI shows it.</summary>
    public string Label => Branch == GameBranch.Main ? "Main" : "Beta";

    /// <summary>The game version this branch's tables were read from.</summary>
    public string Version => Acts.Version;

    public ActTables Acts { get; }
    public RelicTables Relics { get; }
    public CardTables Cards { get; }

    /// <summary>The characters this branch has, in <see cref="Character"/> order.</summary>
    public IReadOnlyList<Character> Characters => Relics.Characters;

    /// <summary>
    /// Each non-starting character's first epoch, which is what <c>UnlockState.Characters</c>
    /// drops a character for. Every character but Ironclad has one, so these ARE the character
    /// unlocks, and Kaleidoscope's "every character unlocked" is all of them revealed.
    /// </summary>
    public IReadOnlyList<string> CharacterEpochs { get; }

    /// <summary>Whether this unlock state has every one of this branch's characters.</summary>
    public bool AllCharactersUnlocked(UnlockState unlocks)
    {
        foreach (var epoch in CharacterEpochs)
            if (!unlocks.IsEpochRevealed(epoch)) return false;
        return true;
    }

    // ---- draw-order rules ----------------------------------------------------------------

    /// <summary>
    /// v0.113: <c>UnstableShuffle</c> seeds a fresh stream with one draw and swaps on that, so a
    /// shuffle of any length costs its parent exactly one draw. Up to v0.111 it swapped on the
    /// parent itself, length - 1 draws. Every shuffle goes through <see cref="Shuffle{T}(Rng, List{T})"/>.
    /// </summary>
    public bool OneDrawShuffle { get; }

    /// <summary>
    /// v0.113: a treasure chest's award phase always ends in a <c>StableShuffle</c> of the
    /// unclaimed relics, one more TreasureRoomRelics draw per chest. Up to v0.111 an uncontested
    /// award drew nothing.
    /// </summary>
    public bool ChestAwardShuffles { get; }

    /// <summary>
    /// v0.113: Neow's Bones shuffles its list and picks its curse on the player's own
    /// NonCombatGeneration stream. Up to v0.111 the shuffle was on Rewards (moving fight card
    /// rewards) and the curse on the run's Niche stream, shared by the whole table.
    /// </summary>
    public bool BonesOnNonCombatGeneration { get; }

    /// <summary>
    /// v0.113's three map changes: rest sites allowed from row 5 (elites still 6), the type queue
    /// keeping its order when a type is rejected, and path repair counting only modifiable points
    /// and falling back to Unknown rooms.
    /// </summary>
    public bool NewMapRules { get; }

    public void Shuffle<T>(Rng rng, Span<T> items)
    {
        if (OneDrawShuffle) rng.UnstableShuffle(items);
        else rng.InPlaceShuffle(items);
    }

    public void Shuffle<T>(Rng rng, List<T> list) =>
        Shuffle(rng, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list));

    /// <summary>Advances <paramref name="rng"/> exactly as shuffling a list this long would.</summary>
    public void BurnShuffle(Rng rng, int length)
    {
        if (OneDrawShuffle) { rng.BurnShuffle(); return; }
        for (int n = length; n > 1; n--) rng.NextInt(n);
    }

    /// <summary>How many draws shuffling a list this long costs its stream.</summary>
    public int ShuffleDraws(int length) =>
        OneDrawShuffle ? 1 : Math.Max(0, length - 1);

    public override string ToString() => $"{Label} ({Version})";
}
