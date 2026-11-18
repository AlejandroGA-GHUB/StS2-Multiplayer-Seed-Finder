using System.Collections.Concurrent;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;

namespace Sts2.SeedFinder.Core;

/// <summary>Which player slots must satisfy a criterion.</summary>
public enum SlotRequirement
{
    /// <summary>At least one player in the lobby satisfies it.</summary>
    Any,
    /// <summary>Every player in the lobby satisfies it.</summary>
    All,
    /// <summary>Exactly the slots listed in <see cref="SearchCriteria.RequiredSlots"/>.</summary>
    Specific,
}

/// <summary>
/// How a player's card picks map onto fights.
///
/// The picker assigns fights by pick order, so three cards mean the first in fight 1, the
/// second in fight 2, the third in fight 3. That is a single assignment out of the k! that
/// would satisfy "I want to be offered all three", and pinning it costs roughly a factor of
/// k! in how many seeds you have to scan.
/// </summary>
public enum CardOrder
{
    /// <summary>Each pick must land in the fight its position names.</summary>
    Exact,

    /// <summary>
    /// The picks must land one per fight across the first k fights, in any assignment. Still
    /// one card per fight, so a player is genuinely offered all of them; only which fight
    /// produces which is free.
    /// </summary>
    AnyPermutation,
}

/// <summary>Where in Neow's offer a relic is allowed to appear.</summary>
public enum OfferSlot
{
    /// <summary>Anywhere in the three options.</summary>
    Anywhere,
    /// <summary>Only as the curse-branch option.</summary>
    CurseOnly,
    /// <summary>Only as one of the two positive options.</summary>
    PositiveOnly,
}

/// <summary>
/// One Neow requirement: a relic, and which player slots have to be offered it.
///
/// Per-criterion rather than one relic with one search-wide rule, for the same reason
/// <see cref="AncientCriterion"/> is: "Silken Tress for everyone, and Golden Pearl for P2"
/// is an ordinary thing to want out of a co-op lobby, and a single shared rule cannot say it.
///
/// <paramref name="Where"/> is almost never worth setting. Neow's curse and positive pools are
/// disjoint, so the relic already decides its own branch and constraining it can only agree
/// with that or contradict it.
///
/// <paramref name="PayloadCards"/> asks about what the relic HANDS you rather than about the
/// offer: the rares an Arcane Scroll or a Hefty Tablet would produce, which
/// <see cref="Cards.NeowCardPayload"/> draws off the same player's Rewards stream. It rides on
/// this criterion rather than being one of its own because the two questions are joined by the
/// player: "somebody is offered Arcane Scroll, and somebody's scroll gives Corruption" is a
/// weaker thing than asking both of the SAME player, and the weaker one is not what anyone
/// means. Cards are unordered — Hefty Tablet shows three at once and you keep one.
///
/// <paramref name="PayloadRelics"/> and <paramref name="PayloadCurse"/> are the same idea for
/// the options that hand over RELICS (<see cref="NeowRelicPayload"/>): what a Small or Large
/// Capsule pulls from that player's bag, the two relics Neow's Bones deals, and the curse it
/// adds. Relics are slugs, unordered; the curse is a card type name.
/// </summary>
public sealed record NeowCriterion(
    NeowRelic Relic,
    SlotRequirement Requirement = SlotRequirement.Any,
    IReadOnlyList<int>? RequiredSlots = null,
    OfferSlot Where = OfferSlot.Anywhere,
    IReadOnlyList<string>? PayloadCards = null,
    IReadOnlyList<string>? PayloadRelics = null,
    string? PayloadCurse = null)
{
    /// <summary>Cards the relic's payload must include. Never null; empty is the normal case.</summary>
    public IReadOnlyList<string> Cards => PayloadCards ?? Array.Empty<string>();

    /// <summary>Relics the payload must include, as slugs. Never null.</summary>
    public IReadOnlyList<string> Relics => PayloadRelics ?? Array.Empty<string>();

    /// <summary>Whether this criterion asks about anything the relic hands over.</summary>
    public bool HasPayload => Cards.Count > 0 || Relics.Count > 0 || PayloadCurse is not null;

    /// <summary>Slots this criterion has to hold for. Empty for <see cref="SlotRequirement.Any"/>.</summary>
    public IReadOnlyList<int> ResolveSlots(int playerCount) => Requirement switch
    {
        SlotRequirement.All => Enumerable.Range(0, playerCount).ToArray(),
        SlotRequirement.Specific => RequiredSlots ?? Array.Empty<int>(),
        _ => Array.Empty<int>(),
    };

    public override string ToString()
    {
        var given = Cards.Select(CardCatalog.Display)
            .Concat(Relics.Select(NeowRelicPayload.Display))
            .Concat(PayloadCurse is { } curse ? [curse] : [])
            .ToList();
        string what = given.Count == 0
            ? Relic.Name
            : $"{Relic.Name} giving {string.Join(" and ", given)}";

        return Requirement switch
        {
            SlotRequirement.All => $"{what}, for every player",
            SlotRequirement.Specific =>
                $"{what}, for {string.Join(" and ", (RequiredSlots ?? []).Select(s => $"P{s + 1}"))}",
            _ => $"{what}, for any player",
        };
    }
}

/// <summary>
/// One Ancient requirement. <paramref name="Relic"/> null means "this Ancient shows up at
/// all, whatever it offers" — the deliberately loose case.
///
/// <paramref name="Requirement"/> is per-criterion rather than inherited from the Neow search:
/// wanting Silken Tress for everyone but Vakuu's Fiddle for P1 alone is a normal thing to ask,
/// and folding both into one setting makes that unexpressible. Null inherits the search-wide
/// requirement.
/// </summary>
public sealed record AncientCriterion(
    Ancient Ancient,
    string? Relic = null,
    SlotRequirement? Requirement = null,
    IReadOnlyList<int>? RequiredSlots = null)
{
    public override string ToString()
    {
        var what = Relic is null ? Ancient.ToString() : $"{Ancient} offering {AncientOffers.Display(Relic)}";
        return Requirement switch
        {
            SlotRequirement.All => $"{what}, for every player",
            SlotRequirement.Specific => $"{what}, for {string.Join(" and ", (RequiredSlots ?? []).Select(s => $"P{s + 1}"))}",
            SlotRequirement.Any => $"{what}, for any player",
            _ => what,
        };
    }
}

/// <summary>
/// A boss one act must, or must not, end with. <paramref name="Act"/> is 1-based, as it is
/// everywhere the user sees it.
///
/// A boss is a property of the run rather than of a player, so unlike Neow and the Ancients
/// there is no slot rule here — everyone in the lobby fights the same one.
///
/// The test is against the act's whole boss SET, which is one boss normally and two on the
/// final act at A10+. So two include criteria on that act pin the pair, and one exclude keeps
/// a boss out of both slots.
/// </summary>
public sealed record BossCriterion(int Act, string Boss, bool Exclude = false)
{
    public override string ToString() =>
        $"Act {Act} {(Exclude ? "does not have" : "has")} {ActCatalog.Display(Boss)}";
}

/// <summary>
/// An event required near the front of one act's event order.
///
/// Generation shuffles the act's whole event pool once and the act then hands them out from the
/// front, so the ORDER is fixed by the seed but how far down it you get is not: each event room
/// takes the next entry that is currently allowed and not already seen this run, and half the
/// events gate themselves on HP, gold, deck or act. So a match means "near the front of the
/// queue", which is necessary for seeing it early but not sufficient.
/// </summary>
public sealed record EventCriterion(int Act, string Event, int WithinFirst = 3)
{
    public override string ToString() =>
        $"Act {Act} has {ActCatalog.Display(Event)} in the first {WithinFirst} of its event order";
}

/// <summary>
/// A card one player's combat reward must offer. <paramref name="Slot"/> is 0-based;
/// -1 means any player in the lobby.
///
/// This one is per-player by nature rather than by choice: every player rolls their own reward
/// off their own <c>Rewards</c> stream, seeded from their lobby slot, so P1 and P2 fighting the
/// same monsters are offered completely different cards.
///
/// It also carries an assumption the others do not — that the player's Neow pick took no draws
/// off that stream. See <see cref="Cards.CardRewardGenerator"/>.
///
/// <paramref name="Fight"/> is 1-based. Fight 1 is guaranteed by the map and needs no
/// assumption; fight 2 additionally assumes the party walks straight from the first Monster room
/// into another, with no shop, elite, event or rest between them.
/// </summary>
public sealed record CardCriterion(int Slot, string Card, int Fight = 1)
{
    public override string ToString() =>
        $"{(Slot < 0 ? "Any player" : $"P{Slot + 1}")} is offered {CardCatalog.Display(Card)} "
        + (Fight <= 1 ? "after the first fight" : $"after fight {Fight}");
}

/// <summary>
/// A card a player must start five copies of, via the Specialized run modifier.
///
/// Per player, like a card reward and for the same reason: the draw is off that player's own
/// Rewards stream and reads their character's pool, so P1 and P2 get different cards from one
/// seed. A slot of -1 means any player.
///
/// This is the only modifier payload the finder can name. See
/// <see cref="Modifiers.SpecializedPayload"/> for why it reduces to a single draw, and
/// <see cref="Modifiers.RunModifiers"/> for the two modifiers that can make it unpredictable.
/// </summary>
public sealed record SpecializedCriterion(int Slot, string Card)
{
    public override string ToString() =>
        $"{(Slot < 0 ? "Any player" : $"P{Slot + 1}")} starts with 5x {CardCatalog.Display(Card)}";
}

/// <summary>
/// A card a player must be able to TAKE from the Draft run modifier.
///
/// Different in kind from every other card criterion here, because Draft does not decide what the
/// player ends up with. The seed fixes ten rewards of three cards; the player then takes one from
/// each, with no skip. So this is a claim about reachability, and the game's rule is one card per
/// reward: naming three cards that all sit in the same reward of three can never be satisfied,
/// however often they appear. <see cref="Modifiers.DraftPayload.CanTakeAll"/> is what holds the
/// criteria to that rule.
///
/// Up to ten a player, since ten is how many cards they come away with.
/// </summary>
public sealed record DraftCriterion(int Slot, string Card)
{
    public override string ToString() =>
        $"{(Slot < 0 ? "Any player" : $"P{Slot + 1}")} can draft {CardCatalog.Display(Card)}";
}

/// <summary>
/// A card a player must be handed by the AllStar run modifier.
///
/// Per player, like Specialized, and for the same reason: the draws are off that player's own
/// Rewards stream. Unlike Specialized a player can be given several, because AllStar hands out
/// five cards and keeps them all, so a slot may carry up to five of these. Naming the same card
/// twice asks for it to be drawn twice, which is possible: each of the five draws sees the whole
/// pool again.
///
/// The pool is the colourless one, so this is the only card criterion in the tool that does not
/// depend on the player's character. See <see cref="Modifiers.AllStarPayload"/>.
/// </summary>
public sealed record AllStarCriterion(int Slot, string Card)
{
    public override string ToString() =>
        $"{(Slot < 0 ? "Any player" : $"P{Slot + 1}")} is given {CardCatalog.Display(Card)} by AllStar";
}

/// <summary>
/// A Neow option a player is ASSUMED to take, which is a different claim from any criterion
/// here: nothing about the seed decides it, the player does.
///
/// It exists because ten of Neow's options draw the moment they are taken, off the same
/// <c>Rewards</c> stream the fight rewards come from, so taking one moves every card that
/// player is offered for the rest of the predictable hallway. The cost is in
/// <see cref="Cards.CardRewardGenerator.NeowRewardDrawCost"/>; everything else Neow can hand out
/// costs nothing and needs no pick.
///
/// A pick affects only its own slot, and only the card rewards. Nothing else in a run reads
/// that stream, so a wrong guess here cannot move a boss, an Ancient or a shop relic.
/// </summary>
public sealed record NeowPick(int Slot, string RelicSlug)
{
    public override string ToString() =>
        $"P{Slot + 1} takes {Neow.NeowRelics.Find(RelicSlug)?.Name ?? RelicSlug} at Neow";
}

/// <summary>
/// A relic a player's shop must stock in its third slot.
///
/// That slot is the one predictable thing about a merchant. Its rarity is hardcoded to
/// <c>RelicRarity.Shop</c> rather than rolled, and filling it draws no RNG at all — it takes
/// the back of the player's Shop deque, shuffled during upfront generation. The other two
/// slots roll their rarity off a pity counter that every card reward taken so far has moved,
/// so they are not knowable from the seed. See <see cref="RunGenerator.ShopRelicSequence"/>.
///
/// Per player, like the card reward, because each player has their own bag and their own
/// merchant. <paramref name="Visit"/> is which shop, 0 being the first one that player walks
/// into — not a floor. Skipping a shop shifts everything after it.
/// </summary>
public sealed record ShopRelicCriterion(int Slot, string Relic, int Visit = 0)
{
    public override string ToString() =>
        $"{(Slot < 0 ? "Any player" : $"P{Slot + 1}")} is offered {ShopRelics.Display(Relic)} "
        + $"at their {Ordinal(Visit + 1)} shop";

    private static string Ordinal(int n) => n switch
    {
        1 => "first", 2 => "second", 3 => "third", 4 => "fourth", 5 => "fifth", _ => $"{n}th",
    };
}

/// <summary>
/// A relic an act's treasure chest must put on the table.
///
/// Run-level, not per player, and deliberately so: the chest is a SHARED pick. It rolls one relic
/// per player and every player votes on the whole set, so which player walks away with which is
/// decided at the table, not by the seed. Asking for two relics in the same act therefore means
/// "both are in that chest", which is satisfiable up to the player count.
///
/// <paramref name="Act"/> is 1-based. Every act has exactly one chest and no route can skip it.
///
/// <paramref name="Tolerance"/> is what makes this usable past Act 1. The rarity roll is exact,
/// but the relic itself is the front of the SHARED bag, and every relic anyone picks up earlier in
/// the run — elite rewards, a merchant's stock, relic events — removes an entry from that bag. A
/// tolerance of n accepts the relic if it is within the first n+1 of its rarity still standing, so
/// 0 means "assume nobody has taken anything yet". See <see cref="ChestRelics"/>.
/// </summary>
public sealed record ChestRelicCriterion(int Act, string Relic, int Tolerance = 0)
{
    public override string ToString()
    {
        string with = Tolerance > 0 ? $" (allowing {Tolerance} taken earlier)" : "";
        return $"Act {Act}'s chest offers {ChestRelics.Display(Relic)}{with}";
    }
}

public sealed record SearchCriteria
{
    /// <summary>
    /// A single Neow relic to require, kept because it is the shape every caller used before
    /// Neow took a list. It is folded into <see cref="NeowCriteria"/> alongside
    /// <see cref="NeowRelicsWanted"/> rather than being an alternative to it, so a caller
    /// setting both gets both required instead of one of them silently disappearing.
    /// </summary>
    public NeowRelic? Relic { get; init; }

    /// <summary>
    /// Neow relics to require, each with its own slot rule. Prefer this to <see cref="Relic"/>.
    /// </summary>
    public IReadOnlyList<NeowCriterion> NeowRelicsWanted { get; init; } = Array.Empty<NeowCriterion>();

    /// <summary>
    /// Every Neow requirement this search carries, whichever way it was expressed. This is what
    /// the scan, the validator and the accelerator all read, so none of them has to know that
    /// the singular form exists.
    /// </summary>
    public IReadOnlyList<NeowCriterion> NeowCriteria =>
        Relic is null
            ? NeowRelicsWanted
            : NeowRelicsWanted
                .Prepend(new NeowCriterion(Relic, Requirement, RequiredSlots, Where))
                .ToArray();

    public required NeowContext Context { get; init; }

    /// <summary>
    /// The game branch this search predicts, carried on <see cref="Context"/> so that it is
    /// required exactly once: everything a search generates reads its tables and draw rules here.
    /// </summary>
    public GameRules Rules => Context.Rules;

    /// <summary>
    /// Which Act 1 map to require — "Overgrowth" or "Underdocks". Null accepts either.
    ///
    /// Act 1 is the only act with a choice; acts 2 and 3 have a single candidate each. The
    /// roll comes off its own <c>act_selection</c> RNG rather than the UpFront stream, so
    /// testing it costs three draws against roughly four hundred for a full run — which is
    /// why the search checks it before anything else.
    /// </summary>
    public string? Act1 { get; init; }

    /// <summary>
    /// Ancients that must appear, optionally offering a specific relic. Checking these means
    /// generating the whole run, which is far more expensive than a Neow-only search — so
    /// the Neow filter, when present, always runs first.
    /// </summary>
    public IReadOnlyList<AncientCriterion> Ancients { get; init; } = Array.Empty<AncientCriterion>();

    /// <summary>Per-act boss requirements. Like the Ancients, these need the whole run generated.</summary>
    public IReadOnlyList<BossCriterion> Bosses { get; init; } = Array.Empty<BossCriterion>();

    /// <summary>Per-act event-order requirements. Also run-level, see <see cref="EventCriterion"/>.</summary>
    public IReadOnlyList<EventCriterion> Events { get; init; } = Array.Empty<EventCriterion>();

    /// <summary>
    /// Cards a player's first combat reward must offer. Far cheaper to test than the run
    /// criteria — about fourteen draws per player against four hundred — so these are checked
    /// before generation, not after.
    /// </summary>
    public IReadOnlyList<CardCriterion> Cards { get; init; } = Array.Empty<CardCriterion>();

    /// <summary>
    /// Which Neow option each player is assumed to take. Not a criterion — an input, like the
    /// party or the ascension. See <see cref="NeowPick"/>.
    /// </summary>
    public IReadOnlyList<NeowPick> NeowPicks { get; init; } = Array.Empty<NeowPick>();

    /// <summary>
    /// Run modifiers the lobby has ticked on, i.e. a Custom run. An input rather than a
    /// criterion: no seed decides them, the host does.
    ///
    /// Any modifier at all changes what Neow is. <c>Neow.GenerateInitialOptions</c> opens with
    /// <c>if (RunState.Modifiers.Count &lt;= 0)</c> and only then builds the curse branch, the
    /// positive pool and the coin flips; otherwise the player gets one forced option per
    /// modifier and no relic offer at all. So this and any Neow criterion are mutually
    /// exclusive, and <see cref="Validate"/> says so rather than quietly predicting an offer
    /// that will not happen.
    /// </summary>
    public IReadOnlyList<RunModifier> Modifiers { get; init; } = Array.Empty<RunModifier>();

    /// <summary>Cards a player must start five copies of. Needs Specialized in <see cref="Modifiers"/>.</summary>
    public IReadOnlyList<SpecializedCriterion> Specialized { get; init; } = Array.Empty<SpecializedCriterion>();

    /// <summary>Cards AllStar must hand a player. Needs AllStar in <see cref="Modifiers"/>.</summary>
    public IReadOnlyList<AllStarCriterion> AllStar { get; init; } = Array.Empty<AllStarCriterion>();

    /// <summary>Cards a player must be able to draft. Needs Draft in <see cref="Modifiers"/>.</summary>
    public IReadOnlyList<DraftCriterion> Draft { get; init; } = Array.Empty<DraftCriterion>();

    /// <summary>
    /// Rewards draws already spent when Draft takes its option. Draft is first in the game's
    /// list, so nothing can sit ahead of it and this is always zero; it is computed the same way
    /// as the others so that a future list order cannot quietly make it wrong.
    /// </summary>
    public int? DraftPriorDraws() =>
        RunModifiers.PriorRewardDraws(RunModifier.Draft, Modifiers);

    /// <summary>
    /// Rewards draws already spent when AllStar takes its option, or null when that cannot be
    /// known. AllStar sits late in the game's list, so Specialized and Insanity both count
    /// toward this when they are on, and Sealed Deck ahead of it makes it unknowable.
    /// </summary>
    public int? AllStarPriorDraws() =>
        RunModifiers.PriorRewardDraws(RunModifier.AllStar, Modifiers);

    /// <summary>
    /// Which characters' pools the CharacterCards tickboxes add, lobby-wide. An input, like
    /// <see cref="Modifiers"/>, and the only modifier the game parameterises: it ships as five
    /// independent tickboxes, one per character, any number of which can be on.
    ///
    /// Lobby-wide but NOT uniform in effect. The hook unions pool instances, so a player already
    /// playing the ticked character gains nothing while everyone else gains a whole pool. That
    /// asymmetry is resolved per slot by <see cref="AddedCardPoolsFor"/>.
    ///
    /// <see cref="RunModifier.CharacterCards"/> belongs in <see cref="Modifiers"/> whenever this
    /// is non-empty; <see cref="Validate"/> keeps the two consistent rather than letting a pool
    /// be added by a modifier the run does not have.
    /// </summary>
    public IReadOnlyList<Character> CharacterCardPools { get; init; } = Array.Empty<Character>();

    /// <summary>
    /// The pools actually appended to one player's card rewards, in the game's hook order.
    /// Empty for an ordinary run, and empty for a player whose own character is the only one
    /// ticked.
    /// </summary>
    public IReadOnlyList<Character> AddedCardPoolsFor(int slot) =>
        CharacterCardPools.Count == 0 || slot < 0 || slot >= Characters.Count
            ? Array.Empty<Character>()
            : CharacterCardsModifier.AddedFor(Characters[slot], CharacterCardPools);

    /// <summary>
    /// Rewards draws already spent when Specialized takes its option, or null when that cannot
    /// be known. Null only happens with SealedDeck, whose rolls move the card rarity counter and
    /// so cannot be reduced to a number of draws.
    /// </summary>
    public int? SpecializedPriorDraws() =>
        RunModifiers.PriorRewardDraws(RunModifier.Specialized, Modifiers);

    /// <summary>
    /// What this run's modifiers cost every player's Rewards stream before their first fight,
    /// or null when a modifier with no fixed cost is on. Zero for an ordinary run.
    /// </summary>
    public int? ModifierRewardDraws() => RunModifiers.TotalNeowRewardDraws(Modifiers);

    /// <summary>
    /// Draws each player's Neow pick takes off their <c>Rewards</c> stream before the first
    /// fight rolls, indexed by slot. Zero for the great majority of picks.
    ///
    /// Two sources, and the criterion wins. Naming the cards an Arcane Scroll gives P1 asserts
    /// that P1 TOOK the scroll, so their fight rewards have to be read one draw along; leaving
    /// that to a separate switch the user could forget would quietly predict the wrong cards.
    /// Only a criterion that PINS a slot can do this: "for any player" does not say whose
    /// stream moves, so it sets nothing and the explicit pick stands.
    ///
    /// Computed once per search rather than per seed — it depends on the party and the
    /// criteria, neither of which the scan changes. The one exception is Neow's Bones, whose
    /// cost depends on what the seed deals: it counts as zero here, and
    /// <see cref="RewardPriorDrawsFor"/> adds it per seed for the slots in
    /// <see cref="BonesPickSlots"/>.
    /// </summary>
    public int[] RewardPriorDraws()
    {
        var draws = new int[PlayerCount];

        void Set(int slot, string slug)
        {
            if (slot < 0 || slot >= draws.Length) return;
            var character = slot < Characters.Count ? Characters[slot] : Character.Ironclad;
            int cost = CardRewardGenerator.NeowRewardDrawCost(slug, character);

            // -1 is Neow's Bones, whose cost depends on the seed. Zero here, and added per seed
            // by RewardPriorDrawsFor.
            draws[slot] = Math.Max(cost, 0);
        }

        foreach (var pick in NeowPicks) Set(pick.Slot, pick.RelicSlug);

        foreach (var want in NeowCriteria)
        {
            if (!want.HasPayload || want.Requirement == SlotRequirement.Any) continue;
            foreach (var slot in want.ResolveSlots(PlayerCount)) Set(slot, want.Relic.Slug);
        }

        // A Custom run's forced options draw off this same stream, and before any fight. Added
        // rather than assigned only for symmetry: a modifier and a Neow pick cannot coexist, so
        // everything above is zero whenever this is not.
        //
        // Null means a modifier with no fixed cost is on, and there is no honest number to use.
        // Validate rejects that combination alongside any card criterion, so reaching here with
        // one means no card is being predicted and the value is never read.
        if (RunModifiers.TotalNeowRewardDraws(Modifiers) is { } fromModifiers)
            for (int slot = 0; slot < draws.Length; slot++) draws[slot] += fromModifiers;

        return draws;
    }

    /// <summary>
    /// Slots whose player takes Neow's Bones: an explicit pick, or a criterion that pins a slot
    /// and names what Bones gives them, which says they took it.
    /// </summary>
    public IReadOnlyList<int> BonesPickSlots()
    {
        var slots = new List<int>();
        foreach (var pick in NeowPicks)
            if (pick.RelicSlug == "neows_bones" && !slots.Contains(pick.Slot)) slots.Add(pick.Slot);
        foreach (var want in NeowCriteria)
        {
            if (want.Relic.Slug != "neows_bones" || !want.HasPayload || want.Requirement == SlotRequirement.Any) continue;
            foreach (var slot in want.ResolveSlots(PlayerCount))
                if (!slots.Contains(slot)) slots.Add(slot);
        }
        return slots;
    }

    /// <summary>
    /// <see cref="RewardPriorDraws"/> for one seed, with each Neow's Bones player's cost added.
    /// Null when a Bones player's cost is not settled by the seed (see
    /// <see cref="NeowRelicPayload.BonesRewardDraws"/>), so their fight rewards cannot be read.
    /// </summary>
    public int[]? RewardPriorDrawsFor(ulong runSeed) =>
        RewardPriorDrawsFor(runSeed, RewardPriorDraws(), BonesPickSlots());

    /// <summary>The same, from a base and slots the caller already holds, for the hot path.</summary>
    public int[]? RewardPriorDrawsFor(ulong runSeed, int[] baseDraws, IReadOnlyList<int> bonesSlots)
    {
        if (bonesSlots.Count == 0) return baseDraws;
        var draws = (int[])baseDraws.Clone();
        foreach (var slot in bonesSlots)
        {
            if (slot < 0 || slot >= draws.Length || slot >= Characters.Count) continue;
            if (NeowRelicPayload.BonesRewardDraws(runSeed, slot, Context, Characters[slot]) is not { } cost)
                return null;
            draws[slot] += cost;
        }
        return draws;
    }

    /// <summary>
    /// Relics a player's shop must stock in its third slot. These come out of the relic bags
    /// that upfront generation shuffles, so they need the run generated — but only the bag half
    /// of it, which is why <see cref="NeedsShopRelics"/> is tracked apart from the act criteria.
    /// </summary>
    public IReadOnlyList<ShopRelicCriterion> ShopRelicsWanted { get; init; } = Array.Empty<ShopRelicCriterion>();

    /// <summary>
    /// Relics an act's treasure chest must offer. Like the shop relics these come out of the
    /// upfront-shuffled bags, but from the SHARED one, and the rarity that selects between its
    /// deques is rolled on a run-level stream — so these are run-level criteria with no slot rule.
    /// </summary>
    public IReadOnlyList<ChestRelicCriterion> ChestRelicsWanted { get; init; } = Array.Empty<ChestRelicCriterion>();

    /// <summary>
    /// Treasure picks the party takes before Act 1's chest, i.e. <c>?</c> rooms that resolve into
    /// treasure rooms. Each shifts every chest by one, so it is an input rather than an assumption.
    /// Zero is right for the great majority of runs — the base chance is 2% per <c>?</c> room.
    /// </summary>
    public int ExtraChestPicks { get; init; }

    /// <summary>Whether anything here can only be answered by generating the run.</summary>
    public bool NeedsRun => Ancients.Count > 0 || Bosses.Count > 0 || Events.Count > 0
                            || ShopRelicsWanted.Count > 0 || ChestRelicsWanted.Count > 0;

    /// <summary>Whether generation has to materialise the Shop deques rather than burn them.</summary>
    public bool NeedsShopRelics => ShopRelicsWanted.Count > 0;

    /// <summary>Whether generation has to materialise the shared bag's combat-rarity deques.</summary>
    public bool NeedsChestRelics => ChestRelicsWanted.Count > 0;

    /// <summary>
    /// Whether the party has to be known. Card rewards need it because the pool is the
    /// character's, even though they do not need the run generated. Chests do not read any
    /// character pool, but they still need the party SIZE, which the context carries.
    /// </summary>
    public bool NeedsCharacters => NeedsRun || Cards.Count > 0 || ShopRelicsWanted.Count > 0
                                   || NeedsNeowPayloads || NeedsNeowRelicPayloads || NeowPicks.Count > 0
                                   || Specialized.Count > 0 || Draft.Count > 0;

    /// <summary>
    /// Whether any Neow criterion asks about the cards its relic hands out. Those come off the
    /// character's own rare pool, so they need the party even though they need no run.
    /// </summary>
    public bool NeedsNeowPayloads => NeowCriteria.Any(n => n.Cards.Count > 0);

    /// <summary>
    /// Whether any Neow criterion asks what a capsule or Neow's Bones hands over. Those read
    /// the player's own relic bag, which is built from the party.
    /// </summary>
    public bool NeedsNeowRelicPayloads =>
        NeowCriteria.Any(n => n.Relics.Count > 0 || n.PayloadCurse is not null);

    /// <summary>Party in lobby order. Required whenever <see cref="NeedsCharacters"/>.</summary>
    public IReadOnlyList<Character> Characters { get; init; } = Array.Empty<Character>();

    /// <summary>
    /// Ascension level. Generation ignores it entirely below 10; at A10+ (<c>DoubleBoss</c>)
    /// the final act gains a second boss, which is one extra draw at the very end of the
    /// stream and therefore changes nothing else about the run.
    /// </summary>
    public int Ascension { get; init; }

    /// <summary>
    /// The state the RUN generates against, which is the superset of everybody's. Build it with
    /// <see cref="UnlockState.Union"/> whenever <see cref="PlayerUnlocks"/> is set, because act
    /// generation and the shared chest bag read this one.
    /// </summary>
    public UnlockState Unlocks { get; init; } = new();

    /// <summary>
    /// Each player's OWN unlock state, in lobby order, or null when everyone is assumed to match
    /// <see cref="Unlocks"/>.
    ///
    /// Worth setting whenever it is actually known, because the cost of getting it wrong is not
    /// confined to the player it is wrong about: the bags are shuffled off the shared UpFront
    /// stream in lobby order, so a partner whose pools are a different size moves every draw
    /// after their bag, and act generation comes after all of them.
    ///
    /// Held by reference for the whole search — <c>RunGenerator</c> caches its bag plan on
    /// reference equality, so handing it a fresh list per seed would rebuild the plan every time.
    /// </summary>
    public IReadOnlyList<UnlockState>? PlayerUnlocks { get; init; }

    /// <summary>
    /// One player's own state, falling back to the run's. Card pools are per player too, so
    /// anything reading a character's cards wants this rather than <see cref="Unlocks"/>.
    /// </summary>
    public UnlockState UnlocksFor(int slot) =>
        PlayerUnlocks is { } own && (uint)slot < (uint)own.Count ? own[slot] : Unlocks;

    /// <summary>Every slot's own state, sized to the lobby. For callers that resolve it once.</summary>
    public UnlockState[] UnlocksBySlot()
    {
        var result = new UnlockState[PlayerCount];
        for (int i = 0; i < result.Length; i++) result[i] = UnlocksFor(i);
        return result;
    }

    public SlotRequirement Requirement { get; init; } = SlotRequirement.Any;
    public IReadOnlyList<int> RequiredSlots { get; init; } = Array.Empty<int>();
    public OfferSlot Where { get; init; } = OfferSlot.Anywhere;

    /// <summary>Whether card picks are pinned to their pick order. See <see cref="CardOrder"/>.</summary>
    public CardOrder CardOrder { get; init; } = CardOrder.Exact;
    public int SeedLength { get; init; } = SeedCodec.DefaultLength;

    public int PlayerCount => Context.PlayerCount;

    /// <summary>
    /// Whether this lobby is a multiplayer run, which the game decides from player count alone.
    /// Every generation call reads this rather than assuming, because the two modes differ in act
    /// selection, act length, the card pools and the Neow relic pool.
    /// </summary>
    public bool IsMultiplayer => Context.IsMultiplayer;
}

/// <summary>
/// How far a scan has got, so a caller can report a rate while it is still running.
///
/// Counts seeds EXAMINED, not seeds that reached the criteria chain. On an accelerated search
/// those are wildly different numbers — the pre-filter may look at a billion seeds and hand
/// forward a few thousand — and the one a rate should be quoted against is the first. Reporting
/// the second would say a GPU search was slower than a CPU one while being two hundred times
/// faster.
///
/// Advanced in batches rather than per seed. A contended interlocked increment on every seed
/// would itself be a measurable share of the scan it is measuring.
/// </summary>
public sealed class SearchProgress
{
    private long _scanned;

    /// <summary>Seeds examined so far.</summary>
    public long Scanned => Interlocked.Read(ref _scanned);

    public void Advance(long seeds) => Interlocked.Add(ref _scanned, seeds);
}

/// <summary>
/// <paramref name="Run"/> is present only when the search had Ancient criteria.
///
/// <paramref name="OffersBySlot"/> is EMPTY for a Custom run rather than absent, because such a
/// run has no Neow offer at all: any modifier replaces the three options with one forced option
/// per modifier. Reporting the offer a normal run would have made is the one way this tool could
/// print something confidently false, so it prints nothing instead.
///
/// <paramref name="SpecializedCards"/> is the card each player starts five copies of, by slot,
/// and is null unless the Specialized modifier is on.
/// </summary>
public sealed record SeedHit(
    string Seed,
    NeowOffer[] OffersBySlot,
    GeneratedRun? Run = null,
    string?[]? SpecializedCards = null,
    string[][]? AllStarCards = null,
    string[][][]? DraftRewards = null)
{
    public IEnumerable<int> MatchingSlots(NeowRelic relic, OfferSlot where) =>
        OffersBySlot.Index()
            .Where(x => SeedSearcher.OfferSatisfies(x.Item, relic, where))
            .Select(x => x.Index);
}

public static class SeedSearcher
{
    internal static bool OfferSatisfies(NeowOffer offer, NeowRelic relic, OfferSlot where) => where switch
    {
        OfferSlot.CurseOnly => offer.Curse == relic,
        OfferSlot.PositiveOnly => offer.Positive1 == relic || offer.Positive2 == relic,
        _ => offer.Contains(relic),
    };

    /// <summary>
    /// Scan a contiguous range of the seed-string space and yield matches.
    /// Ranges are deterministic, so a search can be sharded or resumed by index.
    ///
    /// <paramref name="candidateIndices"/> replaces the contiguous walk with a supplied stream
    /// of indices, which is how an accelerator plugs in without <c>Core</c> knowing one exists.
    /// The contract is deliberately narrow: a pre-filter may only NARROW which indices get
    /// looked at, never decide anything. Every index it yields is still put through the whole
    /// criteria chain here, so a pre-filter that returns too much costs time and a pre-filter
    /// that returns something wrong is caught. The failure it cannot catch is a pre-filter that
    /// returns too LITTLE, which is why the GPU path is gated on a differential harness that
    /// compares hit sets rather than sampling hits.
    ///
    /// <paramref name="startIndex"/> and <paramref name="count"/> still describe the range being
    /// searched when indices are supplied; they are what the caller reports as progress.
    /// </summary>
    public static IEnumerable<SeedHit> Search(
        SearchCriteria criteria,
        ulong startIndex,
        ulong count,
        int maxResults,
        CancellationToken cancellationToken = default,
        IEnumerable<ulong>? candidateIndices = null,
        SearchProgress? progress = null)
    {
        Validate(criteria);

        var ctx = criteria.Context;
        int playerCount = ctx.PlayerCount;

        // Every Neow requirement, prepared once. The curse fast path, the cheapest-first
        // ordering and the per-slot offer cache all live in there — see NeowPlan.
        var neowPlan = NeowPlan.Build(criteria);

        bool NeowMatches(ulong runSeed) => neowPlan.Matches(runSeed);

        // What each player's Neow pick costs their Rewards stream before the first fight ever
        // rolls. Resolved once: it depends on the party and the criteria, not on the seed,
        // except for a player who took Neow's Bones, whose cost is added per seed below.
        var baseDraws = criteria.RewardPriorDraws();
        var bonesSlots = criteria.BonesPickSlots();

        // Each player's first card reward, tested against that player's own Rewards stream.
        // Roughly fourteen draws per slot, so this sits between the Neow filter and the run.
        bool CardsMatch(ulong runSeed)
        {
            if (criteria.Cards.Count == 0) return true;

            // Walk each player's stream once, as far as the deepest fight anyone asked about,
            // and cache it — fight 2 is a continuation of fight 1's stream, not a fresh one, so
            // computing them separately would both duplicate work and risk them disagreeing.
            // A seed whose Bones cost the claim order would decide has no single answer for
            // that player's fights, so it cannot match a card asked of them.
            var priorDraws = criteria.RewardPriorDrawsFor(runSeed, baseDraws, bonesSlots);
            if (priorDraws is null) return false;

            int deepest = DeepestFight(criteria);
            var offered = new HallwayRewards?[playerCount];
            HallwayRewards For(int slot) => offered[slot] ??= CardRewardGenerator.Hallway(
                criteria.Rules, runSeed, slot, criteria.Characters[slot], deepest, criteria.Ascension,
                criteria.UnlocksFor(slot), priorDraws[slot], criteria.IsMultiplayer,
                criteria.AddedCardPoolsFor(slot));

            bool Offers(int slot, CardCriterion want) =>
                For(slot).Fight(want.Fight)?.Cards.Any(c => c.TypeName == want.Card) == true;

            bool OffersAt(int slot, CardCriterion want, int fight) =>
                For(slot).Fight(fight)?.Cards.Any(c => c.TypeName == want.Card) == true;

            // AnyPermutation asks whether a player's k picks can be laid across k fights one
            // apiece — the fights AnyOrderFights names, which is the first k unless the picks
            // skip one. That is a bipartite perfect matching, and k is at most
            // MaxPredictableFight, so trying the assignments outright is both correct and
            // cheaper than building a matching algorithm for three elements.
            bool GroupMatches(int slot, List<CardCriterion> group)
            {
                int k = group.Count;
                var fights = AnyOrderFights(group);
                bool Place(int i, int usedFights)
                {
                    if (i == k) return true;
                    for (int f = 0; f < k; f++)
                    {
                        if ((usedFights & (1 << f)) != 0) continue;
                        if (!OffersAt(slot, group[i], fights[f])) continue;
                        if (Place(i + 1, usedFights | (1 << f))) return true;
                    }
                    return false;
                }
                return Place(0, 0);
            }

            if (criteria.CardOrder == CardOrder.AnyPermutation)
            {
                foreach (var group in criteria.Cards.GroupBy(c => c.Slot))
                {
                    var picks = group.ToList();

                    // A slot of -1 means "any player", so the whole group has to fit on ONE
                    // player rather than being spread across the lobby.
                    bool ok = group.Key >= 0
                        ? GroupMatches(group.Key, picks)
                        : Enumerable.Range(0, playerCount).Any(s => GroupMatches(s, picks));
                    if (!ok) return false;
                }
                return true;
            }

            foreach (var want in criteria.Cards)
            {
                bool ok = want.Slot >= 0
                    ? Offers(want.Slot, want)
                    : Enumerable.Range(0, playerCount).Any(s => Offers(s, want));
                if (!ok) return false;
            }
            return true;
        }

        // One draw per player, so this is the cheapest criterion in the tool and sits ahead of
        // everything except act selection. Resolved once per search: the prior-draw count
        // depends on which modifiers are ticked, not on the seed.
        int specializedPrior = criteria.Specialized.Count > 0
            ? criteria.SpecializedPriorDraws() ?? 0
            : 0;

        bool SpecializedMatches(ulong runSeed)
        {
            if (criteria.Specialized.Count == 0) return true;

            bool Starts(int slot, SpecializedCriterion want) =>
                SpecializedPayload.Predict(
                    criteria.Rules, runSeed, slot, criteria.Characters[slot], criteria.UnlocksFor(slot),
                    criteria.IsMultiplayer, specializedPrior)?.TypeName == want.Card;

            foreach (var want in criteria.Specialized)
            {
                bool ok = want.Slot >= 0
                    ? Starts(want.Slot, want)
                    : Enumerable.Range(0, playerCount).Any(s => Starts(s, want));
                if (!ok) return false;
            }
            return true;
        }

        // What each player actually starts with, for the result card. Only computed for a hit,
        // so this costs one draw per player on the seeds that survived everything else.
        string?[]? SpecializedFor(ulong runSeed)
        {
            if (!criteria.Modifiers.Contains(RunModifier.Specialized)) return null;
            if (criteria.Characters.Count < playerCount) return null;
            if (criteria.SpecializedPriorDraws() is not { } prior) return null;

            var cards = new string?[playerCount];
            for (int slot = 0; slot < playerCount; slot++)
                cards[slot] = SpecializedPayload.Predict(
                    criteria.Rules, runSeed, slot, criteria.Characters[slot], criteria.UnlocksFor(slot),
                    criteria.IsMultiplayer, prior)?.TypeName;
            return cards;
        }

        // Five draws per player, and no character pool to read: AllStar takes the colourless
        // pool, so this is the one card criterion that does not need the party's characters.
        int allStarPrior = criteria.AllStar.Count > 0
            ? criteria.AllStarPriorDraws() ?? 0
            : 0;

        // Grouped by slot so a player's five cards are drawn once however many are asked for,
        // and so "these two cards together" is one question about one hand rather than two
        // independent ones. Built per search, not per seed.
        var allStarBySlot = criteria.AllStar
            .GroupBy(w => w.Slot)
            .Select(g => (Slot: g.Key, Cards: g.Select(w => w.Card).ToArray()))
            .ToArray();

        bool AllStarMatches(ulong runSeed)
        {
            if (allStarBySlot.Length == 0) return true;

            bool Given(int slot, string[] wanted) => AllStarPayload.Covers(
                AllStarPayload.Predict(
                    criteria.Rules, runSeed, slot, criteria.UnlocksFor(slot), criteria.IsMultiplayer, allStarPrior),
                wanted);

            foreach (var (slot, wanted) in allStarBySlot)
            {
                bool ok = slot >= 0
                    ? Given(slot, wanted)
                    : Enumerable.Range(0, playerCount).Any(s => Given(s, wanted));
                if (!ok) return false;
            }
            return true;
        }

        // The five cards each player is handed, for the result card. Only computed for a hit.
        string[][]? AllStarFor(ulong runSeed)
        {
            if (!criteria.Modifiers.Contains(RunModifier.AllStar)) return null;
            if (criteria.AllStarPriorDraws() is not { } prior) return null;

            var hands = new string[playerCount][];
            for (int slot = 0; slot < playerCount; slot++)
                hands[slot] = AllStarPayload
                    .Predict(criteria.Rules, runSeed, slot, criteria.UnlocksFor(slot), criteria.IsMultiplayer, prior)
                    .Select(c => c.TypeName).ToArray();
            return hands;
        }

        // Sixty draws per player, so this is the most expensive card criterion here and it sits
        // after the cheaper ones. Draft is first in the modifier list, so its own prior is zero.
        int draftPrior = criteria.Draft.Count > 0
            ? criteria.DraftPriorDraws() ?? 0
            : 0;

        // Grouped by slot, because "these cards together" is one question: they have to come out
        // of DIFFERENT rewards, and that can only be answered about a whole hand at once.
        var draftBySlot = criteria.Draft
            .GroupBy(w => w.Slot)
            .Select(g => (Slot: g.Key, Cards: g.Select(w => w.Card).ToArray()))
            .ToArray();

        bool DraftMatches(ulong runSeed)
        {
            if (draftBySlot.Length == 0) return true;

            bool CanTake(int slot, string[] wanted) => DraftPayload.CanTakeAll(
                DraftPayload.Predict(
                    criteria.Rules, runSeed, slot, criteria.Characters[slot], criteria.UnlocksFor(slot),
                    criteria.IsMultiplayer, criteria.Ascension, draftPrior,
                    criteria.AddedCardPoolsFor(slot)),
                wanted);

            foreach (var (slot, wanted) in draftBySlot)
            {
                bool ok = slot >= 0
                    ? CanTake(slot, wanted)
                    : Enumerable.Range(0, playerCount).Any(s => CanTake(s, wanted));
                if (!ok) return false;
            }
            return true;
        }

        // The ten rewards each player is offered, for the result card. Only computed for a hit.
        string[][][]? DraftFor(ulong runSeed)
        {
            if (!criteria.Modifiers.Contains(RunModifier.Draft)) return null;
            if (criteria.Characters.Count < playerCount) return null;
            if (criteria.DraftPriorDraws() is not { } prior) return null;

            var hands = new string[playerCount][][];
            for (int slot = 0; slot < playerCount; slot++)
                hands[slot] = DraftPayload
                    .Predict(criteria.Rules, runSeed, slot, criteria.Characters[slot], criteria.UnlocksFor(slot),
                             criteria.IsMultiplayer, criteria.Ascension, prior,
                             criteria.AddedCardPoolsFor(slot))
                    .Select(reward => reward.Select(c => c.TypeName).ToArray())
                    .ToArray();
            return hands;
        }

        // Which map each act drew is known from act selection alone, three draws, so a boss or
        // event that map cannot produce rejects the seed before the ~400-draw run generation.
        // Only Act 1 has two candidates, so this only ever bites there — but that is half the
        // seeds, and it costs a lookup.
        bool MapsCouldSatisfy(ActDefinition[] acts)
        {
            // Only the "must have" side pre-filters. An excluded boss the map cannot produce
            // is trivially satisfied, so rejecting on it would throw away every valid seed.
            foreach (var want in criteria.Bosses)
                if (!want.Exclude && !acts[want.Act - 1].Bosses.Any(b => b.Name == want.Boss))
                    return false;

            foreach (var want in criteria.Events)
                if (!acts[want.Act - 1].Events.Contains(want.Event)
                    && !criteria.Rules.Acts.SharedEvents.Contains(want.Event)) return false;

            return true;
        }

        // Act criteria need the full run generated, which costs ~20x a Neow check, so this only
        // ever runs on seeds the (cheap) Neow, Act 1 and map filters already accepted. The acts
        // already selected for those checks are reused rather than rolled again.
        GeneratedRun? RunIfActsMatch(ulong runSeed, ActDefinition[]? acts)
        {
            if (!criteria.NeedsRun) return null;

            var run = RunGenerator.GenerateRun(
                criteria.Rules, runSeed, criteria.Unlocks, criteria.IsMultiplayer, criteria.Characters, acts,
                criteria.Ascension, criteria.NeedsShopRelics,
                playerUnlocks: criteria.PlayerUnlocks,
                withChestRelics: criteria.NeedsChestRelics,
                extraChestPicksBefore: criteria.ExtraChestPicks);

            // Shop relics come out of the bags, which are shuffled before act generation, so
            // they are already decided by the time we get here — and they are a plain lookup
            // rather than a scan, so test them ahead of everything else.
            foreach (var want in criteria.ShopRelicsWanted)
            {
                var slots = want.Slot >= 0
                    ? new[] { want.Slot }
                    : Enumerable.Range(0, playerCount).ToArray();

                bool ok = slots.Any(s =>
                    run.ShopRelic(s, want.Visit) is { } got &&
                    string.Equals(got.Slug, want.Relic, StringComparison.OrdinalIgnoreCase));
                if (!ok) return null;
            }

            // Chest relics, grouped by act. Asking for two relics in one act means two DIFFERENT
            // slots of that chest must supply them, so this is an assignment problem rather than
            // a test of each criterion on its own — see ChestSatisfies.
            if (criteria.ChestRelicsWanted.Count > 0)
            {
                if (run.Chests is null) return null;
                foreach (var byAct in criteria.ChestRelicsWanted.GroupBy(w => w.Act))
                {
                    if (byAct.Key < 1 || byAct.Key > run.Chests.Slots.Count) return null;
                    if (!ChestSatisfies(run.Chests.Slots[byAct.Key - 1], byAct.ToList())) return null;
                }
            }

            // Cheapest first: a boss is one string compare, an event a short prefix scan, and
            // an Ancient's offer is a fresh RNG chain per player.
            foreach (var want in criteria.Bosses)
            {
                bool present = run.Acts[want.Act - 1].Bosses.Any(b => b.Name == want.Boss);
                if (present == want.Exclude) return null;
            }

            foreach (var want in criteria.Events)
                if (!run.Acts[want.Act - 1].EventOrder.Take(want.WithinFirst).Contains(want.Event))
                    return null;

            foreach (var want in criteria.Ancients)
            {
                // Which act it turned up in matters: Darv's relic pool is gated on the act.
                int actIndex = -1;
                for (int i = 0; i < run.Acts.Count; i++)
                {
                    if (AncientOffers.TryParse(run.Acts[i].Ancient, out var a) && a == want.Ancient)
                    {
                        actIndex = i;
                        break;
                    }
                }
                if (actIndex < 0) return null;
                if (want.Relic is null) continue;

                // This criterion's own slot rule, falling back to the search-wide one.
                var rule = want.Requirement ?? criteria.Requirement;
                var slots = rule switch
                {
                    SlotRequirement.All => Enumerable.Range(0, playerCount).ToArray(),
                    SlotRequirement.Specific => (want.Requirement is null
                        ? criteria.RequiredSlots
                        : want.RequiredSlots ?? []).ToArray(),
                    _ => Array.Empty<int>(),
                };

                // Darv gates Pandora's Box on a modifier having cleared the deck, which is
                // the only place modifier identity reaches generation.
                var ctxA = new AncientContext
                {
                    Rules = criteria.Rules,
                    ActIndex = actIndex,
                    DeckClearedByModifier = RunModifiers.AnyClearsDeck(criteria.Modifiers),
                };
                bool ok = rule == SlotRequirement.Any
                    ? Enumerable.Range(0, playerCount).Any(s => SlotOffers(runSeed, s, want, ctxA))
                    : slots.Length > 0 && slots.All(s => SlotOffers(runSeed, s, want, ctxA));
                if (!ok) return null;
            }
            return run;
        }

        // A relic counts as offered if ANY branch produces it. Several Ancients gate a pool
        // on deck state we cannot know from the seed; treating those as misses would throw
        // away real hits. The CLI labels whether a hit is guaranteed or branch-dependent.
        bool SlotOffers(ulong runSeed, int slot, AncientCriterion want, AncientContext ctxA) =>
            AncientOffers.Branches(want.Ancient, runSeed, slot, ctxA)
                .Any(b => b.Offer.Options.Contains(want.Relic!, StringComparer.OrdinalIgnoreCase));

        // Four results of slack per requested hit, so producers rarely block on the consumer,
        // but clamped: a large --results would otherwise overflow int and hand BlockingCollection
        // a negative capacity, which throws before a single seed is scanned.
        int capacity = (int)Math.Clamp((long)Math.Max(maxResults, 1) * 4, 4L, 65_536L);
        var results = new BlockingCollection<SeedHit>(capacity);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        int found = 0;

        var producer = Task.Run(() =>
        {
            try
            {
                var options = new ParallelOptions
                {
                    CancellationToken = cts.Token,
                    MaxDegreeOfParallelism = Environment.ProcessorCount,
                };

                void Evaluate(ulong index)
                {
                    if (cts.IsCancellationRequested) return;

                    var seed = SeedCodec.FromIndex(index, criteria.SeedLength);
                    ulong runSeed = SeedCodec.RunSeed(seed);

                    // Cheapest filter first: act selection is three draws on its own RNG.
                    ActDefinition[]? acts = null;
                    if (criteria.Act1 is not null || criteria.NeedsRun)
                    {
                        acts = RunGenerator.SelectActs(criteria.Rules, runSeed, criteria.Unlocks, criteria.IsMultiplayer);
                        if (criteria.Act1 is not null
                            && !acts[0].Name.Equals(criteria.Act1, StringComparison.OrdinalIgnoreCase)) return;
                        if (!MapsCouldSatisfy(acts)) return;
                    }

                    if (!SpecializedMatches(runSeed)) return;
                    if (!AllStarMatches(runSeed)) return;
                    if (!DraftMatches(runSeed)) return;
                    if (!NeowMatches(runSeed)) return;
                    if (!CardsMatch(runSeed)) return;

                    var run = RunIfActsMatch(runSeed, acts);
                    if (criteria.NeedsRun && run is null) return;

                    results.Add(new SeedHit(
                        seed,
                        // A Custom run reaches none of Neow's own options, so there is no offer
                        // to report. See SeedHit.
                        criteria.Modifiers.Count > 0
                            ? Array.Empty<NeowOffer>()
                            : NeowGenerator.PredictAllOffers(runSeed, ctx),
                        run,
                        SpecializedFor(runSeed),
                        AllStarFor(runSeed),
                        DraftFor(runSeed)), cts.Token);
                    if (Interlocked.Increment(ref found) >= maxResults) cts.Cancel();
                }

                if (candidateIndices is null)
                {
                    // Counted per partition rather than per seed. Parallel.For hands each worker
                    // a chunk at a time, so the local total is folded in often enough to watch
                    // live while costing one interlocked add per chunk instead of per seed.
                    //
                    // Only this branch counts. When indices are supplied the scan happened
                    // somewhere else and already reported what it looked at; counting arrivals
                    // here would measure the pre-filter's OUTPUT and call it throughput.
                    Parallel.For(
                        0L, (long)count, options,
                        () => 0L,
                        (i, _, local) =>
                        {
                            Evaluate(startIndex + (ulong)i);
                            return local + 1;
                        },
                        local => progress?.Advance(local));
                }
                else
                {
                    Parallel.ForEach(candidateIndices, options, Evaluate);
                }
            }
            catch (OperationCanceledException) { /* expected on early exit */ }
            finally { results.CompleteAdding(); }
        }, CancellationToken.None);

        int emitted = 0;
        foreach (var hit in results.GetConsumingEnumerable())
        {
            yield return hit;
            if (++emitted >= maxResults) { cts.Cancel(); break; }
        }

        try { producer.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Rough expected match rate, for sizing a scan. Estimated by sampling rather than derived,
    /// because the positive pool's size varies with the curse rolled.
    ///
    /// With several Neow relics this samples the criteria TOGETHER rather than multiplying a
    /// rate per criterion. They are not independent — an offer holds three relics, so asking one
    /// player for two of them is a very different question from asking two players for one
    /// each — and a product would report the joint case as far rarer than it is.
    /// </summary>
    public static double MatchProbability(SearchCriteria criteria, int sampleSize = 20000)
    {
        // Act 1 is one of two candidates, and the roll is independent of everything else.
        double actFactor = criteria.Act1 is null ? 1.0 : 1.0 / criteria.Rules.Acts.ByIndex[0].Length;

        var plan = NeowPlan.Build(criteria);
        if (plan.IsEmpty) return actFactor;

        int hits = 0;
        for (ulong i = 0; i < (ulong)sampleSize; i++)
        {
            ulong runSeed = SeedCodec.RunSeed(SeedCodec.FromIndex(i * 2654435761uL));
            if (plan.Matches(runSeed)) hits++;
        }

        // Floored rather than allowed to be zero: this figure sizes a scan and divides into a
        // seed count, and a sample of 20k says nothing useful about a 1-in-a-billion search
        // beyond "rare".
        return actFactor * Math.Max(hits / (double)sampleSize, 1e-9);
    }

    /// <summary>
    /// Reject criteria that are malformed or that no seed could satisfy. Called by
    /// <see cref="Search"/>, and public so a caller can fail before printing a plan for a
    /// search that is about to be refused.
    /// </summary>
    public static void Validate(SearchCriteria c)
    {
        // Named by criterion rather than by flag: this runs in the web app as well as the CLI,
        // and a list of command-line switches is not an instruction anyone can follow there.
        // NeedsCharacters is deliberately not the test here: a Neow pick sets it without asking
        // anything of the seed, so a search carrying only picks would otherwise be accepted and
        // then match everything.
        if (c.NeowCriteria.Count == 0 && c.Act1 is null
            && !c.NeedsRun && c.Cards.Count == 0 && c.ShopRelicsWanted.Count == 0
            && c.Specialized.Count == 0
            && c.AllStar.Count == 0
            && c.Draft.Count == 0)
            throw new ArgumentException(
                "Nothing to search for. Set at least one criterion: a Neow relic, the Act 1 map, "
                + "an Ancient's offer, a boss, an event, a card reward, a shop relic, a "
                + "treasure chest or a Specialized starting card.");

        // A character the branch does not have has no pools to predict from. Main has no Fool.
        foreach (var ch in c.Characters.Concat(c.CharacterCardPools).Distinct())
            if (!c.Rules.Relics.Has(ch))
                throw new ArgumentException(
                    $"{c.Rules.Label} ({c.Rules.Version}) has no {ch}. Pick another character, "
                    + "or switch to the branch that has them.");

        if (c.Act1 is not null && !c.Rules.Acts.ByIndex[0].Any(a => a.Name.Equals(c.Act1, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(
                $"'{c.Act1}' is not an Act 1 map. Choose one of: " +
                string.Join(", ", c.Rules.Acts.ByIndex[0].Select(a => a.Name)));

        // A solo profile that has never seen a non-default Act 1 map is given that map outright,
        // so asking for the other one can never match.
        if (c.Act1 is not null && RunGenerator.ForcedCandidate(c.Rules, 0, c.Unlocks, c.IsMultiplayer) is var forcedAct1
            && forcedAct1 >= 0
            && !c.Rules.Acts.ByIndex[0][forcedAct1].Name.Equals(c.Act1, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(
                $"A solo run on this profile always starts on {c.Rules.Acts.ByIndex[0][forcedAct1].Name}: the game "
                + "hands you an act you have never played before it rolls, so Act 1 cannot be "
                + $"{c.Act1} until you have seen {c.Rules.Acts.ByIndex[0][forcedAct1].Name} once.");

        ValidateAncientActs(c);

        if (c.Ascension < 0 || c.Ascension > AscensionLevels.Max)
            throw new ArgumentException(
                $"ascension {c.Ascension} is not a level; use 0-{AscensionLevels.Max}.");

        if (c.NeedsCharacters && c.Characters.Count != c.PlayerCount)
            throw new ArgumentException(
                $"boss, event, card and Ancient criteria need --characters with exactly {c.PlayerCount} " +
                "entries (one per player, in lobby order), because generation depends on the " +
                "party and card rewards come out of each character's own pool.");

        ValidateModifierCriteria(c);
        ValidateActCriteria(c);
        ValidateCardCriteria(c);
        ValidateShopCriteria(c);
        ValidateChestCriteria(c);

        foreach (var a in c.Ancients)
        {
            if (a.Relic is null) continue;
            var pool = AncientOffers.AllRelics(a.Ancient);
            if (!pool.Contains(a.Relic, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException(
                    $"{a.Ancient} never offers '{AncientOffers.Display(a.Relic)}'. It can offer: " +
                    string.Join(", ", pool.Select(AncientOffers.Slug)));
        }

        foreach (var want in c.NeowCriteria)
        {
            var relic = want.Relic;

            if (!c.Context.IsAllowedForAnyone(relic))
                throw new ArgumentException(
                    $"'{relic.Name}' can never be offered under these settings " +
                    $"({c.PlayerCount} players, availability: {relic.Availability}).");

            // Availability can differ by player (Kaleidoscope needs every character unlocked,
            // and that is the offer owner's own unlocks), so a row that pins players has to be
            // offerable to each of them. "Any player" only needs the one above.
            if (want.Requirement != SlotRequirement.Any)
                foreach (var slot in want.ResolveSlots(c.PlayerCount))
                    if (slot >= 0 && slot < c.PlayerCount && !c.Context.IsAllowedFor(relic, slot))
                        throw new ArgumentException(
                            $"'{relic.Name}' can never be offered to P{slot + 1}: it needs every "
                            + "character unlocked, and that player's unlocks do not have them all.");

            if (want.Where == OfferSlot.CurseOnly && relic.Pool != NeowPool.Curse)
                throw new ArgumentException($"'{relic.Name}' is not a curse-branch relic.");

            if (want.Where == OfferSlot.PositiveOnly && relic.Pool == NeowPool.Curse)
                throw new ArgumentException($"'{relic.Name}' is only ever offered as the curse option.");

            if (want.Requirement == SlotRequirement.Specific)
                foreach (var slot in want.RequiredSlots ?? [])
                    if (slot < 0 || slot >= c.PlayerCount)
                        throw new ArgumentException(
                            $"'{relic.Name}' is required for P{slot + 1}, but the lobby has " +
                            $"{c.PlayerCount} player{(c.PlayerCount == 1 ? "" : "s")}.");
        }

        ValidateNeowCombinations(c);
        ValidateNeowPayloads(c);
    }

    /// <summary>
    /// Rejects payload and pick requests that no run could produce.
    ///
    /// Payloads are the narrowest thing this tool predicts: two relics, a fixed count each, and
    /// a pool of nothing but that character's rares. Every way of getting it wrong is therefore
    /// something the user can be told precisely, rather than left to discover as a search that
    /// finds nothing.
    /// </summary>
    /// <summary>
    /// What a Draft search cannot coherently ask for. Ten rewards means at most ten cards a
    /// player, and unlike AllStar the cards come from the character's own pool, widened by
    /// CharacterCards exactly as a fight reward is.
    /// </summary>
    private static void ValidateDraftCriteria(SearchCriteria c)
    {
        if (c.Draft.Count == 0) return;

        if (!c.Modifiers.Contains(RunModifier.Draft))
            throw new ArgumentException(
                "Drafting a card needs the Draft modifier ticked on. Enable it, or drop the cards.");

        if (c.Characters.Count != c.PlayerCount)
            throw new ArgumentException(
                "Draft needs a character for every player, because it offers cards from that "
                + "player's own pool.");

        foreach (var want in c.Draft)
        {
            if (want.Slot >= c.PlayerCount)
                throw new ArgumentException(
                    $"P{want.Slot + 1} is not in a {c.PlayerCount}-player lobby.");

            var slots = want.Slot < 0 ? Enumerable.Range(0, c.PlayerCount) : [want.Slot];
            if (slots.Any(s => CardCatalog
                    .Offerable(c.Rules, c.Characters[s], c.UnlocksFor(s), c.IsMultiplayer, c.AddedCardPoolsFor(s))
                    .Any(e => e.TypeName == want.Card)))
                continue;

            throw new ArgumentException(
                $"{CardCatalog.Display(want.Card)} is not in "
                + (want.Slot < 0 ? "any of the party's pools" : $"the {c.Characters[want.Slot]}'s pool")
                + ", so Draft cannot offer it.");
        }

        foreach (var group in c.Draft.GroupBy(w => w.Slot))
        {
            if (group.Count() <= DraftPayload.Rewards) continue;

            throw new ArgumentException(
                $"Draft offers {DraftPayload.Rewards} rewards and one card is taken from each, so "
                + $"{(group.Key < 0 ? "a player" : $"P{group.Key + 1}")} cannot come away with "
                + $"{group.Count()} named cards. Ask for ten or fewer.");
        }
    }

    /// <summary>
    /// The four ways an AllStar search can be incoherent. The interesting one is the last: five
    /// cards is the whole hand, so a sixth ask can never be met.
    /// </summary>
    private static void ValidateAllStarCriteria(SearchCriteria c)
    {
        if (c.AllStar.Count == 0) return;

        if (!c.Modifiers.Contains(RunModifier.AllStar))
            throw new ArgumentException(
                "Cards from AllStar only exist with that modifier ticked on. Enable it, or drop "
                + "the cards.");

        if (c.AllStarPriorDraws() is null)
            throw new ArgumentException(
                "AllStar cannot be predicted alongside Sealed Deck. Sealed Deck takes its Neow "
                + "option first and its thirty cards move the card rarity counter, so where "
                + "AllStar lands in the stream is not knowable from the seed alone.");

        // The colourless pool, which is the same for everyone: no character to check against,
        // unlike every other card criterion here.
        var pool = AllStarPayload.Pool(c.Rules, c.Unlocks, c.IsMultiplayer);
        foreach (var want in c.AllStar)
        {
            if (want.Slot >= c.PlayerCount)
                throw new ArgumentException(
                    $"P{want.Slot + 1} is not in a {c.PlayerCount}-player lobby.");

            if (!pool.Any(e => e.TypeName == want.Card))
                throw new ArgumentException(
                    $"{CardCatalog.Display(want.Card)} is not in the colourless pool, which is "
                    + "where AllStar draws from. It gives colourless cards only, whoever is playing.");
        }

        foreach (var group in c.AllStar.GroupBy(w => w.Slot))
        {
            if (group.Count() <= AllStarPayload.Cards) continue;

            throw new ArgumentException(
                $"AllStar hands out {AllStarPayload.Cards} cards, so it cannot give "
                + $"{(group.Key < 0 ? "a player" : $"P{group.Key + 1}")} {group.Count()} named "
                + "ones. Ask for five or fewer.");
        }
    }

    /// <summary>
    /// The three ways a Specialized search can be incoherent, each said as the thing the user
    /// has to change rather than as a rule number.
    /// </summary>
    private static void ValidateModifierCriteria(SearchCriteria c)
    {
        if (c.Modifiers.Count > 0 && c.NeowCriteria.Count > 0)
            throw new ArgumentException(
                "A Custom run has no Neow offer to search for. Any modifier at all replaces "
                + "Neow's three options with one forced option per modifier, so a Neow relic and "
                + "a run modifier can never both be satisfied. Drop one of them.");

        // A pick names one of Neow's own options, which a Custom run never reaches.
        if (c.Modifiers.Count > 0 && c.NeowPicks.Count > 0)
            throw new ArgumentException(
                "A Custom run has no Neow options to take, so there is no pick to assume. "
                + "Remove the assumed pick, or the modifier.");

        // Every modifier's forced option draws off the same stream the fight rewards come from,
        // so a cost we cannot count is a card reward we cannot predict either.
        if (c.Cards.Count > 0 && c.ModifierRewardDraws() is null)
            throw new ArgumentException(
                "Card rewards cannot be predicted alongside Sealed Deck. It hands out cards off "
                + "the same stream the fight rewards come from, and its rolls move the card "
                + "rarity counter as well as the stream position, so every later card shifts by "
                + "an amount a draw count cannot express.");

        // CharacterCards is five tickboxes sharing one enum value, so the two halves of it live
        // in different fields and could disagree. Either disagreement would read a card pool the
        // run does not have, which is worse than a refusal: the search would match on a card
        // that is never offered.
        if (c.CharacterCardPools.Count > 0 && !c.Modifiers.Contains(RunModifier.CharacterCards))
            throw new ArgumentException(
                "Adding another character's cards is the CharacterCards modifier, so it has to "
                + "be ticked on. Enable it, or drop the added characters.");

        if (c.Modifiers.Contains(RunModifier.CharacterCards) && c.CharacterCardPools.Count == 0)
            throw new ArgumentException(
                "CharacterCards is one tickbox per character, so it needs to say whose cards are "
                + "added. Name at least one character, or drop the modifier.");

        ValidateAllStarCriteria(c);
        ValidateDraftCriteria(c);

        if (c.Specialized.Count == 0) return;

        if (!c.Modifiers.Contains(RunModifier.Specialized))
            throw new ArgumentException(
                "A starting card only exists with the Specialized modifier ticked on. Enable it, "
                + "or drop the starting card.");

        if (c.SpecializedPriorDraws() is null)
            throw new ArgumentException(
                "Specialized cannot be predicted alongside Sealed Deck. It takes its Neow option "
                + "first and its rolls move the card rarity counter, so where Specialized lands "
                + "in the stream is not knowable from the seed alone.");

        foreach (var want in c.Specialized)
        {
            if (want.Slot >= c.PlayerCount)
                throw new ArgumentException(
                    $"P{want.Slot + 1} is not in a {c.PlayerCount}-player lobby.");

            var slots = want.Slot >= 0
                ? new[] { want.Slot }
                : Enumerable.Range(0, c.PlayerCount).ToArray();

            foreach (int slot in slots)
            {
                if (slot >= c.Characters.Count) continue;
                var pool = SpecializedPayload.Pool(c.Rules, c.Characters[slot], c.UnlocksFor(slot), c.IsMultiplayer);
                if (pool.Any(e => e.TypeName == want.Card)) continue;

                // "Any player" is only impossible when NOBODY could be given it, so keep
                // looking before rejecting.
                if (want.Slot < 0 && slots.Any(o => o != slot && o < c.Characters.Count
                        && SpecializedPayload.Pool(c.Rules, c.Characters[o], c.UnlocksFor(o), c.IsMultiplayer)
                            .Any(e => e.TypeName == want.Card)))
                    break;

                throw new ArgumentException(
                    $"Specialized can never hand {CardCatalog.Display(want.Card)} to "
                    + (want.Slot < 0 ? "anyone in this lobby" : $"P{want.Slot + 1}")
                    + ". It draws from that player's own pool, and only Common, Uncommon and "
                    + "Rare cards are reachable.");
            }
        }
    }

    private static void ValidateNeowRelicPayloads(SearchCriteria c)
    {
        foreach (var want in c.NeowCriteria)
        {
            if (want.Relics.Count == 0 && want.PayloadCurse is null) continue;

            var shape = NeowRelicPayload.ShapeOf(want.Relic.Slug);
            if (shape == RelicPayloadShape.None)
                throw new ArgumentException(
                    $"{want.Relic.Name} does not hand out relics this tool can name. Only Small "
                    + "Capsule, Large Capsule and Neow's Bones do.");

            if (want.PayloadCurse is { } curse)
            {
                if (shape != RelicPayloadShape.Bones)
                    throw new ArgumentException($"{want.Relic.Name} adds no curse; only Neow's Bones does.");
                if (NeowRelicPayload.FindCurse(curse) is null)
                    throw new ArgumentException(
                        $"Neow's Bones never adds {curse}. It picks from "
                        + string.Join(", ", NeowRelicPayload.BonesCursePool) + ".");
            }

            // On main the curse is only promised when the Bones relics themselves cannot draw
            // from Niche first, so asking for one of those AND the curse can never be satisfied.
            if (want.PayloadCurse is not null
                && want.Relics.FirstOrDefault(r => NeowRelicPayload.MovesCurse(c.Rules, r)) is { } mover)
                throw new ArgumentException(
                    $"{NeowRelicPayload.Display(mover)} can draw from the same stream as the curse when "
                    + "it is claimed, so the curse cannot be promised alongside it on main. Ask for one "
                    + "or the other.");

            int capacity = NeowRelicPayload.RelicCount(want.Relic.Slug);
            if (want.Relics.Count > capacity)
                throw new ArgumentException(
                    $"{want.Relic.Name} hands out {capacity} relic{(capacity == 1 ? "" : "s")}, so it "
                    + $"cannot give all {want.Relics.Count} of those.");
            if (want.Relics.Distinct().Count() < want.Relics.Count)
                throw new ArgumentException($"{want.Relic.Name} cannot hand out the same relic twice.");

            var slots = want.Requirement == SlotRequirement.Any
                ? Enumerable.Range(0, c.PlayerCount).ToList()
                : want.ResolveSlots(c.PlayerCount).ToList();
            bool everySlot = want.Requirement != SlotRequirement.Any;

            foreach (var relic in want.Relics)
            {
                bool Holds(int s) => s < c.Characters.Count && (shape == RelicPayloadShape.Capsule
                    ? NeowRelicPayload.CapsuleOfferable(c.Rules, c.Characters, c.Unlocks, c.PlayerUnlocks, s)
                        .Any(r => r.Slug == relic)
                    : NeowRelicPayload.BonesList(s, c.Context).Any(r => r.Slug == relic));

                bool reachable = everySlot ? slots.Count > 0 && slots.All(Holds) : slots.Any(Holds);
                if (reachable) continue;

                throw new ArgumentException(shape == RelicPayloadShape.Capsule
                    ? $"A capsule pulls Common, Uncommon and Rare relics from that player's own bag, "
                      + $"and {ShopRelics.TitleCase(relic)} is not in "
                      + (everySlot ? "every named player's" : "anyone's") + " bag in this lobby."
                    : $"Neow's Bones deals from Neow's own options, and {NeowRelics.Find(relic)?.Name ?? relic} "
                      + "is not one this lobby can be dealt.");
            }
        }
    }

    private static void ValidateNeowPayloads(SearchCriteria c)
    {
        ValidateNeowRelicPayloads(c);

        foreach (var want in c.NeowCriteria)
        {
            if (want.Cards.Count == 0) continue;

            int capacity = NeowCardPayload.CardCount(want.Relic.Slug);
            if (capacity == 0)
                throw new ArgumentException(
                    $"{want.Relic.Name} does not hand out cards this tool can name. Only "
                    + string.Join(", ", NeowCardPayload.Predictable.Select(s => NeowRelics.Find(s)!.Name))
                    + " do.");

            // Scroll Boxes offers six but hands over one BUNDLE, so what a player can come away
            // with is three, and the bundle's own shape caps it further: two commons and one
            // uncommon. Refusing here beats scanning forever for something no seed can produce,
            // which is what asking for three commons used to do.
            if (NeowCardPayload.ShapeOf(want.Relic.Slug) == PayloadShape.ScrollBoxes)
            {
                if (want.Cards.Count > NeowCardPayload.BundleSize)
                    throw new ArgumentException(
                        $"{want.Relic.Name} offers two bundles of {NeowCardPayload.BundleSize} and you "
                        + $"keep one bundle, so {want.Cards.Count} cards cannot all be taken. Name "
                        + $"{NeowCardPayload.BundleSize} or fewer, and they have to share a bundle.");

                // Rarity is a property of the card, so any slot's pool answers this.
                var shape = want.ResolveSlots(c.PlayerCount)
                    .Concat(Enumerable.Range(0, c.PlayerCount))
                    .Where(s => s < c.Characters.Count)
                    .Select(s => NeowCardPayload.Offerable(
                        c.Rules, c.Characters[s], want.Relic.Slug, c.UnlocksFor(s), c.IsMultiplayer).ToList())
                    .FirstOrDefault();

                if (shape is not null)
                {
                    int commons = want.Cards.Count(x =>
                        shape.Any(e => e.TypeName == x && e.Rarity == CardRarity.Common));
                    int uncommons = want.Cards.Count(x =>
                        shape.Any(e => e.TypeName == x && e.Rarity == CardRarity.Uncommon));

                    if (commons > NeowCardPayload.BundleSize - 1)
                        throw new ArgumentException(
                            $"A {want.Relic.Name} bundle is {NeowCardPayload.BundleSize - 1} commons "
                            + $"and one uncommon, so it cannot hold {commons} commons.");

                    if (uncommons > 1)
                        throw new ArgumentException(
                            $"A {want.Relic.Name} bundle holds one uncommon, so it cannot hold "
                            + $"{uncommons}.");
                }
            }
            else if (want.Cards.Count > capacity)
                throw new ArgumentException(
                    $"{want.Relic.Name} hands out {capacity} card{(capacity == 1 ? "" : "s")}, so it "
                    + $"cannot give all {want.Cards.Count} of those at once.");

            var dupes = want.Cards.GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (dupes.Count > 0)
                throw new ArgumentException(
                    $"{want.Relic.Name} cannot give two of {CardCatalog.Display(dupes[0])}: each pick "
                    + "is blacklisted from the ones after it.");

            // Whose pool has to hold the card, and how many of them. "For any player" needs
            // somebody in the party who could be handed it; a row that pins slots needs EVERY
            // one of them, because it asks the same thing of each. Rare pools differ by
            // character, so "for every player" is where an impossible ask usually comes from.
            var slots = want.Requirement == SlotRequirement.Any
                ? Enumerable.Range(0, c.PlayerCount).ToList()
                : want.ResolveSlots(c.PlayerCount).ToList();
            bool everySlot = want.Requirement != SlotRequirement.Any;

            foreach (var card in want.Cards)
            {
                bool Holds(int s, Func<Character, UnlockState?, IEnumerable<CardEntry>> pool) =>
                    s < c.Characters.Count && pool(c.Characters[s], c.UnlocksFor(s)).Any(e => e.TypeName == card);

                bool reachable = everySlot
                    ? slots.Count > 0 && slots.All(s => Holds(s, (ch, u) =>
                        NeowCardPayload.Offerable(c.Rules, ch, want.Relic.Slug, u, c.IsMultiplayer)))
                    : slots.Any(s => Holds(s, (ch, u) =>
                        NeowCardPayload.Offerable(c.Rules, ch, want.Relic.Slug, u, c.IsMultiplayer)));
                if (reachable) continue;

                // Split apart because the two are different mistakes: a card from the wrong
                // character's pool, and a card of the wrong rarity entirely.
                //
                // Deliberately the character's OWN pool, with no CharacterCards widening. Two
                // independent reasons, either of which is enough: a Custom run has no Neow offer
                // for a scroll to be taken from, and even when one is obtained its
                // CardCreationOptions never set the IsCardReward flag that CharacterCards
                // requires, so its payload reads the player's own pool whatever is ticked.
                bool inSomePool = slots.Any(s => Holds(s, (ch, u) => CardCatalog.Offerable(c.Rules, ch, u, c.IsMultiplayer)));

                // What the relic draws differs by shape, so the "wrong rarity" half has to
                // name the right thing: rares for the scrolls, multiplayer-only cards for
                // Massive Scroll, commons and uncommons for Scroll Boxes.
                string draws = NeowCardPayload.ShapeOf(want.Relic.Slug) switch
                {
                    PayloadShape.MassiveScroll => "multiplayer-only cards",
                    PayloadShape.ScrollBoxes => "commons and uncommons",
                    PayloadShape.LeadPaperweight => "colourless cards",
                    _ => "Rares",
                };

                throw new ArgumentException(inSomePool && !everySlot
                    ? $"{want.Relic.Name} only ever gives {draws}, and {CardCatalog.Display(card)} is not one."
                    : $"{CardCatalog.Display(card)} is not in the {draws} pool of "
                      + (want.Requirement == SlotRequirement.Any
                            ? "anyone in this party"
                            : string.Join(" and ", slots.Select(x => $"P{x + 1} ({(x < c.Characters.Count ? c.Characters[x].ToString() : "?")})")))
                      + ", so no seed can hand it over.");
            }
        }

        foreach (var pick in c.NeowPicks)
        {
            if (pick.Slot < 0 || pick.Slot >= c.PlayerCount)
                throw new ArgumentException(
                    $"a Neow pick names P{pick.Slot + 1}, but the lobby has {c.PlayerCount} players.");

            _ = NeowRelics.Find(pick.RelicSlug)
                ?? throw new ArgumentException($"'{pick.RelicSlug}' is not a relic Neow offers.");
        }

        foreach (var group in c.NeowPicks.GroupBy(p => p.Slot).Where(g => g.Count() > 1))
            throw new ArgumentException(
                $"P{group.Key + 1} has {group.Count()} Neow picks. A player takes one option.");

        // A criterion that names a payload has already said which relic that player takes, so a
        // pick naming a different one is two contradictory claims about the same stream.
        foreach (var want in c.NeowCriteria)
        {
            if (!want.HasPayload || want.Requirement == SlotRequirement.Any) continue;
            foreach (var slot in want.ResolveSlots(c.PlayerCount))
                foreach (var pick in c.NeowPicks)
                    if (pick.Slot == slot && !string.Equals(pick.RelicSlug, want.Relic.Slug, StringComparison.Ordinal))
                        throw new ArgumentException(
                            $"P{slot + 1} cannot both take {NeowRelics.Find(pick.RelicSlug)?.Name ?? pick.RelicSlug} "
                            + $"and be handed cards by {want.Relic.Name}: naming the cards a relic gives "
                            + "says that player took it.");
        }
    }

    /// <summary>
    /// Rejects Neow demands that no single offer could ever satisfy, rather than scanning
    /// forever for one. This only became reachable when Neow took a list of relics: one relic
    /// can always be offered to somebody, but two aimed at the same player can contradict.
    ///
    /// Only criteria that PIN a slot are considered. <see cref="SlotRequirement.Any"/> asks for
    /// somebody in the lobby, so it can move to whichever player is free and constrains nothing.
    /// </summary>
    private static void ValidateNeowCombinations(SearchCriteria c)
    {
        var bySlot = new Dictionary<int, List<NeowRelic>>();
        foreach (var want in c.NeowCriteria)
        {
            if (want.Requirement == SlotRequirement.Any) continue;
            foreach (var slot in want.ResolveSlots(c.PlayerCount))
            {
                var list = bySlot.TryGetValue(slot, out var existing) ? existing : bySlot[slot] = [];
                if (!list.Contains(want.Relic)) list.Add(want.Relic);
            }
        }

        foreach (var (slot, relics) in bySlot)
        {
            string who = $"P{slot + 1}";

            // An offer is exactly one curse and two positives, so the shape alone rules some
            // asks out before any seed is looked at.
            var curses = relics.Where(r => r.Pool == NeowPool.Curse).ToList();
            if (curses.Count > 1)
                throw new ArgumentException(
                    $"{who} cannot be offered {Join(curses)} at once: Neow offers exactly one " +
                    "curse-branch relic per player, so only one of those can be in an offer.");

            var positives = relics.Where(r => r.Pool != NeowPool.Curse).ToList();
            if (positives.Count > 2)
                throw new ArgumentException(
                    $"{who} cannot be offered {Join(positives)} at once: Neow offers exactly two " +
                    "positive options per player.");

            // Exactly one of each coin-flip pair is ever added to the pool.
            foreach (var relic in positives)
                if (NeowRelics.CoinFlipPartner(relic) is { } partner && positives.Contains(partner))
                    throw new ArgumentException(
                        $"{who} cannot be offered both {relic.Name} and {partner.Name}: Neow flips " +
                        "a coin between those two, so exactly one of them enters the pool.");

            // Taking a curse removes its counterpart from the positive pool outright.
            foreach (var curse in curses)
            {
                if (!NeowRelics.Counterparts.TryGetValue(curse.Slug, out var counterparts)) continue;
                foreach (var blocked in positives)
                    if (counterparts.Contains(blocked.Slug, StringComparer.Ordinal))
                        throw new ArgumentException(
                            $"{who} cannot be offered both {curse.Name} and {blocked.Name}: " +
                            $"{curse.Name} removes {blocked.Name} from the positive pool.");
            }
        }

        static string Join(IEnumerable<NeowRelic> relics) =>
            string.Join(" and ", relics.Select(r => r.Name));
    }

    /// <summary>
    /// Whether one chest can satisfy every relic asked of it, each from a DIFFERENT slot — the
    /// chest holds one relic per player, so "Vajra and War Paint in Act 2" needs both to be there
    /// at once rather than either one twice.
    ///
    /// The tolerance is a claim about the RUN, not about a relic: it says how far the shared bag
    /// had already been drained when the party reached this chest. So it is chosen ONCE here and
    /// every want is tested against that one choice, rather than each want picking the drain
    /// count that happens to suit it. Testing them separately accepts contradictions — two relics
    /// that are each reachable, at drain counts that cannot both be true of the same run, and so
    /// can never share a chest.
    ///
    /// One count per RARITY rather than one for the whole chest, because the deques drain
    /// independently: a run that lost two Commons to elite rewards need not have lost a single
    /// Rare. Slots sharing a rarity DO shift together, and each slot's own candidate list already
    /// has the earlier slots' pulls removed, so the same index reads correctly across all of them.
    ///
    /// Cost is (max tolerance + 1) ^ (distinct rarities in the chest), which is 1 for the default
    /// tolerance of 0 and at most a few dozen otherwise, against at most four slots.
    /// </summary>
    private static bool ChestSatisfies(IReadOnlyList<ChestSlot> slots, IReadOnlyList<ChestRelicCriterion> wants)
    {
        if (wants.Count > slots.Count) return false;

        // Folded to one number for the chest. A per-relic tolerance is not expressible against a
        // single drain count, and the highest is the permissive reading of a mixed request.
        int max = 0;
        foreach (var w in wants) max = Math.Max(max, w.Tolerance);

        var rarities = new List<string>(3);
        foreach (var s in slots)
            if (!rarities.Contains(s.Rarity)) rarities.Add(s.Rarity);

        // Odometer over one drain count per rarity, every combination up to `max`.
        var drained = new int[rarities.Count];
        while (true)
        {
            if (SatisfiedAt(slots, wants, rarities, drained)) return true;

            int k = 0;
            while (k < drained.Length && ++drained[k] > max) drained[k++] = 0;
            if (k == drained.Length) return false;
        }
    }

    /// <summary>
    /// Whether the wants are all met with the drain counts fixed. Each slot now holds exactly ONE
    /// relic, so this is multiset containment and a greedy walk is sufficient: slots holding the
    /// same relic are interchangeable, and slots holding a different one can never help.
    /// </summary>
    private static bool SatisfiedAt(
        IReadOnlyList<ChestSlot> slots, IReadOnlyList<ChestRelicCriterion> wants,
        List<string> rarities, int[] drained)
    {
        Span<bool> used = stackalloc bool[slots.Count];

        foreach (var want in wants)
        {
            bool matched = false;
            for (int s = 0; s < slots.Count && !matched; s++)
            {
                if (used[s]) continue;
                if (slots[s].At(drained[rarities.IndexOf(slots[s].Rarity)])?.Slug != want.Relic) continue;
                used[s] = true;
                matched = true;
            }
            if (!matched) return false;
        }
        return true;
    }

    /// <summary>
    /// Rejects chest requests no seed can satisfy: a relic that a chest can never hold (Shop
    /// rarity, or a character's own relic — chests draw from the shared bag only), and asking a
    /// single chest for more relics than it has slots.
    /// </summary>
    private static void ValidateChestCriteria(SearchCriteria c)
    {
        foreach (var want in c.ChestRelicsWanted)
        {
            if (ChestRelics.Find(c.Rules, want.Relic) is null)
                throw new ArgumentException(
                    $"'{want.Relic}' is not a relic a treasure chest can offer. Chests roll "
                    + "Common, Uncommon or Rare from the SHARED pool, so Shop relics and each "
                    + "character's own relics can never appear in one.");

            if (want.Act < 1 || want.Act > 3)
                throw new ArgumentException($"act must be 1, 2 or 3; got {want.Act}.");

            if (want.Tolerance < 0)
                throw new ArgumentException("chest tolerance cannot be negative.");
        }

        foreach (var byAct in c.ChestRelicsWanted.GroupBy(w => w.Act))
        {
            if (byAct.Count() > c.PlayerCount)
                throw new ArgumentException(
                    $"Act {byAct.Key}'s chest holds one relic per player, so a {c.PlayerCount}-player "
                    + $"lobby cannot have {byAct.Count()} named relics in it.");

            var dupes = byAct.GroupBy(w => w.Relic).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (dupes.Count > 0)
                throw new ArgumentException(
                    $"Act {byAct.Key}'s chest cannot hold two of {ChestRelics.Display(dupes[0])}: "
                    + "each relic is pulled out of the shared bag for good.");
        }
    }

    /// <summary>
    /// Rejects shop requests no seed can satisfy. Two ways that happens, and both would
    /// otherwise scan forever: a relic that is not Shop rarity at all (it will never reach that
    /// slot, whatever else is true of the seed), and a character's own shop relic asked of a
    /// player who is not that character.
    /// </summary>
    private static void ValidateShopCriteria(SearchCriteria c)
    {
        foreach (var want in c.ShopRelicsWanted)
        {
            var relic = ShopRelics.Find(c.Rules, want.Relic);
            if (relic is null)
                throw new ArgumentException(
                    $"'{want.Relic}' is not a shop relic. Only RelicRarity.Shop relics reach the "
                    + "third slot; the other two slots roll a rarity that depends on run state and "
                    + "cannot be searched. Choose one of: "
                    + string.Join(", ", ShopRelics.All(c.Rules).Select(r => r.Slug)));

            if (want.Visit < 0)
                throw new ArgumentException("shop visit must be 1 or higher.");

            if (want.Slot >= c.PlayerCount)
                throw new ArgumentException(
                    $"P{want.Slot + 1} is not in a {c.PlayerCount}-player lobby.");

            // A character's own shop relic is only in that character's bag.
            var owner = ShopRelics.OwnerOf(c.Rules, want.Relic);
            if (owner is null) continue;

            if (want.Slot >= 0)
            {
                if (want.Slot < c.Characters.Count && c.Characters[want.Slot] != owner)
                    throw new ArgumentException(
                        $"{ShopRelics.Display(want.Relic)} is {owner}'s own relic, so it can only "
                        + $"appear in {owner}'s shop. P{want.Slot + 1} is playing {c.Characters[want.Slot]}.");
            }
            else if (c.Characters.Count > 0 && !c.Characters.Contains(owner.Value))
            {
                throw new ArgumentException(
                    $"{ShopRelics.Display(want.Relic)} is {owner}'s own relic, and nobody in this "
                    + "party is playing them.");
            }
        }
    }

    /// <summary>
    /// Rejects boss and event requirements that no seed can satisfy, so an impossible search
    /// says so at once instead of scanning millions of seeds and reporting nothing found.
    ///
    /// Act 1 is where this earns its keep, because it is the only act with a choice of map and
    /// the two maps share neither their bosses nor most of their events. Asking for the
    /// Overgrowth's boss alongside an Underdocks event is a search with no answers, and the
    /// map filter would quietly reject every seed rather than say so.
    /// </summary>
    private static void ValidateActCriteria(SearchCriteria c)
    {
        foreach (var want in c.Bosses)
            if (!ActCatalog.Bosses(c.Rules, want.Act).Any(b => b.TypeName == want.Boss))
                throw new ArgumentException(
                    $"Act {want.Act} never ends with '{ActCatalog.Display(want.Boss)}'. It can be: " +
                    string.Join(", ", ActCatalog.Bosses(c.Rules, want.Act).Select(b => ActCatalog.Slug(b.TypeName))));

        foreach (var want in c.Events)
        {
            if (want.WithinFirst < 1)
                throw new ArgumentException(
                    $"an event has to be within at least the first 1 of the order, got {want.WithinFirst}.");

            if (!ActCatalog.EventNames(c.Rules, want.Act).Contains(want.Event))
                throw new ArgumentException(
                    $"Act {want.Act} never offers '{ActCatalog.Display(want.Event)}'. It can offer: " +
                    string.Join(", ", ActCatalog.EventNames(c.Rules, want.Act).Select(ActCatalog.Slug)));
        }

        // Each act's criteria have to fit on ONE of its maps — checking them one at a time
        // would pass a boss and an event that are individually reachable but never together.
        int lastAct = c.Rules.Acts.ByIndex.Length;
        foreach (var act in ActCatalog.ActNumbers(c.Rules))
        {
            var bosses = c.Bosses.Where(b => b.Act == act).ToList();
            var events = c.Events.Where(e => e.Act == act).ToList();
            if (bosses.Count == 0 && events.Count == 0) continue;

            // How many bosses this act will actually have: two on the final act at A10+.
            int slots = act == lastAct && c.Ascension >= AscensionLevels.DoubleBoss ? 2 : 1;
            var include = bosses.Where(b => !b.Exclude).Select(b => b.Boss).Distinct().ToList();
            var exclude = bosses.Where(b => b.Exclude).Select(b => b.Boss).ToHashSet();

            if (include.Intersect(exclude).FirstOrDefault() is { } both)
                throw new ArgumentException(
                    $"Act {act} cannot both have and not have {ActCatalog.Display(both)}.");

            if (include.Count > slots)
                throw new ArgumentException(slots == 1
                    ? $"Act {act} has one boss, so it cannot be all of " +
                      $"{string.Join(", ", include.Select(ActCatalog.Display))}. " +
                      "Double Boss (Ascension 10) gives the final act two."
                    : $"Act {act} has {slots} bosses, so it cannot be all {include.Count} of those.");

            // Maps this act could draw, once the Act 1 choice and any solo forced act are honoured.
            int forced = RunGenerator.ForcedCandidate(c.Rules, act - 1, c.Unlocks, c.IsMultiplayer);
            var maps = c.Rules.Acts.ByIndex[act - 1]
                .Where((m, j) => forced < 0 || j == forced)
                .Where(m => act != 1 || c.Act1 is null || m.Name.Equals(c.Act1, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // Excluding more bosses than the act can spare leaves it nothing to draw. Worth
            // its own message: it is arithmetic about one act, not a map mismatch.
            if (exclude.Count > 0 && maps.All(m => m.Bosses.Count(x => !exclude.Contains(x.Name)) < slots))
                throw new ArgumentException(
                    $"Act {act} draws {slots} boss{(slots == 1 ? "" : "es")} from {maps[0].Bosses.Count()}, " +
                    $"so ruling out {string.Join(", ", exclude.Select(ActCatalog.Display))} leaves too few.");

            var fitting = maps
                .Where(m => include.All(b => m.Bosses.Any(x => x.Name == b)))
                .Where(m => m.Bosses.Count(x => !exclude.Contains(x.Name)) >= slots)
                .Where(m => events.All(e => m.Events.Contains(e.Event) || c.Rules.Acts.SharedEvents.Contains(e.Event)))
                .ToList();

            if (fitting.Count > 0) continue;

            var asked = include.Select(ActCatalog.Display)
                .Concat(exclude.Select(b => "not " + ActCatalog.Display(b)))
                .Concat(events.Select(e => ActCatalog.Display(e.Event)));
            var pinned = (act == 1 && c.Act1 is not null) || forced >= 0 ? maps[0].Name : null;
            throw new ArgumentException(
                $"no Act {act} map has all of {string.Join(", ", asked)}" +
                (pinned is null ? "" : $" on the {pinned}") + ", so no seed can match." +
                (act == 1 ? " Act 1's two maps share neither bosses nor most events." : ""));
        }
    }

    /// <summary>
    /// Every act has exactly one Ancient, so two different Ancients that can only open the same
    /// act can never appear together. Darv can open Act 2 or Act 3, which makes this an assignment
    /// rather than a clash check: Darv beside Orobas is fine (Darv takes Act 3), Darv beside
    /// Orobas and Vakuu is not. Two rows naming the SAME Ancient are fine, since one Ancient can
    /// answer both.
    /// </summary>
    private static void ValidateAncientActs(SearchCriteria c)
    {
        var distinct = c.Ancients.Select(a => a.Ancient).Distinct().ToList();
        if (distinct.Count < 2) return;

        List<int> ActsOf(Ancient ancient)
        {
            var name = ancient.ToString();
            var acts = new List<int>();
            for (int i = 0; i < c.Rules.Acts.ByIndex.Length; i++)
            {
                // Shared Ancients are handed to every act after the first.
                bool own = c.Rules.Acts.ByIndex[i].Any(d => d.Ancients.Contains(name, StringComparer.OrdinalIgnoreCase));
                bool shared = i > 0 && c.Rules.Acts.SharedAncients.Contains(name, StringComparer.OrdinalIgnoreCase);
                if (own || shared) acts.Add(i + 1);
            }
            return acts;
        }

        var options = distinct.Select(ActsOf).ToList();
        bool Place(int i, int usedMask)
        {
            if (i == options.Count) return true;
            foreach (int act in options[i])
                if ((usedMask & (1 << act)) == 0 && Place(i + 1, usedMask | (1 << act))) return true;
            return false;
        }

        if (!Place(0, 0))
            throw new ArgumentException(
                $"{string.Join(" and ", distinct)} cannot all appear in one run. Each act opens with "
                + "exactly one Ancient, and there are not enough acts for these to have one each.");
    }

    /// <summary>
    /// Rejects card requirements no seed can satisfy. Two shapes of impossible:
    /// a card the slot's character does not have, and more than three cards asked of one slot
    /// when a reward only ever offers three.
    /// </summary>
    private static void ValidateCardCriteria(SearchCriteria c)
    {
        foreach (var want in c.Cards)
        {
            if (want.Slot >= c.PlayerCount)
                throw new ArgumentException(
                    $"there is no P{want.Slot + 1} in a {c.PlayerCount}-player lobby.");

            // "Any player" only needs SOMEONE who could be offered it.
            var slots = want.Slot < 0 ? Enumerable.Range(0, c.PlayerCount) : [want.Slot];
            // A CharacterCards tickbox widens what a reward can offer, so the pool asked here
            // has to be the one the search will actually draw from. Reading the character's own
            // pool instead would refuse a card the seed does genuinely hand over.
            if (slots.Any(s => CardCatalog
                    .Offerable(c.Rules, c.Characters[s], c.UnlocksFor(s), c.IsMultiplayer, c.AddedCardPoolsFor(s))
                    .Any(e => e.TypeName == want.Card)))
                continue;

            var who = want.Slot < 0
                ? "no character in the party"
                : $"the {c.Characters[want.Slot]}";
            throw new ArgumentException(
                $"{CardCatalog.Display(want.Card)} is not in {who}'s card pool, so no seed can offer it.");
        }

        foreach (var want in c.Cards)
            if (want.Fight is < 1 or > CardRewardGenerator.MaxPredictableFight)
                throw new ArgumentException(
                    $"fight must be between 1 and {CardRewardGenerator.MaxPredictableFight}; "
                    + $"got {want.Fight}.");

        // A rare can be in the pool and still out of reach in a given fight, and asking for one
        // there would scan the whole range and report nothing found, which reads as a bad seed
        // range. Only exact order pins a card to its fight; any order is checked below, once
        // the number of picks per player is known to fit.
        if (c.CardOrder == CardOrder.Exact)
            foreach (var want in c.Cards)
                if (IsRareCard(c, want.Card) && !CardRewardGenerator.CanOfferRare(want.Fight, c.Ascension))
                    throw new ArgumentException(RareUnreachable(want.Card, want.Fight, c.Ascension));

        // Any-order spends one fight per pick, so a slot cannot ask for more picks than there
        // are predictable fights. Without this the search would run to the end of the range and
        // report nothing found, which reads as a bad seed range rather than as an impossible ask.
        if (c.CardOrder == CardOrder.AnyPermutation)
        {
            foreach (var group in c.Cards.GroupBy(x => x.Slot))
            {
                if (group.Count() <= CardRewardGenerator.MaxPredictableFight) continue;
                throw new ArgumentException(
                    $"in any order, each card has to come from a different fight, and only "
                    + $"{CardRewardGenerator.MaxPredictableFight} fights are predictable. "
                    + $"{(group.Key < 0 ? "One player" : $"P{group.Key + 1}")} has "
                    + $"{group.Count()} cards selected, so no seed can offer them one apiece.");
            }
        }

        // Three cards per reward, so more than three named for one player AND one fight can
        // never all land. Grouped by fight as well as slot: the same player being offered three
        // cards in fight 1 and three more in fight 2 is perfectly satisfiable.
        foreach (var group in c.Cards.GroupBy(x => (x.Slot, x.Fight)).Where(g => g.Key.Slot >= 0))
        {
            var distinct = group.Select(x => x.Card).Distinct().Count();
            if (distinct > 3)
                throw new ArgumentException(
                    $"a card reward offers three cards, so P{group.Key.Slot + 1} cannot be offered all " +
                    $"{distinct} of those at once.");
        }

        // Rares TOGETHER, per player. Each is checked alone above, but a Rare resets the rare
        // odds to their floor, so two that are each reachable can still be impossible as a pair:
        // at A7+ only fight 3's last card can ever be Rare, so any two are. "Any player" rows in
        // exact order are left out, since each can be met by a different player.
        if (c.CardOrder == CardOrder.Exact)
        {
            foreach (var group in c.Cards.Where(w => w.Slot >= 0).GroupBy(w => w.Slot))
            {
                var rares = group.Where(w => IsRareCard(c, w.Card)).ToList();
                if (rares.Count < 2 || CardRewardGenerator.RaresCanLand(rares.Select(w => w.Fight).ToList(), c.Ascension))
                    continue;

                throw new ArgumentException(RaresTogether(
                    $"P{group.Key + 1}", rares.Select(w => w.Card), c.Ascension,
                    $"in fights {string.Join(" and ", rares.Select(w => w.Fight).OrderBy(f => f))}"));
            }
        }
        else
        {
            // Any order lays a player's picks one per fight over the fights AnyOrderFights
            // names, so the Rares among them need SOME set of those fights that can hold them
            // all at once.
            foreach (var group in c.Cards.GroupBy(w => w.Slot))
            {
                var picks = group.ToList();
                var fights = AnyOrderFights(picks);
                var rares = picks.Where(w => IsRareCard(c, w.Card)).ToList();
                if (rares.Count == 0) continue;

                bool fits = Enumerable.Range(0, 1 << fights.Length)
                    .Where(mask => System.Numerics.BitOperations.PopCount((uint)mask) == rares.Count)
                    .Any(mask => CardRewardGenerator.RaresCanLand(
                        fights.Where((_, i) => (mask & (1 << i)) != 0).ToList(), c.Ascension));
                if (fits) continue;

                string where = fights.Length == 1
                    ? $"fight {fights[0]}"
                    : $"fights {string.Join(", ", fights[..^1])} and {fights[^1]}";
                throw new ArgumentException(rares.Count == 1
                    ? RareUnreachable(rares[0].Card, where, c.Ascension)
                    : RaresTogether(group.Key < 0 ? "One player" : $"P{group.Key + 1}",
                        rares.Select(w => w.Card), c.Ascension, $"across {where}"));
            }
        }
    }

    /// <summary>Whether a card is Rare, read off whichever party pool holds it.</summary>
    private static bool IsRareCard(SearchCriteria c, string card)
    {
        for (int s = 0; s < c.PlayerCount && s < c.Characters.Count; s++)
            foreach (var e in CardRewardGenerator.PoolFor(
                         c.Rules, c.Characters[s], c.UnlocksFor(s), c.IsMultiplayer, c.AddedCardPoolsFor(s)))
                if (e.TypeName == card) return e.Rarity == CardRarity.Rare;
        return false;
    }

    private static string RareUnreachable(string card, int fight, int ascension) =>
        RareUnreachable(card, $"fight {fight}", ascension);

    /// <summary>
    /// Why a Rare cannot be offered where it was asked for, naming where it CAN be, if anywhere.
    /// <paramref name="where"/> is the fight it was pinned to, or the fights an any-order pick
    /// could have landed in.
    /// </summary>
    private static string RareUnreachable(string card, string where, int ascension)
    {
        var can = CardRewardGenerator.RareFights(ascension);
        string scarcity = ascension >= CardRewardGenerator.Scarcity ? $" at Ascension {ascension}" : "";
        string instead = can.Length == 0
            ? "No predictable fight can offer one here."
            : ascension >= CardRewardGenerator.Scarcity
                ? $"Scarcity (A7+) slows the rare odds so much that the first card that can be Rare is the "
                  + $"last card of fight {can[0]}, so ask for it there."
                : $"The first fight that can is fight {can[0]}.";
        return $"{CardCatalog.Display(card)} is Rare, and {where} can never offer one{scarcity}: the rare odds "
               + $"start below zero and only climb a little with each card drawn. {instead}";
    }

    /// <summary>Why one player cannot be offered these Rares together.</summary>
    private static string RaresTogether(string who, IEnumerable<string> cards, int ascension, string where)
    {
        string list = string.Join(" and ", cards.Select(CardCatalog.Display));
        return ascension >= CardRewardGenerator.Scarcity
            ? $"{who} cannot be offered {list} {where} at Ascension {ascension}. Scarcity (A7+) leaves only "
              + "the last card of fight 3 able to roll a Rare, so a player can be offered one Rare at most "
              + "in the predictable fights."
            : $"{who} cannot be offered {list} {where}. A Rare resets the rare odds to their floor, and "
              + "they cannot climb back above zero in time for the next one.";
    }

    /// <summary>
    /// The fights one player's picks are laid across in any order, one pick per fight.
    ///
    /// The fights the picks NAME, when they name different ones: the page sends each pick's
    /// fight, and a player can skip a fight (a card for fights 1 and 3, or for fight 3 alone), so
    /// "any order" has to mean "these cards in these fights, whichever way round", not "the first
    /// k fights". When picks share a fight, as the CLI's default of fight 1 makes them, it is the
    /// first k fights, which is what any order always meant. Without a skip the two agree.
    ///
    /// Shared by the search and the validator so they cannot disagree about where a pick can go.
    /// </summary>
    public static int[] AnyOrderFights(IReadOnlyList<CardCriterion> picks)
    {
        var named = picks.Select(p => p.Fight).Distinct().OrderBy(f => f).ToArray();
        return named.Length == picks.Count ? named : Enumerable.Range(1, picks.Count).ToArray();
    }

    /// <summary>
    /// How far each player's Rewards stream has to be walked to answer these card criteria.
    ///
    /// Usually the deepest fight anyone named. Under <see cref="CardOrder.AnyPermutation"/> it is
    /// also at least the largest number of picks on ONE slot, because when a player's picks share
    /// a fight that mode lays them across the first k fights (see <see cref="AnyOrderFights"/>).
    ///
    /// That second clause is not a refinement, it is the difference between working and silently
    /// finding nothing. Criteria do not have to carry a fight at all — the CLI defaults every
    /// `--card` to fight 1 — so three any-order picks would otherwise walk one fight, be asked to
    /// place three cards across three fights, and fail on every seed in the space with no error.
    ///
    /// Public, and used by the accelerator as well, for the same reason
    /// <see cref="ResolveRequiredSlots"/> is: the GPU stage walks the stream this far too, and a
    /// second copy of the rule that drifted shallow would make the pre-filter reject valid seeds.
    /// </summary>
    public static int DeepestFight(SearchCriteria criteria)
    {
        if (criteria.Cards.Count == 0) return 1;

        int deepest = criteria.Cards.Max(c => c.Fight);
        if (criteria.CardOrder != CardOrder.AnyPermutation) return deepest;

        int widest = criteria.Cards.GroupBy(c => c.Slot).Max(g => g.Count());
        return Math.Max(deepest, widest);
    }

    /// <summary>
    /// Which slots a Neow criterion has to hold for. Public because an accelerator has to
    /// build the same slot mask, and a second copy of this rule would be free to drift.
    /// </summary>
    public static IReadOnlyList<int> ResolveRequiredSlots(SearchCriteria criteria) => criteria.Requirement switch
    {
        SlotRequirement.All => Enumerable.Range(0, criteria.PlayerCount).ToArray(),
        SlotRequirement.Specific => criteria.RequiredSlots,
        _ => Array.Empty<int>(),
    };
}
