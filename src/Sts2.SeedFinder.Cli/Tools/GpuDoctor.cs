using System.Diagnostics;
using ILGPU;
using ILGPU.Runtime;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Core.Saves;
using Sts2.SeedFinder.Gpu;

namespace Sts2.SeedFinder.Cli.Tools;

/// <summary>
/// Proves the GPU kernels agree with <c>Core</c>, and says how fast they are.
///
/// This is the gate the GPU search path sits behind. The Oracle cannot reach these kernels:
/// they are a second implementation of the same arithmetic, compiled by a different compiler
/// for a different instruction set, so <c>sts2.dll</c> has nothing to say about them. What
/// stands in for it is <c>Core</c> itself, which the Oracle already vouches for.
///
/// A machine with no GPU is not a failure. The kernels still run under ILGPU's CPU accelerator,
/// which is how they can be developed and checked on a laptop that has nothing to accelerate
/// with, and a real search on such a machine simply uses the existing CPU searcher.
/// </summary>
public static class GpuDoctor
{
    public static int Run(bool verbose, bool bench)
    {
        Console.WriteLine("GPU kernels");
        Console.WriteLine("===========");
        Console.WriteLine();

        bool ok = true;

        // Host-side first. If the primitives disagree with Core in managed code there is no
        // point asking a driver about them, and the failure is far easier to read here.
        Console.WriteLine("Primitives (no device needed)");
        foreach (var check in GpuVerify.Primitives())
        {
            Report(check);
            ok &= check.Passed;
        }
        Console.WriteLine();

        // allowCpuAccelerator: this command is the one place we WANT the CPU backend, so the
        // kernels are still exercised on a machine with no usable GPU.
        using var engine = GpuEngine.TryCreate(out var status, allowCpuAccelerator: true);
        if (engine is null)
        {
            Console.WriteLine($"  no device: {status.Detail}");
            Console.WriteLine();
            Console.WriteLine(ok
                ? "Primitives match Core. Searches will use the CPU path on this machine."
                : "Primitives do NOT match Core. The GPU path must stay off until this is fixed.");
            return ok ? 0 : 2;
        }

        Console.WriteLine($"Device: {status.Backend} / {status.DeviceName}");
        if (verbose) Console.WriteLine($"        {status.Detail}");
        Console.WriteLine();

        var onDevice = GpuVerify.OnDevice(engine);
        Report(onDevice);
        ok &= onDevice.Passed;

        // Every check below runs once per branch. The kernels are shared and take the branch as
        // flags, so a kernel that ignored a flag passes one branch and fails the other.
        foreach (var rules in GameRules.All)
        {
            _rules = rules;
            Console.WriteLine();
            Console.WriteLine($"{rules.Label} branch ({rules.Version})");
            ok &= CheckBranch(engine);
        }
        _rules = GameRules.Beta;

        Console.WriteLine();

        if (bench) Benchmark(engine);

        Console.WriteLine(ok
            ? "GPU kernels agree with Core."
            : "GPU kernels DISAGREE with Core. The GPU path must stay off until this is fixed.");
        return ok ? 0 : 2;
    }

    /// <summary>The branch the current pass of <see cref="CheckBranch"/> is checking.</summary>
    private static GameRules _rules = GameRules.Beta;

    private static bool CheckBranch(GpuEngine engine)
    {
        bool ok = true;

        // Every combination that changes the kernel's control flow: lobby size, "any slot"
        // against "these slots", and a relic at a different index in the candidate list.
        foreach (var (label, criteria, span) in PredicateCases())
        {
            var check = GpuVerify.Predicate(engine, criteria, start: 4_000_000_000, count: span);
            Report(check with { Name = $"predicate {label}" });
            ok &= check.Passed;
        }

        // Dense on purpose: "any of four players" matches about a third of all seeds, which is
        // what makes a tile overrun its hit buffer and exercise the retry.
        {
            var ctx = new NeowContext { Rules = _rules, PlayerCount = 4 };
            var candidates = NeowGenerator.CurseCandidates(ctx);
            var dense = new SearchCriteria
            {
                Context = ctx,
                NeowRelicsWanted = new[] { new NeowCriterion(candidates[0], SlotRequirement.Any) },
            };
            var check = GpuVerify.Overflow(engine, dense, start: 7_000_000_000, count: 4_000_000);
            Report(check);
            ok &= check.Passed;
        }

        // Cards, against the generator rather than against our reading of it. Two characters so
        // the per-slot pool addressing is exercised, and both fights because fight 2 continues
        // fight 1's stream rather than starting a new one.
        foreach (int ascension in new[] { 0, 10 })
        {
            foreach (int fight in new[] { 1, 2 })
            {
                var check = GpuVerifyCards.Run(
                    engine, _rules,
                    new[] { Sts2.SeedFinder.Core.Acts.Character.Ironclad, Sts2.SeedFinder.Core.Acts.Character.Silent },
                    ascension, unlocks: null, start: 9_000_000_000, samples: 20_000, fight: fight);
                Report(check with { Name = $"{check.Name} A{ascension}" });
                ok &= check.Passed;
            }
        }

        // Solo. A lone Defect is the character whose solo and co-op pools disagree most, and
        // fight 2 is where a Rare becomes reachable, so this is the case a kernel still building
        // the co-op pool would fail on rather than coincidentally pass.
        {
            var check = GpuVerifyCards.Run(
                engine, _rules, new[] { Sts2.SeedFinder.Core.Acts.Character.Defect },
                ascension: 0, unlocks: null, start: 9_500_000_000, samples: 20_000, fight: 2);
            Report(check with { Name = $"{check.Name} solo" });
            ok &= check.Passed;
        }

        // The Neow payloads, and the burn a payload's relic costs the fights after it. Both are
        // the same handful of draws at the front of the Rewards stream, and a kernel that got
        // either wrong would still look healthy: it would simply answer about a different part
        // of the stream than Core does.
        {
            var party = new[] { Character.Ironclad, Character.Defect };

            // All four, which is three different chains. The Defect is in the party on purpose:
            // it is the only character Scroll Boxes rolls its all-Claw bundle for, and that
            // branch spends a draw and marks nothing used, so a kernel that got it wrong would
            // drift from Core only on the ~1 in 100 seeds where it fires.
            foreach (var relic in NeowCardPayload.Predictable)
            {
                // Lead Paperweight's pool is 65 cards against Massive Scroll's 17, so one card
                // on both slots at once is rare enough to need ten times the seeds to matter.
                int samples = relic == "lead_paperweight" ? 200_000 : 20_000;
                var check = GpuVerifyCards.RunPayload(
                    engine, _rules, party, unlocks: null, start: 10_000_000_000, samples: samples, relicSlug: relic);
                Report(check);
                ok &= check.Passed;
            }

            // Hefty Tablet's three draws against Arcane Scroll's one, so a burn that is off by
            // any amount shows up rather than only a burn that is missing entirely.
            foreach (var draws in new[] { new[] { 1, 0 }, new[] { 3, 9 } })
            {
                var check = GpuVerifyCards.Run(
                    engine, _rules, party, ascension: 0, unlocks: null,
                    start: 10_500_000_000, samples: 20_000, fight: 2, priorDraws: draws);
                Report(check with { Name = $"{check.Name} ({draws[0]}/{draws[1]})" });
                ok &= check.Passed;
            }

            // Neow's Bones, which costs a different amount on every seed: its shuffle, then the
            // two relics it deals. One taker and two, so per-slot layouts are both exercised.
            // Not the Defect: the kernel declines a Defect whose list holds Scroll Boxes.
            var duo = new[] { Character.Ironclad, Character.Silent };
            foreach (var takers in new[] { new[] { 0 }, new[] { 0, 1 } })
            {
                var check = GpuVerifyCards.Run(
                    engine, _rules, duo, ascension: 0, unlocks: null,
                    start: 10_600_000_000, samples: 20_000, fight: 2, bonesTakers: takers);
                Report(check with { Name = $"{check.Name} (neows bones {string.Join("+", takers.Select(t => $"p{t + 1}"))})" });
                ok &= check.Passed;
            }
        }

        // Per-slot pools. Two Silents on different unlock states is the one lobby where the
        // SAME character needs two different pools uploaded, so a kernel or pool builder that
        // keyed on the character alone would hand the partner the wrong one.
        {
            var twins = new[] { Character.Silent, Character.Silent };
            var bySlot = new UnlockState?[] { new UnlockState(), MissingCardEpochs(Character.Silent) };

            var fights = GpuVerifyCards.Run(
                engine, _rules, twins, ascension: 0, unlocks: null,
                start: 10_750_000_000, samples: 20_000, fight: 2, unlocksBySlot: bySlot);
            Report(fights with { Name = $"{fights.Name}, partner missing card epochs" });
            ok &= fights.Passed;

            var payload = GpuVerifyCards.RunPayload(
                engine, _rules, twins, unlocks: null, start: 10_750_000_000, samples: 20_000,
                relicSlug: "hefty_tablet", unlocksBySlot: bySlot);
            Report(payload with { Name = $"{payload.Name}, partner missing card epochs" });
            ok &= payload.Passed;
        }

        // The planner, end to end. Everything above hands the kernel pools and parameters the
        // check built itself, so none of it can see the planner building them differently from
        // how the CPU reads the same criteria. These go through TryPlan exactly as a search does.
        // It needs a real device: the planner never picks ILGPU's CPU backend on its own.
        using (var planner = GpuSearchPlanner.Create())
        {
            if (!planner.Available)
            {
                Console.WriteLine($"  [--] planner checks skipped: {planner.Status.Detail}");
            }
            else
            {
                foreach (var (label, criteria, count) in PlannerCases().Concat(NeowPoolCases()))
                {
                    var check = GpuVerifyPlanner.Run(planner, criteria, start: 12_000_000_000, count: count, label: label);
                    Report(check);
                    ok &= check.Passed;
                }
            }
        }

        // Capsules and Neow's Bones, against NeowRelicPayload. The capsule probes burn through
        // the bag shuffles to the player's own deque, so the partly unlocked partner is the case
        // that matters: their deques both start elsewhere and hold fewer relics.
        foreach (var (label, criteria, samples) in RelicPayloadCases())
        {
            var check = GpuVerifyRelicPayload.Run(engine, criteria, start: 11_500_000_000, samples: samples, label: label);
            Report(check);
            ok &= check.Passed;
        }

        // Run generation, against RunGenerator. The most demanding of these checks by far: the
        // stage walks several hundred sequential draws, so every case here is really asking
        // whether the stream is still in step at the far end of it.
        foreach (var (label, criteria, samples) in RunCases())
        {
            var check = GpuVerifyRun.Run(engine, criteria, start: 11_000_000_000, samples: samples, label: label);
            Report(check);
            ok &= check.Passed;
        }

        return ok;
    }

    /// <summary>
    /// The cases worth crossing. Spans are small enough that the CPU side of the comparison
    /// stays quick, since it is the slow half by two orders of magnitude.
    /// </summary>
    private static IEnumerable<(string Label, SearchCriteria Criteria, long Span)> PredicateCases()
    {
        foreach (int players in new[] { 2, 3, 4 })
        {
            var ctx = new NeowContext { Rules = _rules, PlayerCount = players };
            var candidates = NeowGenerator.CurseCandidates(ctx);

            SearchCriteria With(params NeowCriterion[] wants) =>
                new() { Context = ctx, NeowRelicsWanted = wants };

            // First and last candidate: a wrong candidate count shows up as an index that is
            // only ever reachable at one end of the list.
            foreach (int which in new[] { 0, candidates.Count - 1 })
            {
                var relic = candidates[which];

                yield return ($"{players}p all/{relic.Slug}",
                    With(new NeowCriterion(relic, SlotRequirement.All)), 2_000_000);

                yield return ($"{players}p any/{relic.Slug}",
                    With(new NeowCriterion(relic, SlotRequirement.Any)), 1_000_000);
            }

            if (players > 1)
            {
                // A single named slot, which is the case the mask exists for.
                yield return ($"{players}p slot{players - 1}/{candidates[0].Slug}",
                    With(new NeowCriterion(candidates[0], SlotRequirement.Specific, new[] { players - 1 })),
                    1_000_000);

                // Two criteria at once, which is the whole point of the criteria buffer. Two
                // DIFFERENT curse relics on two different slots: no seed can satisfy it by
                // reusing one player, so a kernel that lost track of which criterion it was on
                // would show up as extra hits rather than as none.
                yield return ($"{players}p pair/{candidates[0].Slug}+{candidates[1].Slug}",
                    With(new NeowCriterion(candidates[0], SlotRequirement.Specific, new[] { 0 }),
                         new NeowCriterion(candidates[1], SlotRequirement.Specific, new[] { players - 1 })),
                    20_000_000);

                // The same pair asked loosely. Independent per-criterion testing is exact here
                // only because one player holds one curse relic, so this is the case that would
                // break if that assumption ever stopped being true.
                yield return ($"{players}p pair-any/{candidates[0].Slug}+{candidates[1].Slug}",
                    With(new NeowCriterion(candidates[0], SlotRequirement.Any),
                         new NeowCriterion(candidates[1], SlotRequirement.Any)),
                    20_000_000);
            }

            // ---- The positive branch, which is followed through the shuffle rather than built.
            var positives = NeowRelics.Positives.Where(ctx.IsAllowed).ToList();

            // First and last of the base pool. The last one is the one an off-by-one in the
            // removal compaction moves, since every removal sits ahead of it.
            foreach (var relic in new[] { positives[0], positives[^1] })
                yield return ($"{players}p positive/{relic.Slug}",
                    With(new NeowCriterion(relic, SlotRequirement.Any)), 400_000);

            // Golden Pearl is the counterpart Cursed Pearl deletes, so this seed range exercises
            // both the "removed outright, reject" path and the index shift on every other curse.
            var goldenPearl = positives.FirstOrDefault(r => r.Slug == "golden_pearl");
            if (goldenPearl is not null)
                yield return ($"{players}p counterpart/golden_pearl",
                    With(new NeowCriterion(goldenPearl, SlotRequirement.Any)), 400_000);

            // Both halves of the FIRST coin-flip pair, which is the one Large Capsule skips.
            // Getting that skip wrong shifts every later draw, so these two are the cases that
            // catch it, and they are also where a flip's append position is exercised.
            foreach (var relic in new[] { NeowRelics.LavaRock, NeowRelics.SmallCapsule })
                yield return ($"{players}p coinflip/{relic.Slug}",
                    With(new NeowCriterion(relic, SlotRequirement.Any)), 400_000);

            // A later pair too, since its append position depends on whether the first one ran.
            yield return ($"{players}p coinflip/{NeowRelics.Pomander.Slug}",
                With(new NeowCriterion(NeowRelics.Pomander, SlotRequirement.Any)), 400_000);

            // A curse and a positive together, which is the search this port was built for: the
            // cheap criterion should reject most seeds before the shuffle walk runs at all.
            yield return ($"{players}p mixed/{candidates[0].Slug}+{positives[0].Slug}",
                With(new NeowCriterion(candidates[0], SlotRequirement.Any),
                     new NeowCriterion(positives[0], SlotRequirement.Any)),
                2_000_000);

            // Pinned to a slot rather than loose, so the mask path is crossed with the shuffle
            // walk instead of only with the one-draw curse test.
            yield return ($"{players}p positive-all/{positives[0].Slug}",
                With(new NeowCriterion(positives[0], SlotRequirement.All)), 2_000_000);
        }

        // Nobody in the lobby has every character, so Kaleidoscope is out of everyone's base pool
        // and every relic after it moves up one. Uniform, so the kernel still holds one pool and
        // must agree exactly; the last relic is the one the missing entry moves.
        {
            var ctx = new NeowContext { Rules = _rules, PlayerCount = 2, AllCharactersUnlockedBySlot = new[] { false, false } };
            var positives = NeowRelics.Positives.Where(ctx.IsAllowed).ToList();
            yield return ($"2p positive/{positives[^1].Slug}, nobody has every character",
                new SearchCriteria
                {
                    Context = ctx,
                    NeowRelicsWanted = new[] { new NeowCriterion(positives[^1], SlotRequirement.Any) },
                }, 400_000);
        }
    }

    /// <summary>
    /// Run-stage cases, each chosen to break the stage somewhere different.
    ///
    /// Act 1 exercises the two-map roll, Act 3 the far end of the stream, an exclusion the
    /// inverted test, an event the shuffle position tracking, an Ancient the shared-pool
    /// distribution, and Ascension 10 the second boss drawn after every act is done. Three and
    /// four players are in there because the party sizes the relic bags, and a bag burn that is
    /// one draw out puts every act after it on the wrong footing.
    ///
    /// Sample counts are modest because the reference side generates a whole run per seed, which
    /// is the slow half by three orders of magnitude.
    /// </summary>
    private static IEnumerable<(string Label, SearchCriteria Criteria, int Samples)> RunCases()
    {
        var duo = new[] { Character.Ironclad, Character.Silent };
        var trio = new[] { Character.Ironclad, Character.Silent, Character.Defect };

        SearchCriteria Build(IReadOnlyList<Character> party, int ascension = 0) => new()
        {
            Context = new NeowContext { Rules = _rules, PlayerCount = party.Count },
            Characters = party,
            Ascension = ascension,
        };

        yield return ("act1 boss", Build(duo) with
        {
            Bosses = new[] { new BossCriterion(1, "TheKinBoss") },
        }, 8_000);

        yield return ("act3 boss", Build(duo) with
        {
            Bosses = new[] { new BossCriterion(3, "QueenBoss") },
        }, 8_000);

        yield return ("act3 boss excluded", Build(duo) with
        {
            Bosses = new[] { new BossCriterion(3, "QueenBoss", Exclude: true) },
        }, 4_000);

        yield return ("act3 event", Build(duo) with
        {
            Events = new[] { new EventCriterion(3, "RoundTeaParty", WithinFirst: 6) },
        }, 8_000);

        yield return ("act2 ancient", Build(duo) with
        {
            Ancients = new[] { new AncientCriterion(Ancient.Orobas) },
        }, 8_000);

        yield return ("boss and event", Build(trio) with
        {
            Bosses = new[] { new BossCriterion(2, "KaiserCrabBoss") },
            Events = new[] { new EventCriterion(2, "ZenWeaver", WithinFirst: 8) },
        }, 8_000);

        // A10 pins the pair, which is the one case where a criterion has to see both of the
        // final act's bosses and where the extra draw lands after everything else.
        yield return ("a10 second boss", Build(duo, ascension: 10) with
        {
            Bosses = new[] { new BossCriterion(3, "AeonglassBoss") },
        }, 8_000);

        yield return ("4p bag burn", Build(new[]
        {
            Character.Ironclad, Character.Silent, Character.Defect, Character.Ironclad,
        }) with
        {
            Bosses = new[] { new BossCriterion(3, "TestSubjectBoss") },
        }, 4_000);

        // Shop relics settle inside the bag shuffles, so these check the OTHER end of the
        // stream from the act cases: where one relic lands in one shuffle, rather than whether
        // the stream is still in step several hundred draws later. P2 matters separately from
        // P1 because its deque starts a whole bag further in.
        var shop = ShopRelics.All(_rules).First().Slug;

        yield return ("shop p1 first visit", Build(duo) with
        {
            ShopRelicsWanted = new[] { new ShopRelicCriterion(0, shop) },
        }, 4_000);

        yield return ("shop p2 second visit", Build(duo) with
        {
            ShopRelicsWanted = new[] { new ShopRelicCriterion(1, shop, Visit: 1) },
        }, 4_000);

        yield return ("shop any player", Build(trio) with
        {
            ShopRelicsWanted = new[] { new ShopRelicCriterion(-1, shop) },
        }, 4_000);

        // Shop and act criteria together, which is the case where the probes have to leave the
        // stream exactly where act generation expects to find it.
        yield return ("shop and boss", Build(duo) with
        {
            ShopRelicsWanted = new[] { new ShopRelicCriterion(0, shop) },
            Bosses = new[] { new BossCriterion(3, "QueenBoss") },
        }, 8_000);

        // A lobby whose players have DIFFERENT unlock states, which is what importing a partner's
        // profile produces. This is its own kind of failure rather than a variation on the bag
        // burn above: the kernel skips the bag shuffles by a count it derives on the host, and
        // that count is now per player. If it keeps sizing every bag the same way while the CPU
        // sizes P2's from P2's own epochs, the kernel lands several draws early and every act
        // after it is wrong, silently and only for mixed lobbies.
        // Solo, which changes act length and act selection at once: every act is a room longer,
        // and an undiscovered non-default act is taken without a draw.
        var solo = new[] { Character.Defect };

        yield return ("solo act3 boss", Build(solo) with
        {
            Bosses = new[] { new BossCriterion(3, "QueenBoss") },
        }, 8_000);

        // Underdocks undiscovered forces it as Act 1 on every seed. Act 1's encounters then come
        // from a different pool, so the act 3 boss lands elsewhere on the stream, which is what a
        // kernel ignoring the forced table would get wrong.
        yield return ("solo, underdocks undiscovered", Build(solo) with
        {
            Bosses = new[] { new BossCriterion(3, "QueenBoss") },
            Unlocks = new UnlockState
            {
                DiscoveredActs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Overgrowth", "Hive", "Glory" },
            },
        }, 8_000);

        var mixed = new[] { new UnlockState(), PartlyUnlocked };

        yield return ("act1 boss, partner partly unlocked", Build(duo) with
        {
            Bosses = new[] { new BossCriterion(1, "TheKinBoss") },
            Unlocks = UnlockState.Union(mixed),
            PlayerUnlocks = mixed,
        }, 8_000);

        // The other end of the same stream: P2's deque both starts somewhere else AND holds
        // fewer relics, so a kernel that got either half right on its own would still fail here.
        yield return ("shop p2, partner partly unlocked", Build(duo) with
        {
            ShopRelicsWanted = new[] { new ShopRelicCriterion(1, shop) },
            Unlocks = UnlockState.Union(mixed),
            PlayerUnlocks = mixed,
        }, 4_000);
    }

    /// <summary>
    /// Searches for the planner checks. Each has to be one the planner accelerates, and the
    /// ranges stay small because the plain half of every comparison is the CPU searcher.
    /// </summary>
    /// <summary>
    /// Shapes the relic payload stage answers exactly: one relic for "any player", or pinned
    /// slots. A Common at the front, a Rare behind it, and a Large Capsule, whose second pull of
    /// the same rarity is the only way position 1 is ever taken.
    /// </summary>
    private static IEnumerable<(string Label, SearchCriteria Criteria, int Samples)> RelicPayloadCases()
    {
        var duo = new[] { Character.Ironclad, Character.Silent };
        var ctx = new NeowContext { Rules = _rules, PlayerCount = 2 };
        var mixed = new[] { new UnlockState(), PartlyUnlocked };
        var full = new UnlockState();

        string First(string rarity, int slot, IReadOnlyList<UnlockState>? players) =>
            RunGenerator.PlayerDeques(_rules, duo, players is null ? full : UnlockState.Union(players), players, rarity)[slot]!
                .Relics[0].Slug;

        NeowCriterion Want(string relic, SlotRequirement rule, int[]? slots, string[]? relics = null, string? curse = null) =>
            new(NeowRelics.Find(relic)!, rule, slots, PayloadRelics: relics, PayloadCurse: curse);

        yield return ("small capsule any player, a Common", new SearchCriteria
        {
            Context = ctx, Characters = duo,
            NeowRelicsWanted = new[] { Want("small_capsule", SlotRequirement.Any, null, new[] { First("Common", 0, null) }) },
        }, 20_000);

        yield return ("large capsule p1, a Rare", new SearchCriteria
        {
            Context = ctx, Characters = duo,
            NeowRelicsWanted = new[] { Want("large_capsule", SlotRequirement.Specific, new[] { 0 }, new[] { First("Rare", 0, null) }) },
        }, 40_000);

        yield return ("large capsule p2, two Commons", new SearchCriteria
        {
            Context = ctx, Characters = duo,
            NeowRelicsWanted = new[]
            {
                Want("large_capsule", SlotRequirement.Specific, new[] { 1 }, new[]
                {
                    RunGenerator.PlayerDeques(_rules, duo, full, null, "Common")[1]!.Relics[0].Slug,
                    RunGenerator.PlayerDeques(_rules, duo, full, null, "Common")[1]!.Relics[1].Slug,
                }),
            },
        }, 400_000);

        yield return ("large capsule p2, partner partly unlocked", new SearchCriteria
        {
            Context = ctx, Characters = duo,
            Unlocks = UnlockState.Union(mixed), PlayerUnlocks = mixed,
            NeowRelicsWanted = new[] { Want("large_capsule", SlotRequirement.Specific, new[] { 1 }, new[] { First("Uncommon", 1, mixed) }) },
        }, 40_000);

        yield return ("neows bones every player, Golden Pearl", new SearchCriteria
        {
            Context = ctx, Characters = duo,
            NeowRelicsWanted = new[] { Want("neows_bones", SlotRequirement.All, null, new[] { "golden_pearl" }) },
        }, 40_000);

        // Solo, where the list loses Massive Scroll and gains Silver Crucible and Winged Boots,
        // so a list built for the wrong mode is the wrong length.
        yield return ("neows bones solo, Winged Boots, and a curse", new SearchCriteria
        {
            Context = new NeowContext { Rules = _rules, PlayerCount = 1 }, Characters = new[] { Character.Defect },
            NeowRelicsWanted = new[] { Want("neows_bones", SlotRequirement.Any, null, new[] { "winged_boots" }, "Regret") },
        }, 100_000);
    }

    private static IEnumerable<(string Label, SearchCriteria Criteria, ulong Count)> PlannerCases()
    {
        var duo = new[] { Character.Ironclad, Character.Silent };
        var ctx = new NeowContext { Rules = _rules, PlayerCount = 2 };

        // The relic payload stage through TryPlan, with the offer on top: the CPU then has to
        // agree that the capsule was offered at all, and a Bones curse has to be certain.
        yield return ("large capsule p1 + neows bones curse any player", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            NeowRelicsWanted = new[]
            {
                new NeowCriterion(NeowRelics.Find("large_capsule")!, SlotRequirement.Specific, new[] { 0 },
                    PayloadRelics: new[] { RunGenerator.PlayerDeques(_rules, duo, new UnlockState(), null, "Common")[0]!.Relics[0].Slug }),
                new NeowCriterion(NeowRelics.Find("neows_bones")!, PayloadCurse: "Doubt"),
            },
        }, 4_000_000);

        // Neow's Bones as the pick ahead of the fights, once named outright and once implied by
        // a criterion that pins what it deals, which says that player took it.
        var bonesP1 = CardRewardGenerator.PoolFor(_rules, Character.Ironclad, null)
            .First(e => e.Rarity == CardRarity.Common).TypeName;
        yield return ("cards p1 fight 2 after neows bones", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            NeowPicks = new[] { new NeowPick(0, "neows_bones") },
            Cards = new[] { new CardCriterion(0, bonesP1, 2) },
        }, 400_000);

        var bonesP2 = CardRewardGenerator.PoolFor(_rules, Character.Silent, null)
            .First(e => e.Rarity == CardRarity.Common).TypeName;
        yield return ("cards p2 after a pinned neows bones deal", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            NeowRelicsWanted = new[]
            {
                new NeowCriterion(NeowRelics.Find("neows_bones")!, SlotRequirement.Specific, new[] { 1 },
                    PayloadRelics: new[] { "golden_pearl" }),
            },
            Cards = new[] { new CardCriterion(1, bonesP2, 1) },
        }, 4_000_000);

        // A control: with one unlock state for everybody there is nothing for the per-slot
        // pools to get wrong, so a failure here is the comparison itself, not the unlocks.
        var p1Common = CardRewardGenerator.PoolFor(_rules, Character.Ironclad, null)
            .First(e => e.Rarity == CardRarity.Common).TypeName;
        yield return ("cards p1, one unlock state", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Cards = new[] { new CardCriterion(0, p1Common, 1) },
        }, 200_000);

        // P2's own pool is nine cards short of the union's. Fight 2 so the pity counter and a
        // second reward both run over the shorter pool.
        var mixed = new[] { new UnlockState(), MissingCardEpochs(Character.Silent) };
        var p2Pool = CardRewardGenerator.PoolFor(_rules, Character.Silent, mixed[1]);
        var p2Common = p2Pool.First(e => e.Rarity == CardRarity.Common).TypeName;

        yield return ("cards p2, partner missing card epochs", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Unlocks = UnlockState.Union(mixed),
            PlayerUnlocks = mixed,
            Cards = new[] { new CardCriterion(1, p2Common, 2) },
        }, 400_000);

        // The card stage's shortcuts, one shape each. It skips players nothing can be answered
        // by, stops at a pinned player's miss, and in pick order stops after the fight a
        // criterion names; each is only sound for the criteria it is taken on, so each shape
        // below is one a wrong shortcut would reject real seeds on.
        var four = new[] { Character.Ironclad, Character.Silent, Character.Defect, Character.Regent };
        var trio = new[] { Character.Ironclad, Character.Silent, Character.Defect };
        string CommonOf(Character c, int nth = 0) => CardRewardGenerator.PoolFor(_rules, c, null)
            .Where(e => e.Rarity == CardRarity.Common).ElementAt(nth).TypeName;

        yield return ("cards p3 fight 2 only, 4p", new SearchCriteria
        {
            Context = new NeowContext { Rules = _rules, PlayerCount = 4 },
            Characters = four,
            Cards = new[] { new CardCriterion(2, CommonOf(Character.Defect), 2) },
        }, 200_000);

        yield return ("cards anyone fight 1 + p1 fight 2, 3p", new SearchCriteria
        {
            Context = new NeowContext { Rules = _rules, PlayerCount = 3 },
            Characters = trio,
            Cards = new[]
            {
                new CardCriterion(-1, CommonOf(Character.Silent), 1),
                new CardCriterion(0, CommonOf(Character.Ironclad), 2),
            },
        }, 200_000);

        yield return ("cards p2 any order x2, 3p", new SearchCriteria
        {
            Context = new NeowContext { Rules = _rules, PlayerCount = 3 },
            Characters = trio,
            CardOrder = CardOrder.AnyPermutation,
            Cards = new[]
            {
                new CardCriterion(1, CommonOf(Character.Silent), 1),
                new CardCriterion(1, CommonOf(Character.Silent, 1), 1),
            },
        }, 200_000);

        // Any order over picks that skip a fight: the page sends fights 1 and 3, and the pair
        // has to land in THOSE fights either way round, not in fights 1 and 2. The kernel only
        // checks "anywhere up to the deepest fight", so this is the CPU's placement held to it.
        yield return ("cards p1 any order, fights 1 and 3, 2p", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            CardOrder = CardOrder.AnyPermutation,
            Cards = new[]
            {
                new CardCriterion(0, CommonOf(Character.Ironclad), 1),
                new CardCriterion(0, CommonOf(Character.Ironclad, 1), 3),
            },
        }, 200_000);

        // CharacterCards appends whole pools to the reward pool, so the kernel's pool upload and
        // the CPU's must agree about both the contents and the ORDER: the pick is an index into
        // what remains of one rarity, so a pool assembled in the wrong order picks a different
        // card without any other symptom. Two ticked, to catch a single-pool shortcut, and the
        // wanted card comes from an added pool rather than the player's own.
        yield return ("cards p1 with two CharacterCards pools, 2p", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Modifiers = new[] { RunModifier.CharacterCards },
            CharacterCardPools = new[] { Character.Defect, Character.Regent },
            Cards = new[] { new CardCriterion(0, CommonOf(Character.Defect), 1) },
        }, 200_000);

        // The same tickbox does different things to different slots: P1 here plays the ticked
        // character and so gains nothing, while P2 gains a whole pool. A kernel that applied the
        // lobby's ticks uniformly would index P1's pool past its end.
        yield return ("cards p2 with CharacterCards for p1's own character, 2p", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Modifiers = new[] { RunModifier.CharacterCards },
            CharacterCardPools = new[] { Character.Ironclad },
            Cards = new[] { new CardCriterion(1, CommonOf(Character.Ironclad), 1) },
        }, 200_000);

        // ---- Custom run modifier payloads --------------------------------------------------
        //
        // All three come off the same per-player Rewards stream as the fight rewards, each
        // after a different number of spent draws, so the shapes below are chosen for what a
        // wrong prior or a wrong pool would move.

        var ironCommon = CommonOf(Character.Ironclad);
        var colorless = AllStarPayload.Pool(_rules);
        var colorlessA = colorless[0].TypeName;
        var colorlessB = colorless[^1].TypeName;

        // Specialized indexes the whole non-Basic, non-Ancient pool in POOL order, which is not
        // any one rarity group and is not the groups concatenated either. Its own flat index.
        yield return ("specialized p1", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Modifiers = new[] { RunModifier.Specialized },
            Specialized = new[] { new SpecializedCriterion(0, ironCommon) },
        }, 200_000);

        // The same, in a lobby where CharacterCards has widened every REWARD pool. Specialized
        // must not follow it there: the kernel has to stop at the own-pool prefix, and a seed
        // whose pick lands past that boundary is the failure this would show.
        yield return ("specialized p1, CharacterCards widening the rewards", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Modifiers = new[] { RunModifier.Specialized, RunModifier.CharacterCards },
            CharacterCardPools = new[] { Character.Defect, Character.Regent },
            Specialized = new[] { new SpecializedCriterion(0, ironCommon) },
        }, 200_000);

        // All Star reads the COLOURLESS pool, which no other criterion touches, and which is
        // uploaded per unlock state of its own.
        yield return ("all star p1", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Modifiers = new[] { RunModifier.AllStar },
            AllStar = new[] { new AllStarCriterion(0, colorlessA) },
        }, 200_000);

        // Two asks for the same card need TWO of the five draws to produce it. A kernel that
        // lit both bits off one drawn copy would accept seeds that hand it over once.
        yield return ("all star p1, same card twice", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Modifiers = new[] { RunModifier.AllStar },
            AllStar = new[] { new AllStarCriterion(0, colorlessA), new AllStarCriterion(0, colorlessA) },
        }, 400_000);

        // Slot -1 has to be looked for on every player, and All Star needs no character at all,
        // so this also covers the pools being built without a known party.
        yield return ("all star any player", new SearchCriteria
        {
            Context = new NeowContext { Rules = _rules, PlayerCount = 3 },
            Characters = trio,
            Modifiers = new[] { RunModifier.AllStar },
            AllStar = new[] { new AllStarCriterion(-1, colorlessB) },
        }, 200_000);

        // Draft is sixty draws of base-odds rarity rolls with a per-reward blacklist, so it is
        // the one most likely to drift from Core by a single draw.
        yield return ("draft p1, three cards", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Modifiers = new[] { RunModifier.Draft },
            Draft = new[]
            {
                new DraftCriterion(0, ironCommon),
                new DraftCriterion(0, CommonOf(Character.Ironclad, 1)),
                new DraftCriterion(0, CommonOf(Character.Ironclad, 2)),
            },
        }, 200_000);

        // Two asks for one card need two distinct rewards offering it. The kernel's test is
        // exact for THIS shape, which is why it is worth pinning: it only over-accepts where
        // two DIFFERENT cards share a reward.
        yield return ("draft p1, same card twice", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Modifiers = new[] { RunModifier.Draft },
            Draft = new[] { new DraftCriterion(0, ironCommon), new DraftCriterion(0, ironCommon) },
        }, 200_000);

        // All three at once, which is the case the prior counts decide: the game walks the
        // forced options in list order, so Draft spends sixty before Specialized draws its one,
        // and All Star starts after both. Three separate priors read off one stream.
        yield return ("draft + specialized + all star, one player", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Modifiers = new[] { RunModifier.Draft, RunModifier.Specialized, RunModifier.AllStar },
            Draft = new[] { new DraftCriterion(0, ironCommon) },
            Specialized = new[] { new SpecializedCriterion(0, CommonOf(Character.Ironclad, 1)) },
            AllStar = new[] { new AllStarCriterion(0, colorlessA) },
        }, 400_000);

        // The colourless pool is epoch-gated like any other, so a partner missing epochs must
        // get their own copy of it rather than the lobby's union.
        yield return ("all star p2, partner missing card epochs", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Unlocks = UnlockState.Union(mixed),
            PlayerUnlocks = mixed,
            Modifiers = new[] { RunModifier.AllStar },
            AllStar = new[] { new AllStarCriterion(1, colorlessA) },
        }, 400_000);

        // The payload walk reads the same per-slot pool, and a rare is where the missing cards
        // sit, so this is the shape the shorter pool moves most.
        var p2Rare = p2Pool.First(e => e.Rarity == CardRarity.Rare).TypeName;
        yield return ("hefty tablet p2, partner missing card epochs", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            Unlocks = UnlockState.Union(mixed),
            PlayerUnlocks = mixed,
            NeowRelicsWanted = new[]
            {
                new NeowCriterion(NeowRelics.Find("hefty_tablet")!, SlotRequirement.Specific,
                    new[] { 1 }, PayloadCards: new[] { p2Rare }),
            },
        }, 400_000);

        // The two shapes that are not the rares walk, through the planner this time: it is what
        // builds the pools and the per-slot shape array, and a kernel check cannot see it doing
        // that differently from Core.
        var massive = NeowCardPayload.MassiveScrollPool(_rules, Character.Ironclad).First().TypeName;
        yield return ("massive scroll p1", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            NeowRelicsWanted = new[]
            {
                new NeowCriterion(NeowRelics.Find("massive_scroll")!, SlotRequirement.Specific,
                    new[] { 0 }, PayloadCards: new[] { massive }),
            },
        }, 400_000);

        // A Defect, because its all-Claw bundle is the branch that spends a draw and marks
        // nothing used. Two cards so the CPU's same-bundle rule is exercised against the
        // kernel's looser "present at all", which is the one place this stage over-accepts.
        var defectDuo = new[] { Character.Defect, Character.Silent };
        var boxPool = NeowCardPayload
            .Offerable(_rules, Character.Defect, "scroll_boxes").ToList();
        yield return ("scroll boxes p1, defect, two cards", new SearchCriteria
        {
            Context = ctx,
            Characters = defectDuo,
            NeowRelicsWanted = new[]
            {
                new NeowCriterion(NeowRelics.Find("scroll_boxes")!, SlotRequirement.Specific,
                    new[] { 0 },
                    PayloadCards: new[]
                    {
                        boxPool.First(e => e.Rarity == CardRarity.Common).TypeName,
                        boxPool.First(e => e.Rarity == CardRarity.Uncommon).TypeName,
                    }),
            },
        }, 400_000);

        // Lead Paperweight reads the colourless pool through ColorlessOfSlot, the table All Star
        // uses, rather than its own. A Rare, so the base-odds rarity roll has to land on the
        // right side of the threshold, and "any player" so every slot is armed. Then beside a
        // Massive Scroll on the other slot: two rolled shapes over two different pool tables,
        // which one stream per slot allows.
        var colorlessRare = NeowCardPayload.Offerable(_rules, Character.Ironclad, "lead_paperweight")
            .First(e => e.Rarity == CardRarity.Rare).TypeName;
        yield return ("lead paperweight any player, a rare", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            NeowRelicsWanted = new[]
            {
                new NeowCriterion(NeowRelics.Find("lead_paperweight")!, SlotRequirement.Any,
                    null, PayloadCards: new[] { colorlessRare }),
            },
        }, 400_000);

        yield return ("massive scroll p1 + lead paperweight p2", new SearchCriteria
        {
            Context = ctx,
            Characters = duo,
            NeowRelicsWanted = new[]
            {
                new NeowCriterion(NeowRelics.Find("massive_scroll")!, SlotRequirement.Specific,
                    new[] { 0 }, PayloadCards: new[] { massive }),
                new NeowCriterion(NeowRelics.Find("lead_paperweight")!, SlotRequirement.Specific,
                    new[] { 1 }, PayloadCards: new[] { colorlessRare }),
            },
        }, 2_000_000);
    }

    /// <summary>
    /// A lobby whose players are offered from different Neow pools: P1 has every character, P2
    /// does not, so Kaleidoscope is in P1's positive pool only. The kernel holds one pool, so the
    /// factory keeps only the curse criterion; this proves that leaves nothing out.
    /// </summary>
    private static IEnumerable<(string Label, SearchCriteria Criteria, ulong Count)> NeowPoolCases()
    {
        var ctx = new NeowContext { Rules = _rules, PlayerCount = 2, AllCharactersUnlockedBySlot = new[] { true, false } };
        var curse = NeowGenerator.CurseCandidates(ctx)[0];

        yield return ("curse p1 + lead paperweight p2, kaleidoscope for p1 only", new SearchCriteria
        {
            Context = ctx,
            NeowRelicsWanted = new[]
            {
                new NeowCriterion(curse, SlotRequirement.Specific, new[] { 0 }),
                new NeowCriterion(NeowRelics.Find("lead_paperweight")!, SlotRequirement.Specific, new[] { 1 }),
            },
        }, 400_000);
    }

    /// <summary>
    /// A profile missing every card epoch one character has, and nothing else. Read off
    /// <see cref="_rules.Cards.EpochGates"/> rather than written out, so a patch that renames or
    /// adds one cannot quietly turn this into a fully-unlocked case that tests nothing.
    /// </summary>
    private static UnlockState MissingCardEpochs(Character character)
    {
        var missing = _rules.Cards.EpochGates[character.ToString()].Keys.ToHashSet();
        return UnlockState.FromRevealedEpochs(UnlockCode.Epochs
            .Where(e => !missing.Contains(e))
            .Select(GameHash.Slugify));
    }

    /// <summary>
    /// A partner missing the five shared relic epochs and both of the Silent's, which is roughly
    /// what a newer account looks like next to a finished one.
    ///
    /// Derived from <see cref="UnlockCode.Epochs"/> rather than written out, so a patch that adds
    /// an epoch cannot quietly turn this case into a fully-unlocked one that tests nothing.
    /// </summary>
    private static UnlockState PartlyUnlocked
    {
        get
        {
            string[] missing =
            {
                "Relic1Epoch", "Relic2Epoch", "Relic3Epoch", "Relic4Epoch", "Relic5Epoch",
                "Silent3Epoch", "Silent6Epoch",
            };
            return UnlockState.FromRevealedEpochs(UnlockCode.Epochs
                .Where(e => !missing.Contains(e))
                .Select(GameHash.Slugify));
        }
    }

    /// <summary>
    /// A scan rate as a phrase, matching what the web UI shows so the two never disagree about
    /// the same machine. Billions are B rather than the SI G: this is read by players.
    /// </summary>
    private static string Rate(long seeds, double seconds)
    {
        double rate = seeds / seconds;
        return rate >= 1e9 ? $"{rate / 1e9,8:N2} B seeds/s" : $"{rate / 1e6,8:N1} M seeds/s";
    }

    private static void Benchmark(GpuEngine engine)
    {
        Console.WriteLine("Throughput");

        var ctx = new NeowContext { Rules = _rules, PlayerCount = 2 };
        var candidates = NeowGenerator.CurseCandidates(ctx);
        var benchCriteria = new SearchCriteria
        {
            Context = ctx,
            NeowRelicsWanted = new[] { new NeowCriterion(candidates[0], SlotRequirement.All) },
        };
        if (!NeowPrefilterFactory.TryBuild(benchCriteria, out var p, out var packed, out var removed))
        {
            Console.WriteLine("  (could not build parameters)");
            return;
        }

        using var buffer = engine.Accelerator.Allocate1D(packed);
        using var removedBuffer = engine.Accelerator.Allocate1D(removed);
        var view = new NeowPrefilterView(buffer.View, removedBuffer.View);
        using var search = new GpuSeedScan(engine);

        // Warm-up launch: the first one pays for ILGPU's JIT, which would otherwise be
        // reported as the device being slow.
        _ = search.Scan(p, view, 1_000_000_000, 4 * 1024 * 1024).Count();

        foreach (long count in new[] { 64L << 20, 512L << 20 })
        {
            var sw = Stopwatch.StartNew();
            int hits = search.Scan(p, view, 1_000_000_000, count).Count();
            sw.Stop();
            Console.WriteLine($"  neow  {count,12:N0} seeds  {sw.Elapsed.TotalSeconds,7:F3}s  " +
                              $"{Rate(count, sw.Elapsed.TotalSeconds)}  {hits:N0} hits");
        }

        // The run stage on its own, with nothing downstream of it. A search reports a rate that
        // also carries the CPU re-check of every candidate the kernel yields, so measuring it
        // here is the only way to tell a slow kernel from a slow consumer.
        var runCriteria = new SearchCriteria
        {
            Context = new NeowContext { Rules = _rules, PlayerCount = 2 },
            Characters = new[] { Character.Ironclad, Character.Silent },
            Bosses = new[] { new BossCriterion(3, "QueenBoss") },
        };

        // A shop-only search, which stops at the bag shuffles and never generates an act. Worth
        // measuring apart from the act case: it is the same stage doing a completely different
        // amount of work, and it is the shape a shop search actually takes.
        var shopCriteria = runCriteria with
        {
            Bosses = Array.Empty<BossCriterion>(),
            ShopRelicsWanted = new[] { new ShopRelicCriterion(0, ShopRelics.All(_rules).First().Slug) },
        };

        foreach (var (label, criteria, counts) in new[]
                 {
                     ("run  ", runCriteria, new[] { 16L << 20, 128L << 20 }),
                     ("shop ", shopCriteria, new[] { 64L << 20, 512L << 20 }),
                 })
        {
            using var stage = GpuRunStage.TryCreate(engine, criteria);
            if (stage is null) continue;

            _ = search.Scan(stage.Params, stage.Views, 1_000_000_000, 4 * 1024 * 1024).Count();

            foreach (long count in counts)
            {
                var sw = Stopwatch.StartNew();
                int hits = search.Scan(stage.Params, stage.Views, 1_000_000_000, count).Count();
                sw.Stop();
                Console.WriteLine($"  {label} {count,12:N0} seeds  {sw.Elapsed.TotalSeconds,7:F3}s  " +
                                  $"{Rate(count, sw.Elapsed.TotalSeconds)}  {hits:N0} hits");
            }
        }

        Console.WriteLine();
    }

    private static void Report(GpuCheck check)
    {
        Console.WriteLine($"  [{(check.Passed ? "ok" : "FAIL")}] {check.Name,-22} {check.Detail}");
    }
}
