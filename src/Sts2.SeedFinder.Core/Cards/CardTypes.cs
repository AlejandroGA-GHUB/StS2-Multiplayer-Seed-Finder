// Hand-written: the shapes every branch's generated card tables fill in. The data itself lives in
// CardPoolData.Main.cs and CardPoolData.Beta.cs, which `sts2seed --refresh` writes from the
// installed game. Keep the generator (Cli/Tools/CardPools.cs) in step with any change here.

#nullable enable

using Sts2.SeedFinder.Core.Acts;

namespace Sts2.SeedFinder.Core.Cards;

/// <summary>How a card is gated by run mode. Mirrors CardMultiplayerConstraint.</summary>
public enum CardMode { None, MultiplayerOnly, SingleplayerOnly }

/// <summary>
/// Card rarity, in the game's enum order. The order matters: when a rolled rarity has no
/// cards left, CardFactory walks to the next highest with wrapping.
/// </summary>
public enum CardRarity { None, Basic, Common, Uncommon, Rare, Ancient, Event, Token, Status, Curse, Quest }

/// <summary>One entry of a character's card pool.</summary>
/// <param name="TypeName">The game's class name, e.g. <c>StrikeIronclad</c>.</param>
/// <param name="Rarity">Constructor-declared rarity.</param>
/// <param name="Mode">Whether the card is restricted to one run mode.</param>
public sealed record CardEntry(string TypeName, CardRarity Rarity, CardMode Mode);

/// <summary>
/// One game branch's card pools, in <c>CardPoolModel.GenerateAllCards()</c> order, with their
/// epoch gates. An instance per branch, built by the generated <c>CardPoolData.Main</c> and
/// <c>CardPoolData.Beta</c>.
/// </summary>
public sealed class CardTables
{
    private readonly IReadOnlyDictionary<Character, CardEntry[]> _byCharacter;

    public CardTables(
        string version,
        IReadOnlyDictionary<Character, CardEntry[]> byCharacter,
        CardEntry[] colorless,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> epochGates)
    {
        Version = version;
        _byCharacter = byCharacter;
        Colorless = colorless;
        EpochGates = epochGates;
    }

    /// <summary>The game version these tables were read from.</summary>
    public string Version { get; }

    /// <summary>The colourless pool, which AllStar, Lead Paperweight and Massive Scroll draw from.</summary>
    public CardEntry[] Colorless { get; }

    /// <summary>Cards removed from a pool when the named epoch is NOT revealed, by pool key.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> EpochGates { get; }

    public bool Has(Character c) => _byCharacter.ContainsKey(c);

    /// <summary>A character's card pool. Throws for a character this branch does not have.</summary>
    public CardEntry[] For(Character c) =>
        _byCharacter.TryGetValue(c, out var pool)
            ? pool
            : throw new ArgumentException($"This game branch has no {c}.");
}
