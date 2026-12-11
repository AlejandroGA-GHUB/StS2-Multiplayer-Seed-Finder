# Sts2 Multiplayer Seed Finder

A seed finder for **Slay the Spire 2**, multiplayer supported: 1 to 4 players. Shipped. **Nothing is in progress** — start
nothing without the user's go-ahead.

**Elite relics and shop relic slots 1 and 2 are PENDING, not rejected.** Both were investigated
and found feasible; both were deferred on the same dependency, a route input that the map graph
would have to supply. **The map graph now exists** (`Core/Map/`, 2026-09-04), so what is missing is
no longer the graph but a chosen ROUTE through it, which is a UI question. The analysis is done, so
re-deriving it wastes a session: read `Core/Acts/`, `Core/Map/` and the shop section of
`docs/GAME_MECHANICS.md` first, and ask before building.

**Capsule and Neow's Bones payloads are done** (2026-11-08), in `Core/Neow/NeowRelicPayload.cs`:
the relics Small and Large Capsule pull from the player's own bag, and the two relics plus curse
Neow's Bones deals. Searchable (`--relic large_capsule:p1:vajra,lantern`,
`--relic neows_bones:p2:golden_pearl,doubt`), shown on every result, GPU-ported
(`RelicPayloadFilter`), and checked by the Oracle and by `--verify-history` against real runs.
The relics and, since v0.113, the Bones CURSE are exact per player: both come off the player's
own `NonCombatGeneration` stream, and the curse is only unknown when a dealt capsule and another
drawing relic make it depend on claim order (`BonesCurse` returns null). Read the
"Relic payloads" part of `docs/GAME_MECHANICS.md` before touching it.

**Five Neow card payloads are done**, in `Core/Cards/NeowCardPayload.cs`, all searchable and
Oracle-verified draw-for-draw: Arcane Scroll and Hefty Tablet (2026-08-31), Massive Scroll and
Scroll Boxes (2026-10-27), Lead Paperweight (2026-10-31). They are THREE different chains, not
one with a count, under four `PayloadShape`s:

- **Rares** (the two scrolls) — N uniform picks over the character's rares.
- **MassiveScroll** — a rarity roll through `RollWithBaseOdds`, a pick, and an upgrade roll, over
  the character pool AND the colourless pool filtered to multiplayer-only cards. 17 cards, no
  Commons, so a Common roll always walks to Uncommon. Co-op only (`IsAllowed: players > 1`).
- **LeadPaperweight** — Massive Scroll's chain (rarity roll, pick, upgrade roll), 2 cards over
  the WHOLE colourless pool, no relic-side filter (solo still drops the multiplayer-only cards), either mode. Its own shape because the pool differs; the
  walk is shared (`NeowCardPayload.RollsRarity`).
- **ScrollBoxes** — not the factory at all. Two bundles of 2 commons then 1 uncommon, one shared
  used-card set across both. You keep a WHOLE BUNDLE, so two wanted cards must be in the same
  one, which is what `Offers` enforces and what the displays group by.

All four shapes are **GPU-ported** (2026-10-28, Lead Paperweight 2026-10-31, reading the
colourless table All Star already uploads), sharing the card stage as `Fight = 0` with a
per-slot `PayloadShapeOfSlot` saying which chain to walk. One stream per slot means one chain per
slot: two relics of the same shape merge by taking the deeper count, which only over-accepts,
but two DIFFERENT shapes on one slot make the planner decline and hand the search to the CPU.
Scroll Boxes' bundle rule is deliberately NOT in the kernel — it asks only whether the cards are
present, and `SeedSearcher` runs the same-bundle check on every candidate.

Two traps the Oracle caught or would catch: a Defect Claw bundle (1 in 100 per bundle) adds
NOTHING to the used-card set, so treating its three Claws as drawn moves the next bundle; and it
also skips that bundle's three draws, which makes the Defect's TOTAL Scroll Boxes cost
seed-dependent where `NeowRewardDrawCost` can only state the common case of 8.

Neow's Bones is the one pick whose draw cost is per SEED: its shuffle plus whatever the two relics
it deals draw (`NeowRelicPayload.BonesRewardDraws`). `RewardPriorDraws` counts it as zero and
`RewardPriorDrawsFor(seed)` adds it; the GPU card stage follows the shuffle itself. Null, and
declined on the GPU, only for a Defect dealt Scroll Boxes plus a drawing relic, where claim order
decides.

`docs/plan.md` holds the open queue, what was built, and the reasoning behind each decision.
**It is gitignored and exists only in the author's checkout** — it is personal working notes, so
a clone will not have it and nothing here depends on reading it.

## Scope — read this first

**Multiplayer supported, 1 to 4 players** (singleplayer added 2026-09-12). The headline product is still
*joint, per-player criteria*: "find a seed where P1 gets X and P2 gets Y."

**Why singleplayer now ships.** It was held back from the start because good singleplayer
finders already exist (SearchTheSpire, SearchTheSeed, sts.gg) and competing with them was not the point.
Custom run modifier support changed that: no other seed finding tool supports modifiers at all, so a solo
player now has a real reason to use this one. The user reversed the earlier "no singleplayer" rule on
that basis, and that rule should not be reinstated from older notes or history.

**The mode is derived, never assumed.** A lobby is multiplayer exactly when it has more than one player,
which is also the game's own test. Everything reads `SearchCriteria.IsMultiplayer` (or `players > 1` at the
edges); a hardcoded `isMultiplayer: true` anywhere is now a bug. What the mode changes, all verified or
read off the game:

- **Act selection.** Solo force-picks an act that is NOT a default act and has not been discovered, without
  a draw. Only Underdocks can be forced today, since Overgrowth, Hive and Glory are default acts. Getting
  either half wrong is invisible on any seed whose roll lands on the default act anyway, which is exactly
  how the first version of this shipped broken. See `RunGenerator.ForcedCandidate`.
- **Act length.** Every solo act is one room longer, which moves the encounters, the bosses and the chest
  floors (10/26/41 solo against 9/24/38 co-op).
- **Card pools.** Solo strips five multiplayer-only cards per character, all Uncommon or Rare. Commons are
  identical in both modes, so a match on an all-Common reward does not confirm the solo pool.
- **Neow's relic pool.** Silver Crucible and Winged Boots exist only solo, Massive Scroll only in co-op.

**Verified solo** (2026-09-12, seed `GCUEX7VHVF8W`, A10 Defect): `--verify` matched act selection, both
relic bags, every event, encounter and boss including the A10 second boss, all three Ancients, the UpFront
counter and the Act 1 map node for node; Neow's offer and the fight 1 reward matched in play. The solo
card pool is still **unconfirmed in play**, because that fight 1 was three Commons.

## Status

**Ported to v0.113.0** (2026-11-12): the one-draw shuffle (`Rng.UnstableShuffle`), the chest
award's extra draw, Neow's Bones on `NonCombatGeneration`, the new map placement and repair
rules, and the Fool (6th character, appended LAST in `ModelDb.AllCharacters`). Oracle, GPU and
`--verify` against a live A10 Fool run (`JKWWTCCLEL3H`, maps included) all pass. Blitz and Dread
runs are not predicted: Blitz has its own map, shops and odds.

**Beta moved to v0.114.0** (2026-12-01) with no draw-order change for Standard runs: a Fool
rebalance (tables only, via `--refresh`), and chest code that only differs for Blitz, a first-ever
run (Gorget), and Silver Crucible, whose owner's first chest now skips its roll entirely. That last
one is NOT modelled; see *Treasure chests* in `docs/GAME_MECHANICS.md`. Oracle 16/16, `--gpu-verify`
both branches, and `--verify-history` passes, with every vanilla solo v0.113.1 and v0.114.0 run
matching.

**Beta moved to v0.115.0** (2026-12-11) with nothing to port: every table and all 29 mirrored
methods are identical to v0.114.0. The one break was tooling: `UnlockState` gained an optional
fourth constructor parameter (`wongoPoints`, used only by an event's payout), so `--refresh` now
finds that constructor by shape rather than by parameter count. Oracle 16/16, `--gpu-verify` both
branches. No vanilla v0.115.0 run exists yet to check against.

**Both Steam branches, one build** (2026-11-18): main v0.111.1 and beta v0.113.0 (now v0.115.0), picked per
request (`?branch=`, `--branch`, the two buttons above the Lobby; default is the branch Steam has
installed, read from `appmanifest_2868840.acf`'s `BetaKey` by `GameInstall.Branch`). Everything a
branch changes is one `GameRules` (`Core/GameRules.cs`): its generated tables (`ActData.Main/Beta`,
`RelicPoolData.*`, `CardPoolData.*`) and four draw-order flags (`OneDrawShuffle`,
`ChestAwardShuffles`, `BonesOnNonCombatGeneration`, `NewMapRules`). It rides on
`NeowContext.Rules`, so every search carries one; there are no global tables left. Caches key on
the branch, the GPU takes the flags as ints, and baselines are per branch
(`baselines/*.{main,beta}.json`). Main's Bones curse comes off the run's shared Niche stream, so it
is promised only when certainly first (`CurseIsCertainOnNiche`, and `MovesCurse` validation). The
Oracle, `--refresh`, `--doctor` and `repair.bat` can only check the branch Steam has installed;
`--gpu-verify` runs both, and `--verify-history` picks each run's branch from its build. Verified
2026-11-18 with Steam on main: Oracle 16/16, `--doctor` all OK, `--gpu-verify` both branches, and
`--verify-history` 19/19 (v0.109/v0.111 runs through main, the v0.113.0 run through beta).

**Acts 1–3 complete, and confirmed in play.** Neow's *full* offer — the curse-branch relic
and both positive options — per player slot. Acts 2/3 generation is verified against a real
singleplayer run save; all 7 Ancients' relic offers are oracle-verified. The user has since
played multiple co-op runs whose relics, bosses and Act 1 map matched the prediction exactly
(2026-07-26).

Multiplayer generation is now verified end to end against a real co-op run (2026-07-28,
seed `8NZJ8J63RAKH`, v0.109.1, A10): acts, every boss including the A10 second, Ancients,
encounter order and shop relics all matched. Past co-op runs live in `saves/history/`, which is
why no partner was needed. See "What a singleplayer `--verify` run does and does not prove".

That same run also confirms the two things added 2026-07-29, both against the game rather than
against our own reading of it. **Card rewards**: floors 2 and 3 were both Monster rooms, and all
four rewards (2 players x 2 fights) matched exactly, once P1's Hefty Tablet cost was applied —
which closes the last open verification item on the card chain. **Chests**: all three acts matched
once the floor-6 `?` room that became a treasure room was counted, and every remaining difference
is a relic the run records someone taking out of the shared bag first.

Searchable criteria, all combinable in one search: **Neow relics** (a LIST since 2026-08-08,
each with its own slot rule, shaped exactly like the Ancient criteria — see `NeowPlan` and
`NeowCriterion`), the **cards Arcane Scroll and Hefty Tablet hand over** (2026-08-31, carried on
the Neow criterion itself so relic and cards stay one question about one player), **Act 1 map**,
**boss**
(per act, and negatable), **event** (per act, "within the first n"), **Ancient** (optionally
offering a given relic), **card rewards for fights 1 to 3** (per player, in pick order or in any
permutation), the **shop's third
relic slot** (per player, per shop visit), and each act's **treasure chest** (per act), plus what
the **Specialized**, **All Star** and **Draft** run modifiers hand each player (per player,
Custom runs only).
**Ascension 10** adds the final act's second boss, which two boss criteria can pin as a pair —
and from fight 2 ascension also affects card rarity, via Scarcity at A7+.

**Custom run modifiers: four SEARCHABLE, seven inert, five still out** (2026-10-10).
`Core/Modifiers/`. Searchable: **Specialized** (five copies of one card), **AllStar** (five
colourless cards), **Draft** (ten rewards of three, one taken from each) and **CharacterCards**
(another character's pool added to every card reward). Seven more are INERT, meaning they change
nothing predicted here, so any subset of them is indistinguishable from all seven and the UI
offers them as one switch: Hoarder, Flight, Midas, Murderous, NightTerrors, Terminal, CursedRun.

Still out, each for a reason worth not re-deriving: **SealedDeck** moves the card rarity pity
counter, so a draw count cannot express what follows it; **Vintage** swaps monster-room card
rewards for relics and drains the SHARED bag chests read from; **DeadlyEvents** edits the relic
bags and room odds; **BigGameHunter** rebuilds the map with 2.5x elites; **Insanity** is counted
(30 draws) so it is safe to tick, but its cards are not named yet.

Four things that are easy to get wrong:
- **Any modifier at all deletes Neow's offer** (`Neow.GenerateInitialOptions` only builds it when
  `Modifiers.Count <= 0`), so a Neow criterion and a modifier can never both be satisfied.
  `SeedSearcher.Validate` refuses the pair and the web panel clears itself rather than building it.
- A forced option **draws off the same stream the fight card rewards use**, so it shifts fights 1
  to 3. That is why `SearchCriteria.RewardPriorDraws` is the ONLY place prior draws are counted:
  an earlier version had the CLI deriving its own and the two disagreed, so the search matched on
  one number and printed rewards read from another.
- **CharacterCards is six tickboxes, not one** (the game expands it per `ModelDb.AllCharacters`,
  which is why a clean install shows 21 tickboxes for 16 classes). Its order is the game's, NOT
  our `Character` enum's, and it adds nothing to a player already playing that character.
- `Darv` gates Pandora's Box on `Modifiers.Any(m => m.ClearsPlayerDeck)`, the one place modifier
  IDENTITY reaches generation. True for Insanity, Draft and SealedDeck only.

Read the modifier section of `docs/GAME_MECHANICS.md` before touching `Core/Modifiers/`.

**Act maps are drawn, not searched** (2026-09-04). `Map Visual`, beside Copy on any result, swaps
the results for all three act maps side by side. It is display-only and sits off the search path
entirely: its own rng stream, computed once for one seed. See the map section of
`docs/GAME_MECHANICS.md` before touching `Core/Map/`.

**Map node art comes from `images/ui/run_history/`, and only from there.** It is the one COMPLETE,
full-colour icon set: all 13 bosses, all 8 Ancients, and the room types. `images/map/placeholder/`
and `images/packed/map/ancients/` are white silhouettes the game tints at runtime, and the first
is missing three bosses outright. Room-type icons are not files at all but regions of a sprite
sheet. All of it was got wrong at least once, so read `docs/WEB_APP_SPECS.md` §4 before changing
where art is read from.

Bosses, events and chests are run-level, not per-player, so unlike Neow, the Ancients, card
rewards and shop relics they take no slot rule. A chest is run-level for a specific reason: it is
a SHARED pick, so the seed fixes what is on the table and the party votes on who takes it. All of
them need `--characters`, because they come out of the same run generation. Card and shop
criteria need it too, for a different reason: the pools are the character's.

```
dotnet build -c Release
seed-finder.bat                                                             # web UI: build, serve on 5173, open a browser
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --relic silken_tress --players 2 --require all
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --relic silken_tress:all --relic golden_pearl:p2
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --act1 underdocks --relic silken_tress --require all
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --boss 3:queen --event 2:zen_weaver:4 --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --boss 3:!queen --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --ascension 10 --boss 3:queen --boss 3:aeonglass --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --card p1:anger --card p2:deflect --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --shop p1:belt_buckle --shop p2:orrery:2 --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --chest 1:vajra --chest 1:war_paint --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --card p1:offering:2 --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --relic arcane_scroll:p1:aggression --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --relic lead_paperweight:p1:prowess --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --relic large_capsule:p1:vajra,lantern --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --card p1:anger --neow-pick p1:massive_scroll --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --specialized p1:claw --characters defect,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --all-star p1:prowess --players 2   # no --characters needed
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --draft p1:anger --draft p1:offering --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --card p1:claw --character-cards defect --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --modifier midas --modifier hoarder --boss 3:queen --characters ironclad,silent
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --explain 0BUJY7ZRE8TP --players 2
# act maps are web-only (Map Visual on a result); the CLI checks them via --verify
dotnet run -c Release --project src\Sts2.SeedFinder.Oracle              # differential test vs sts2.dll
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --gpu-verify # GPU kernels vs Core (no GPU needed)
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --gpu-bench  # ... and measure this machine
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --verify     # diff act generation vs the run in progress
dotnet run -c Release --project src\Sts2.SeedFinder.Cli -- --verify-history --verbose  # ... vs every finished run
```

**Run the Oracle after any change to Core, and after every game patch.** It loads the real
`sts2.dll` and asserts our port still matches, for the branch Steam has installed (`--branch`
forces one). All 16 pass on main v0.111.1 and beta v0.113.0, v0.114.0 and v0.115.0; beta rules against main fail six,
which is the Oracle telling the branches apart.

**Run `--verify` after any change to `Core/Acts/` or `Core/Map/`.** It checks the act/boss/Ancient
chain against a save the game itself wrote, and diffs each act map node-for-node against the
topology the game serialized — see "Run saves are the Act 2/3 oracle" below. Maps are built on
ENTERING an act, so a fresh run only carries act 1's and the other two are skipped silently.

**Run `--verify-history` too.** It needs no live run and it is the only check that covers the
co-op path, since a solo multiplayer lobby cannot be started. Expect some older runs to be
skipped (different build) or reported under "Lobby": generation depends on state a finished run
does not record, and the verifier fits a partner unlock state rather than pretending to know it.
Runs on the current build should match with no fitting at all.

### Terminology — important
The user asked for "Act 1 boss relic". StS2 has **no Boss relic rarity** and no boss relic
reward. Silken Tress is `RelicRarity.Ancient` and is offered by **Neow**, the Ancient at the
*start* of Act 1, as one of the "curse" options (take a curse, get a relic). v1 targets that.
Silken Tress is also reachable via `EventRelicPool` (random events) — not yet modelled.

"Ancients" are act-opening NPCs (Neow, Darv, Vakuu, Tezcatara, Pael, Tanx, Orobas, Nonupeipe).

## Where the detail lives

`docs/GAME_MECHANICS.md` holds what was learned by decompiling the game. It is not loaded
automatically, so **read the relevant section before you touch the matching code** rather than
working from memory. Each of these records something that was got wrong at least once:

| Before changing | Read |
|---|---|
| `Core/MegaRandom.cs`, `Core/Rng.cs`, `Core/GameHash.cs` | *Seeds*, *RNG*, *Slugs*, *The multiplayer key* |
| `Core/Neow/` | *The Neow chain* |
| `Core/Acts/RunGenerator.cs`, `ActData.cs` | *Acts 2/3*, *Run saves are the Act 2/3 oracle*, *Ascension 10*, *Boss discovery order*, *MP-specific differences* |
| `Core/Acts/` shop relics | *Shops: the third relic slot IS predictable* |
| `Core/Acts/ChestRelics.cs` | *Treasure chests* |
| `Core/Map/` | *Act maps* — the own-rng property, the three forced rows, and the three traps |
| `Core/GameRules.cs`, anything branch-specific | *Two branches at once* |
| `Core/Modifiers/` | *Custom run modifiers* — why the enum order is load-bearing, and what a modifier does to Neow and to the Rewards stream |
| `Core/Cards/` | *Card rewards, fights 1 and 2* (the mechanics; the cap is now `MaxPredictableFight` = 3) |
| `Core/Cards/NeowCardPayload.cs` | *The Neow chain*, payload section: why a payload is one draw per card, and why none of them unlocks a fight-1 rare |
| `Core/Ancients/` | *Ancients' offers* |
| Search criteria, the web pickers | *Bosses and events as search criteria* |
| `Web/Assets/` | *Localization strings*, *Card art*, and `WEB_APP_SPECS.md` §4 for map node art |
| Interpreting a `--verify` result | *What a singleplayer `--verify` run does and does not prove* |
| Regenerating data tables | *Decompiling* (though `sts2seed --refresh` does this without decompiling) |
| `Gpu/` | `docs/GPU.md` — what is ported, what is not and why, and the narrowing rule |
| Reading a verifier's output | `docs/VERIFICATION.md` — what each harness can and cannot prove |

Other documents: `docs/plan.md` (open queue, what shipped, and the reasoning behind each feature),
`docs/WEB_APP_SPECS.md` (the web UI, and where the player's files live), `docs/GPU.md` (the
accelerator), `docs/VERIFICATION.md` (what each harness proves), `docs/PATCH_RECOVERY.md`
(what a user does after a patch).

## Game facts (derived by decompiling v0.109.1; port re-confirmed against v0.115.0 by the Oracle)

Install: `C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2\`
Game logic: `data_sts2_windows_x86_64\sts2.dll` — 9.6 MB, **.NET 9, unobfuscated**.
Version metadata lives in `release_info.json` (`version`, `commit`, `main_assembly_hash`).

### Provenance rules (read before adding code that mirrors the game)
Reading decompiled code to understand behavior is normal modding practice; MegaCrit ships
`0Harmony.dll` inside the game. Redistributing their code is the line we do not cross.

- Write **behavior**, not transcription. Reimplement from understanding; don't paste.
- Where output must be bit-identical (RNG, hashing), a close port is unavoidable — keep those
  files small, isolated, and clearly commented as ports.
- **Check upstream licenses.** `MegaRandom` is not MegaCrit IP: xoshiro256** is public domain
  (CC0, Blackman & Vigna) and the C# shape comes from Redzen (MIT, © Colin D. Green). The MIT
  notice is reproduced in that file and **must stay there**.
- Game data we encode (relic names, pool ordering) is factual, but keep it to what the feature
  needs rather than bulk-exporting their content.
- No game assets, ever — no art, audio, or localization strings.

### Confounders — must be explicit inputs, never silent defaults
`UnlockState`, Standard vs Custom, player count, game version, and **ascension** — the last
only at A10, and only for the final act's second boss. Player slot order and party composition
are confirmed NOT to affect upfront generation (see above).

`UnlockState` is the one that bites in practice, and the web app now reads it from
`progress.save` rather than assuming everything is revealed (`Core/Saves/`, `/api/profile`).
`?unlocks=all` forces the old assumption, for predicting a lobby that is not yours. Verified
end to end: hiding a single relic epoch changes two of the three act bosses and reorders the
whole shop sequence.

**A PARTNER's unlock state is an input too, since 2026-09-01.** It is per player, the run's is
the union, and the bags are shuffled one per player off one stream. Up to v0.111 a partner
missing epochs moved the bosses for the WHOLE party; since v0.113 a shuffle is one draw whatever
its length, so it now reaches the party only through the union. `Import Friend Epoch`
in the Lobby panel takes their dropped `progress.save` or a `UnlockCode` string;
`SearchCriteria.PlayerUnlocks` carries it and `UnlocksFor(slot)` resolves per-slot card pools.
Read the unlock section of `docs/GAME_MECHANICS.md` before touching any of it, including the
measured example of what moves and what does not.

## Architecture

Hybrid, as planned: the hot search path is our own fast C# (`Core`), with a `sts2.dll`-backed
**Oracle** proving the port matches the real game and catching patch drift.

- `src/Sts2.SeedFinder.Core` — `MegaRandom` (xoshiro256**), `Rng`, `GameHash` (XXH64 via
  `System.IO.Hashing`), `SeedCodec`, `SeedSearcher`, `Neow/`, `Acts/`, `Ancients/`, `Cards/`,
  `Map/`, `Modifiers/`. `Map/` is the odd one out: it draws from its own per-act stream, feeds no
  criterion, and nothing else in `Core` depends on it. `Modifiers/` is the opposite: it feeds a
  criterion AND changes how `Cards/` must be read, since a modifier's forced Neow option spends
  part of the same `Rewards` stream.
- `src/Sts2.SeedFinder.Cli` — `sts2seed` executable. Two jobs in one binary: the scriptable
  front end onto the same `Core` the web UI drives, and the host of `--verify`.
- `src/Sts2.SeedFinder.Web` — local web UI (`seed-finder.bat`, or
  `dotnet run -c Release --project src\Sts2.SeedFinder.Web`, then http://localhost:5173).
  Minimal API + static HTML/CSS/JS, no npm. Relic and card art **and descriptions** are read
  from the player's own game install at runtime and never committed — see `docs/WEB_APP_SPECS.md` §4
  for the provenance boundary and `Assets/` for the Godot PCK / BC7 / S3TC readers.

  Two things about hosting the static UI that cost real debugging time, both now fixed in code:
  `wwwroot` is **not** copied to the build output by the Web SDK (publish only), and the
  static-web-assets manifest that would otherwise point back at the project folder is loaded
  **only in Development**. So a Production run of the built exe served `/api/*` fine and 404'd
  every page. `Program.cs` pins `ContentRootPath` to `AppContext.BaseDirectory` and the csproj
  copies `wwwroot` on build. Static responses also send `Cache-Control: no-cache`, because
  Chrome otherwise heuristically caches `app.js` and silently keeps running a stale copy while
  the server serves the new one.
- `src/Sts2.SeedFinder.Oracle` — loads the real `sts2.dll` by reflection (no compile-time
  reference), so it fails gracefully when the game isn't installed.
- `src/Sts2.SeedFinder.Gpu` — **optional** accelerator (ILGPU: CUDA, OpenCL, CPU fallback).
  `Core` does NOT reference it, and never should: the accelerator plugs in through
  `SeedSearcher`'s `candidateIndices` parameter, which may only NARROW which indices get
  examined. Every candidate still goes through the whole CPU criteria chain, so an accelerated
  search returns the same set, and a stage that cannot model something declines rather than
  guessing. A GPU is never required to build or run; `STS2_GPU=off` disables it,
  `cuda`/`opencl`/`cpu` force a backend.

  Ported: acts, Neow (both branches), card rewards, the three modifier payloads, all five Neow
  card payloads, the capsule and Neow's Bones relic payloads, and run generation for bosses, events, Ancient identity and shop relics. Not
  ported: treasure chests and Ancient offers.
  **Read `docs/GPU.md` before touching `Gpu/`** — it has why each unported thing is unported, and
  the tricks the kernels use instead of materialising a shuffle.

### Where the player's files live
Install (art, descriptions, version), saves (unlocks, runs, history) and presets each have their
own lookup and their own override: `Assets:GameDirectory`, `STS2_SAVE_DIR`, `STS2_PRESET_DIR`.
An explicit override never falls back — a wrong path fails loudly rather than silently using
someone else's profile. `Core/Install/GameInstall.cs`, `Core/Saves/SaveLocations.cs` and
`Web/Presets/PresetStore.cs`; the detail is in `docs/WEB_APP_SPECS.md`, "Finding the player's
files".

### Four verification harnesses, and they cover different failure modes
- **Oracle** — each *function* against the game's own compiled code. Headless, no run needed.
  The only reason the fast path can be trusted, and the patch-drift alarm.
- **`--verify`** — the *wiring*, against `current_run.save`. Needs a run in progress.
- **`--verify-history`** — the same wiring against every finished run on disk. The only one that
  reaches co-op or shop relics.
- **`--gpu-verify`** — the *kernels*, held to `Core` rather than to the game. Needs no GPU.

Correct pieces wired in the wrong order pass the Oracle and fail `--verify`. A patch that changes
`NextFloat` fails the Oracle immediately. **Read `docs/VERIFICATION.md`** for what each one can
and cannot prove, and for why the `planner` checks exist on top of the kernel ones.

**Phase 0 spike resolved:** the RNG/hash primitives (`Rng`, `StringHelper`, `MegaRandom`) run
headless with **no Godot runtime and no `ModelDb` init**. Higher-level generation (`ModelDb`,
acts, pools) is untested and may still need Godot — retest when Phase 2 needs it.

**Seed space:** the 2³² figure other tools advertise came from the pre-0.107.1 32-bit hash. The current
hash is **XXH64 (64-bit)**, so the hash space is not enumerable. `SeedCodec` instead enumerates
the **seed-string** space (34¹² ≈ 2.4×10¹⁸) by index, which is deterministic, sortable and
resumable. Fine in practice — per-player odds are ~1/9, so matches are dense.

## Conventions
- C# / .NET 10 (SDK 10.0.101 installed). Chosen so ported code can be diffed line-by-line against
  decompiled source.
- Mirror the game's own names (`RunRngSet`, `PlayerRngSet`, `UpFront`) so cross-referencing stays cheap.
- Version-stamp every result with the game version it was computed for.
- Any behavior marked *wiki-sourced* above is unverified — confirm against decompiled source or a live run
  before relying on it.

## Environment
- Windows. PowerShell 5.1 is the default shell (no `&&`; use `;` / `if ($?)`). Bash tool also available.
- Verification from Phase 2 onward needs a **real co-op partner** (two accounts or a tester).
