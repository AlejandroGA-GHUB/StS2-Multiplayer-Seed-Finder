using ILGPU;
using ILGPU.Runtime;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Neow;

namespace Sts2.SeedFinder.Gpu;

/// <summary>
/// Holds the card kernel to <c>CardRewardGenerator</c>, the same way <see cref="GpuVerify"/>
/// holds the Neow kernel to <c>NeowGenerator</c>.
///
/// Compares the answer on every seed in a range rather than sampling matches, so a kernel that
/// wrongly rejects a seed fails here. That is the direction that cannot be caught downstream:
/// the CPU re-check throws out false positives, but a seed the pre-filter never yields is one
/// nobody will ever notice was missing.
/// </summary>
public static class GpuVerifyCards
{
    /// <summary>
    /// Run one criterion per player slot, taken from that slot's own pool, over a contiguous
    /// range, and compare the kernel's verdict with the generator's on every seed.
    /// </summary>
    public static GpuCheck Run(
        GpuEngine engine,
        GameRules rules,
        IReadOnlyList<Character> characters,
        int ascension,
        UnlockState? unlocks,
        ulong start,
        int samples,
        int fight,
        int[]? priorDraws = null,
        IReadOnlyList<UnlockState?>? unlocksBySlot = null,
        IReadOnlyList<int>? bonesTakers = null)
    {
        // A lone character is a solo run, which is the whole of what decides the pool.
        bool isMultiplayer = characters.Count > 1;
        var bySlot = BySlot(characters, unlocks, unlocksBySlot);
        using var pools = new GpuCardPools(engine.Accelerator, rules, characters, bySlot, isMultiplayer);

        // A card each player can actually be offered: the first Common in that slot's pool.
        // Commons are the likeliest rarity, so the criterion is dense enough that a range this
        // size produces matches to disagree about.
        var wanted = new string[characters.Count];
        for (int slot = 0; slot < characters.Count; slot++)
        {
            var pool = CardRewardGenerator.PoolFor(rules, characters[slot], bySlot[slot], isMultiplayer);
            wanted[slot] = pool.First(e => e.Rarity == CardRarity.Common).TypeName;
        }

        var critSlot = new int[characters.Count];
        var critFight = new int[characters.Count];
        var critType = new int[characters.Count];
        for (int slot = 0; slot < characters.Count; slot++)
        {
            critSlot[slot] = slot;
            critFight[slot] = fight;
            critType[slot] = pools.TypeIdOf(wanted[slot]);
            if (critType[slot] < 0)
                return new GpuCheck("cards", false, $"'{wanted[slot]}' is not in the uploaded pools");
        }

        var p = new CardFilterParams
        {
            RewardsNameHash = GameHash.Deterministic(GameHash.SnakeCase("Rewards")),
            NonCombatNameHash = GameHash.Deterministic(GameHash.SnakeCase("NonCombatGeneration")),
            OneDrawShuffle = rules.OneDrawShuffle ? 1 : 0,
            BonesOnNonCombat = rules.BonesOnNonCombatGeneration ? 1 : 0,
            RareOdds = ascension >= CardRewardGenerator.Scarcity ? 0.0149f : 0.03f,
            RarityGrowth = ascension >= CardRewardGenerator.Scarcity ? 0.005f : 0.01f,
            PlayerCount = characters.Count,
            CriterionCount = characters.Count,
            DeepestFight = fight,
            AllMask = (1 << characters.Count) - 1,
        };

        // Zero unless the case is exercising a Neow pick. Passing it through both sides is the
        // point: a burn the kernel forgets shifts every card after it, which looks exactly like
        // a correct kernel searching a different seed range.
        var draws = priorDraws ?? new int[characters.Count];

        // Players who took Neow's Bones, priced per seed on both sides: the kernel from the
        // layout, Core from NeowRelicPayload.BonesRewardDraws.
        var ctx = new NeowContext
        {
            Rules = rules,
            PlayerCount = characters.Count,
            AllCharactersUnlockedBySlot = bySlot.Select(u => (u ?? new UnlockState()).AllCharactersUnlocked(rules)).ToArray(),
        };
        var takers = bonesTakers ?? Array.Empty<int>();
        var bones = CardFilter.BonesLayout(characters, ctx, takers);
        if (bones is null)
            return new GpuCheck("cards", false, "the Bones layout declined for this party");

        var indices = new ulong[samples];
        for (int i = 0; i < samples; i++) indices[i] = start + (ulong)i;

        var acc = engine.Accelerator;
        using var dIndices = acc.Allocate1D(indices);
        using var dSlot = acc.Allocate1D(critSlot);
        using var dFight = acc.Allocate1D(critFight);
        using var dType = acc.Allocate1D(critType);
        using var dPoolOfSlot = acc.Allocate1D(pools.PoolOfSlot);
        using var dPrior = acc.Allocate1D(draws);
        using var dPayload = acc.Allocate1D(new int[characters.Count]);
        // These checks never exercise All Star, so the colourless mapping only has to be bound.
        using var dColorless = acc.Allocate1D(pools.ColorlessPoolOfSlot);
        using var dShape = acc.Allocate1D(new int[characters.Count]);
        using var dMassive = acc.Allocate1D(pools.MassivePoolOfSlot);
        using var dClaw = acc.Allocate1D(pools.ClawOfSlot);
        using var dBones = acc.Allocate1D(bones);
        using var dMatched = acc.Allocate1D<int>(samples);

        var kernel = acc.LoadAutoGroupedStreamKernel<
            Index1D, ArrayView<ulong>, CardFilterParams, CardPoolView, CardCriteriaView, ArrayView<int>>(
            CardFilter.ProbeKernel);

        var criteriaView = new CardCriteriaView(
            dSlot.View, dFight.View, dType.View, dPoolOfSlot.View, dPrior.View, dPayload.View,
            dColorless.View, dShape.View, dMassive.View, dClaw.View, dBones.View);
        kernel(samples, dIndices.View, p, pools.View, criteriaView, dMatched.View);
        acc.Synchronize();

        var got = dMatched.GetAsArray1D();

        int matches = 0, disagreements = 0;
        string firstDetail = "";
        for (int i = 0; i < samples; i++)
        {
            ulong runSeed = SeedCodec.RunSeed(SeedCodec.FromIndex(indices[i], GpuSeedString.Length));

            bool want = true;
            for (int slot = 0; slot < characters.Count && want; slot++)
            {
                int prior = draws[slot];
                if (takers.Contains(slot))
                    prior += NeowRelicPayload.BonesRewardDraws(runSeed, slot, ctx, characters[slot])!.Value;
                var rewards = CardRewardGenerator.Hallway(
                    rules, runSeed, slot, characters[slot], fight, ascension, bySlot[slot], prior,
                    isMultiplayer);
                want = rewards.Fight(fight)?.Cards.Any(c => c.TypeName == wanted[slot]) == true;
            }

            if (want) matches++;
            if (want != (got[i] != 0))
            {
                disagreements++;
                if (firstDetail.Length == 0)
                    firstDetail = $"index {indices[i]}: kernel {(got[i] != 0 ? "matched" : "rejected")}, generator {(want ? "matched" : "rejected")}";
            }
        }

        string name = $"cards fight {fight}" + (draws.Any(d => d != 0) ? " after a Neow pick" : "");
        return disagreements == 0
            ? new GpuCheck(name, true,
                $"{samples:N0} seeds, {matches:N0} matches, every verdict agrees")
            : new GpuCheck(name, false,
                $"{disagreements:N0} of {samples:N0} disagree; first: {firstDetail}");
    }

    /// <summary>
    /// Holds the Neow payload half of the kernel to <c>NeowCardPayload</c>.
    ///
    /// One criterion per slot, each naming a rare that slot's own pool holds, so the per-slot
    /// pool addressing is exercised as well as the draw. Hefty Tablet is the case worth running:
    /// its three picks blacklist each other, so a kernel that dropped the blacklist would agree
    /// on the first card and diverge on the rest.
    /// </summary>
    public static GpuCheck RunPayload(
        GpuEngine engine,
        GameRules rules,
        IReadOnlyList<Character> characters,
        UnlockState? unlocks,
        ulong start,
        int samples,
        string relicSlug,
        IReadOnlyList<UnlockState?>? unlocksBySlot = null)
    {
        int picks = NeowCardPayload.CardCount(relicSlug);
        if (picks == 0) return new GpuCheck($"payload {relicSlug}", false, "relic has no modelled payload");

        // A lone character is a solo run, which is the whole of what decides the pool.
        bool isMultiplayer = characters.Count > 1;
        var bySlot = BySlot(characters, unlocks, unlocksBySlot);
        using var pools = new GpuCardPools(engine.Accelerator, rules, characters, bySlot, isMultiplayer);

        // The first rare in pool order. Dense enough over a range this size to produce matches
        // for the two sides to disagree about: one pick in ~27 for a full pool.
        var wanted = new string[characters.Count];
        var critSlot = new int[characters.Count];
        var critFight = new int[characters.Count];
        var critType = new int[characters.Count];
        var payloadPicks = new int[characters.Count];
        var payloadShape = new int[characters.Count];

        int shape = NeowCardPayload.ShapeOf(relicSlug) switch
        {
            PayloadShape.Rares => 1,
            PayloadShape.MassiveScroll => 2,
            PayloadShape.ScrollBoxes => 3,
            PayloadShape.LeadPaperweight => 4,
            _ => 0,
        };

        for (int slot = 0; slot < characters.Count; slot++)
        {
            // A card this relic can actually hand over, which is a different pool per shape.
            // Taking the first in pool order keeps matches dense enough over a range this size
            // for the two sides to have something to disagree about.
            //
            // The shapes that roll a rarity land a Rare about 3% of the time, and every slot has
            // to match at once, so a Rare there leaves Lead Paperweight's 65-card pool with no
            // matches at all and nothing to disagree about. They aim at an Uncommon instead.
            var offerable = NeowCardPayload
                .Offerable(rules, characters[slot], relicSlug, bySlot[slot], isMultiplayer).ToList();
            wanted[slot] = (NeowCardPayload.RollsRarity(NeowCardPayload.ShapeOf(relicSlug))
                    ? offerable.FirstOrDefault(e => e.Rarity == CardRarity.Uncommon) ?? offerable[0]
                    : offerable[0])
                .TypeName;
            payloadShape[slot] = shape;
            critSlot[slot] = slot;
            critFight[slot] = 0;                 // 0 marks a payload criterion
            critType[slot] = pools.TypeIdOf(wanted[slot]);
            payloadPicks[slot] = picks;

            if (critType[slot] < 0)
                return new GpuCheck($"payload {relicSlug}", false, $"'{wanted[slot]}' is not in the uploaded pools");
        }

        var p = new CardFilterParams
        {
            RewardsNameHash = GameHash.Deterministic(GameHash.SnakeCase("Rewards")),
            NonCombatNameHash = GameHash.Deterministic(GameHash.SnakeCase("NonCombatGeneration")),
            OneDrawShuffle = rules.OneDrawShuffle ? 1 : 0,
            BonesOnNonCombat = rules.BonesOnNonCombatGeneration ? 1 : 0,
            RareOdds = 0.03f,
            RarityGrowth = 0.01f,
            PlayerCount = characters.Count,
            CriterionCount = characters.Count,
            DeepestFight = 0,                    // nothing here asks about a fight
            AllMask = (1 << characters.Count) - 1,
        };

        var indices = new ulong[samples];
        for (int i = 0; i < samples; i++) indices[i] = start + (ulong)i;

        var acc = engine.Accelerator;
        using var dIndices = acc.Allocate1D(indices);
        using var dSlot = acc.Allocate1D(critSlot);
        using var dFight = acc.Allocate1D(critFight);
        using var dType = acc.Allocate1D(critType);
        using var dPoolOfSlot = acc.Allocate1D(pools.PoolOfSlot);
        using var dPrior = acc.Allocate1D(new int[characters.Count]);
        using var dPayload = acc.Allocate1D(payloadPicks);
        using var dColorless = acc.Allocate1D(pools.ColorlessPoolOfSlot);
        using var dShape = acc.Allocate1D(payloadShape);
        using var dMassive = acc.Allocate1D(pools.MassivePoolOfSlot);
        using var dClaw = acc.Allocate1D(pools.ClawOfSlot);
        using var dBones = acc.Allocate1D(new int[characters.Count * CardFilter.BonesStride]);
        using var dMatched = acc.Allocate1D<int>(samples);

        var kernel = acc.LoadAutoGroupedStreamKernel<
            Index1D, ArrayView<ulong>, CardFilterParams, CardPoolView, CardCriteriaView, ArrayView<int>>(
            CardFilter.ProbeKernel);

        kernel(samples, dIndices.View, p, pools.View,
            new CardCriteriaView(dSlot.View, dFight.View, dType.View, dPoolOfSlot.View, dPrior.View,
                                 dPayload.View, dColorless.View, dShape.View, dMassive.View,
                                 dClaw.View, dBones.View),
            dMatched.View);
        acc.Synchronize();

        var got = dMatched.GetAsArray1D();

        int matches = 0, disagreements = 0;
        string firstDetail = "";
        for (int i = 0; i < samples; i++)
        {
            ulong runSeed = SeedCodec.RunSeed(SeedCodec.FromIndex(indices[i], GpuSeedString.Length));

            bool want = true;
            for (int slot = 0; slot < characters.Count && want; slot++)
                want = NeowCardPayload
                    .Generate(rules, runSeed, slot, characters[slot], relicSlug, bySlot[slot], isMultiplayer)
                    .Any(c => c.TypeName == wanted[slot]);

            if (want) matches++;
            if (want != (got[i] != 0))
            {
                disagreements++;
                if (firstDetail.Length == 0)
                    firstDetail = $"index {indices[i]}: kernel {(got[i] != 0 ? "matched" : "rejected")}, generator {(want ? "matched" : "rejected")}";
            }
        }

        return disagreements == 0
            ? new GpuCheck($"payload {relicSlug}", true,
                $"{samples:N0} seeds, {matches:N0} matches, every verdict agrees")
            : new GpuCheck($"payload {relicSlug}", false,
                $"{disagreements:N0} of {samples:N0} disagree; first: {firstDetail}");
    }

    /// <summary>
    /// One unlock state per slot, fed to BOTH sides of a check: a case that gave the kernel
    /// per-slot pools and the reference one shared state would compare two different questions.
    /// </summary>
    private static IReadOnlyList<UnlockState?> BySlot(
        IReadOnlyList<Character> characters, UnlockState? unlocks, IReadOnlyList<UnlockState?>? unlocksBySlot)
    {
        if (unlocksBySlot is null) return Enumerable.Repeat(unlocks, characters.Count).ToArray();
        if (unlocksBySlot.Count != characters.Count)
            throw new ArgumentException("one unlock state per slot", nameof(unlocksBySlot));
        return unlocksBySlot;
    }
}
