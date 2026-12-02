// Hand-written: the shapes every branch's generated relic tables fill in. The data itself lives in
// RelicPoolData.Main.cs and RelicPoolData.Beta.cs, which `sts2seed --refresh` writes from the
// installed game. Keep the generator (Cli/Tools/RelicPools.cs) in step with any change here.

#nullable enable

namespace Sts2.SeedFinder.Core.Acts;

/// <summary>
/// Every playable character across every supported branch, so one value means the same character
/// whichever branch a search is for. A branch that lacks one (main has no Fool) simply has no pool
/// for it: <see cref="RelicTables.Characters"/> is what a branch can actually field.
///
/// Append only. Values are stored in presets and indexed by the GPU tables, and a character the
/// game adds is a code change rather than a regeneration, which --refresh says when it meets one.
/// </summary>
public enum Character { Ironclad, Silent, Defect, Regent, Necrobinder, Fool }

/// <summary>One relic as it sits in a pool, with the grab-bag rarity that buckets it.</summary>
public readonly record struct PoolRelic(string Name, string Slug, string Rarity);

/// <summary>
/// One game branch's relic pools, in pool order, with their epoch gates. An instance per branch,
/// built by the generated <c>RelicPoolData.Main</c> and <c>RelicPoolData.Beta</c>.
/// </summary>
public sealed class RelicTables
{
    /// <summary>Rarities a PLAYER's grab bag keeps, per RelicGrabBag._rarities. The shared bag is
    /// populated through the overload that skips this filter, so it holds every rarity.</summary>
    public static readonly string[] GrabBagRarities = { "Common", "Uncommon", "Rare", "Shop" };

    private readonly IReadOnlyDictionary<Character, PoolRelic[]> _byCharacter;

    public RelicTables(
        string version,
        PoolRelic[] sharedRelics,
        IReadOnlyDictionary<Character, PoolRelic[]> byCharacter,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> epochGates)
    {
        Version = version;
        SharedRelics = sharedRelics;
        _byCharacter = byCharacter;
        EpochGates = epochGates;
        Characters = Enum.GetValues<Character>().Where(byCharacter.ContainsKey).ToArray();
    }

    /// <summary>The game version these tables were read from.</summary>
    public string Version { get; }

    public PoolRelic[] SharedRelics { get; }

    /// <summary>Relics dropped from a pool when the named epoch is NOT revealed, by pool key.
    /// Removal preserves the surviving order, which is what the deques are built from.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> EpochGates { get; }

    /// <summary>The characters this branch has, in enum order.</summary>
    public IReadOnlyList<Character> Characters { get; }

    public bool Has(Character c) => _byCharacter.ContainsKey(c);

    /// <summary>
    /// A character's own relic pool. Throws for a character this branch does not have, rather than
    /// handing back another character's pool, because a search for a character the game lacks
    /// cannot be answered and should say so.
    /// </summary>
    public PoolRelic[] RelicsFor(Character c) =>
        _byCharacter.TryGetValue(c, out var pool)
            ? pool
            : throw new ArgumentException($"This game branch has no {c}.");

    /// <summary>The pool key EpochGates uses for a character.</summary>
    public static string PoolKey(Character c) => c.ToString();
}
