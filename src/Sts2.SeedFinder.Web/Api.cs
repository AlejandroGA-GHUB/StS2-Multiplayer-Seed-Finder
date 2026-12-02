using Microsoft.Extensions.Primitives;
using Sts2.SeedFinder.Core;
using Sts2.SeedFinder.Core.Acts;
using Sts2.SeedFinder.Core.Ancients;
using Sts2.SeedFinder.Core.Cards;
using Sts2.SeedFinder.Core.Modifiers;
using Sts2.SeedFinder.Core.Neow;
using Sts2.SeedFinder.Core.Saves;
using Sts2.SeedFinder.Web.Assets;

namespace Sts2.SeedFinder.Web;

// ---- Wire shapes --------------------------------------------------------------------------

/// <param name="Note">A gate worth knowing about before you search for it, or null.</param>
/// <param name="Description">What the relic does, in the game's own words, or null when the
/// text is unavailable (no install, or a bundled export without descriptions).</param>
/// <param name="Mode">
/// "singleplayer" or "multiplayer" when the relic only exists in that kind of run, else null. Sent
/// rather than filtered here because the catalog is loaded once and the lobby size changes after.
/// </param>
public sealed record RelicDto(
    string Slug, string Name, string Group, string? Note, bool HasArt, string? Description,
    string? Mode = null);

public sealed record AncientDto(
    string Id, string Name, int[] Acts, bool SeedDetermined, string? DeckNote, RelicDto[] Relics);

/// <param name="Maps">
/// Which of the act's maps can produce this. Only Act 1 has more than one, and its two maps
/// have disjoint boss lists — so the UI can say that choosing a boss also pins the map.
/// </param>
/// <param name="Description">
/// For events, the text the game shows on arriving at one. Null for bosses, and for an event the
/// install has no localization for.
/// </param>
public sealed record ActThingDto(string Slug, string Name, string[] Maps, string? Description = null);

/// <summary>What one act can contain, for the boss and event pickers.</summary>
public sealed record ActContentDto(int Act, string[] Maps, ActThingDto[] Bosses, ActThingDto[] Events);

/// <param name="Rarity">Common, Uncommon or Rare — the only three a combat reward can roll.</param>
/// <param name="MultiplayerOnly">
/// True for the five cards per character a solo run strips from the pool. The catalog ships the
/// co-op pool with this flag so the page can drop them for a one-player lobby.
/// </param>
public sealed record CardDto(
    string Slug, string Name, string Rarity, bool HasArt, string? Description, bool MultiplayerOnly = false);

/// <summary>One character's reward pool, for that player's card picker.</summary>
public sealed record CardPoolDto(string Character, CardDto[] Cards);

/// <summary>
/// A relic that can fill a merchant's third slot.
/// </summary>
/// <param name="Character">
/// The character whose own pool contributes it, or null when it is shared. A character's relic
/// only ever reaches that character's shop, so the picker greys it out for everyone else.
/// </param>
public sealed record ShopRelicDto(
    string Slug, string Name, string? Character, bool HasArt, string? Description);

/// <summary>
/// A relic a treasure chest can offer: the shared pool's Common, Uncommon and Rare entries.
///
/// No Character field, unlike <see cref="ShopRelicDto"/>. A chest pulls from the SHARED bag, so
/// no character's own relic can ever be on the table and the party does not narrow the list.
/// </summary>
public sealed record ChestRelicDto(
    string Slug, string Name, string Rarity, bool HasArt, string? Description);

/// <summary>
/// A playable character. <paramref name="Name"/> is the enum name the rest of the API speaks;
/// <paramref name="Slug"/> is what the art endpoint takes.
/// </summary>
public sealed record CharacterDto(string Name, string Slug, bool HasArt);

/// <summary>
/// A Neow option that touches a player's card stream, and how.
/// </summary>
/// <param name="PayloadCards">
/// How many cards this tool can NAME for the relic: 1 for Arcane Scroll, 3 for Hefty Tablet,
/// Massive Scroll and Lead Paperweight's 3 and 2, Scroll Boxes' 6, and 0 for the rest. Non-zero is what makes the payload picker appear on a Neow row.
/// </param>
/// <param name="Draws">
/// Draws it takes off that player's Rewards stream before the first fight rolls, which is what
/// shifts their card rewards. Zero for every option not listed here.
/// </param>
/// <param name="DefectDraws">
/// The same for a Defect. Only Scroll Boxes differs, by the two extra all-Claw checks it rolls.
/// </param>
/// <param name="PoolKind">
/// Which pool this relic's payload draws from, because the three shapes do not share one:
/// <c>rares</c> for the scrolls, <c>mp_only</c> for Massive Scroll (the character pool and the
/// colourless pool, both filtered to multiplayer-only cards), <c>low_rarities</c> for Scroll
/// Boxes (commons and uncommons) and <c>colorless</c> for Lead Paperweight (the whole colourless
/// pool, whoever the player is). The page needs it to offer the right cards, and it is sent
/// rather than hardcoded there so a second copy of the rule cannot drift from Core.
/// </param>
/// <param name="BundleSize">
/// For Scroll Boxes, how many of the cards are handed over together: you keep a whole bundle,
/// so two wanted cards have to be in the same one. Zero for the shapes that put everything in
/// front of you at once and let you keep one.
/// </param>
public sealed record NeowCardRelicDto(
    string Slug, string Name, int PayloadCards, int Draws, int DefectDraws, string? Mode = null,
    string PoolKind = "rares", int BundleSize = 0);

/// <param name="BossArtSlugs">Boss slugs the install can serve node art for.</param>
/// <param name="AncientArtSlugs">
/// Ancient slugs the install can serve node art for. Separate from <see cref="AncientDto"/>
/// because it covers Neow as well, which opens Act 1 but has no searchable offer and so is not
/// in the Ancients list at all.
/// </param>
/// <param name="DriftWarning">
/// Set when the installed game's logic differs from the build this checkout was verified
/// against, or when mods are installed. Either makes predictions wrong in a way that looks
/// fine, so it is stated at the top of the results rather than hidden in a tooltip.
/// </param>
/// <param name="AppVersion">
/// This tool's version, so the header can state it without anyone pressing the update button.
/// The check against GitHub is a separate, opt-in call: see <c>/api/update</c>.
/// </param>
/// <param name="MaxFight">
/// <see cref="Sts2.SeedFinder.Core.Cards.CardRewardGenerator.MaxPredictableFight"/>, so the card
/// picker offers exactly the fights the search will accept instead of carrying its own copy of
/// the number.
/// </param>
/// <param name="RareFights">
/// Indexed by ascension: the fights that can offer a Rare there, from
/// <see cref="Sts2.SeedFinder.Core.Cards.CardRewardGenerator.RareFights"/>. Fights 2 and 3 below
/// A7, only fight 3 from A7 on, where Scarcity leaves just its last card able to roll one.
/// </param>
public sealed record CatalogDto(
    string GameVersion, string AppVersion, int MaxFight,
    string? DriftWarning, string AssetProvider, string AssetStatus,
    RelicDto[] NeowCurses, RelicDto[] NeowPositives, RelicDto[] NeowCoinFlip,
    AncientDto[] Ancients, CharacterDto[] Characters, string[] Act1Maps, ActContentDto[] ActContent,
    CardPoolDto[] CardPools, ShopRelicDto[] ShopRelics, ChestRelicDto[] ChestRelics,
    string[] AncientArtSlugs, string[] EventArtSlugs, string[] BossArtSlugs,
    NeowCardRelicDto[] NeowCardRelics, ModifierDto[] Modifiers, int[][] RareFights,
    CardDto[] ColorlessPool, NeowRelicPayloadKindDto[] NeowRelicPayloads,
    CapsuleRelicDto[] CapsuleRelics, CardDto[] BonesCurses,
    string Branch, string? InstalledBranch, GameBranchDto[] Branches);

/// <summary>
/// One Steam branch the page can predict for, as the branch buttons show it. <paramref name="Version"/>
/// is the installed game's own version when Steam has this branch, else the build it was verified on.
/// </summary>
public sealed record GameBranchDto(string Slug, string Label, string Version, bool Installed);

/// <summary>
/// What the local game install knows about this player, for the "sync from my save" button.
/// </summary>
/// <param name="SearchedIn">
/// Where we looked, populated only when nothing was found. Shown rather than swallowed, because
/// "no save found" is otherwise indistinguishable from a bug, and the fix is usually to point
/// <paramref name="OverrideVariable"/> at the right folder.
/// </param>
/// <param name="FullyUnlocked">
/// Whether every epoch is revealed. When false the defaults are wrong, not merely optimistic:
/// locked content shrinks the relic pools, which changes how many draws each shuffle costs and
/// so moves every later draw in the run.
/// </param>
/// <param name="Lobby">The run in progress, if any, so its settings can be copied in.</param>
/// <param name="Code">
/// This profile's own epochs as a shareable code, so the person running the tool can hand their
/// state to someone else's lobby as easily as they can import one.
/// </param>
/// <param name="SoloForcedActs">
/// Per act, the map a SOLO run on this profile is handed without a roll, or null when that act is
/// rolled. Worked out here with the same rule the search uses, so the page cannot disagree with it.
/// </param>
public sealed record ProfileDto(
    bool Found, string? Path, string[] SearchedIn, string OverrideVariable,
    int RevealedEpochs, int TotalEpochs, bool FullyUnlocked,
    string[] DiscoveredActs, LobbyDto? Lobby, string? Code, string?[]? SoloForcedActs = null);

/// <summary>
/// The OS and runtime, named the way somebody reading a bug report would name them.
/// </summary>
public static class PlatformInfo
{
    /// <summary>
    /// Windows 11 identifies itself as <c>10.0.x</c> through every version API .NET can reach:
    /// Microsoft kept the major version at 10 and separated the two releases by build number,
    /// 22000 being the first Windows 11 build. Reported raw, a report from Windows 11 reads
    /// "Windows 10", which is precisely the kind of small wrongness that makes a reader distrust
    /// the rest of the block.
    ///
    /// <c>Environment.OSVersion</c> rather than the description string because .NET Core 3.0 and
    /// later resolve it through RtlGetVersion, so compatibility shimming cannot lie to it.
    /// </summary>
    public static string Describe()
    {
        var framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;

        if (OperatingSystem.IsWindows())
        {
            var v = Environment.OSVersion.Version;
            return $"Windows {(v.Build >= 22000 ? 11 : 10)} (build {v.Build}) / {framework}";
        }

        return $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription} / {framework}";
    }
}

/// <summary>
/// One act's map, flattened for drawing.
///
/// Sent as a node list plus edges rather than as a grid, because the grid is mostly empty: a
/// 7-wide act map holds roughly 60 nodes across 16 rows of 7 cells. Coordinates are the ones the
/// game itself would save, post-layout, so what is drawn here is positioned the way the in-game
/// map is.
/// </summary>
/// <param name="Act">Display name, e.g. "Overgrowth".</param>
/// <param name="Boss">The boss this act ends with, so the map can be read without the results.</param>
/// <param name="SecondBoss">Only at A10, and only on the final act.</param>
/// <param name="AncientArt">
/// Slug for <c>/api/asset/ancient/</c>, or null when this install has no art for it. Sent as a
/// presence check rather than a URL so the page never requests art that is not there.
/// </param>
/// <param name="BossArt">Same, for <c>/api/asset/boss/</c>. Null for the Spine-animated bosses.</param>
public sealed record MapActDto(
    int Index, string Act, string Boss, string? SecondBoss, string Ancient,
    string? AncientArt, string? BossArt, string? SecondBossArt,
    int Width, int Height,
    MapNodeDto[] Nodes, MapNodeDto Start, MapNodeDto BossNode, MapNodeDto? SecondBossNode);

/// <param name="Type">Lowercase point type: monster, elite, shop, rest_site, treasure, unknown, boss, ancient.</param>
/// <param name="Children">Coordinates this node leads to, as "col,row" strings.</param>
public sealed record MapNodeDto(int Col, int Row, string Type, string[] Children);

/// <summary>
/// The machine half of a bug report: everything about this install that a reader would need and
/// a reporter would never type correctly.
///
/// Assembled server-side because most of it only exists here (the assembly hash, the accelerator
/// actually in use, the verified baseline), and returned as fields rather than as finished prose
/// so the wording lives with the rest of the page's copy.
///
/// Deliberately absent: the save file's PATH, which carries a Steam id, and the folders searched
/// when no save was found. GitHub issues are public, and neither adds anything a maintainer
/// could act on.
/// </summary>
/// <param name="Repository">
/// Where reports go, as "owner/repo". Follows <c>Updates:Repository</c> so a fork collects its
/// own rather than sending strangers' reports upstream.
/// </param>
public sealed record ReportDto(
    string Repository, string ToolVersion, string GameVersion, string VerifiedVersion,
    string Drift, bool HasMods, string? DriftWarning,
    string Engine, string Device,
    bool ProfileFound, int RevealedEpochs, int TotalEpochs,
    string Platform);

/// <summary>
/// What an imported partner's <c>progress.save</c> turned out to say.
/// </summary>
/// <param name="Missing">
/// The epochs that profile has NOT revealed, named for a reader. An empty list is the good news
/// case and says so plainly; a short list is the one worth reading, because those are exactly
/// the pools that will be a different size from the ones a default prediction assumes.
/// </param>
public sealed record EpochImportDto(
    string Code, int Revealed, int Total, bool FullyUnlocked, string[] Missing);

/// <param name="Characters">Character names in lobby order, which is what decides each slot's RNG.</param>
public sealed record LobbyDto(string? Seed, string[] Characters, int Ascension, bool IsMultiplayer);

public sealed record NeowOfferDto(int Slot, string[] Positives, string Curse);

/// <param name="Bosses">
/// Every boss the act ends with, in order: one normally, two on the final act at A10+.
/// </param>
/// <param name="Events">
/// The head of the act's event queue, in order. Empty until a character is picked for every
/// player, because it comes out of the same generation the bosses and Ancients do.
/// </param>
public sealed record ActDto(int Act, string Name, string[] Bosses, string Ancient, string[] Events);

/// <summary>One possible offer plus the deck state that produces it.</summary>
public sealed record BranchDto(string Condition, string[] Relics);

/// <summary>An Ancient's offer for one player. More than one branch means the deck decides.</summary>
public sealed record SlotOfferDto(int Slot, BranchDto[] Branches);

public sealed record AncientOfferDto(int Act, string Ancient, SlotOfferDto[] Slots);

/// <summary>
/// The card reward one player is offered after the first fight.
/// </summary>
/// <param name="Cards">Three slugs, in the order the reward screen shows them.</param>
/// <param name="Potion">Whether a potion drops alongside, which the same stream decides.</param>
/// <param name="Fight">
/// Which fight, 1-based. Fight 1 is forced by the map; anything beyond assumes the party walked
/// straight into another Monster room.
/// </param>
public sealed record FirstFightDto(int Slot, string[] Cards, bool Potion, int Fight = 1);

/// <summary>
/// The third-slot relic each of one player's shops will stock, in visit order. Index 0 is the
/// first merchant that player walks into, not a floor, so skipping a shop shifts the rest along.
/// </summary>
public sealed record ShopSequenceDto(int Slot, string[] Relics);

/// <summary>
/// One relic on the table at an act's treasure chest.
/// </summary>
/// <param name="Rarity">
/// Exact. It is rolled on a run-level stream nothing else in the game touches.
/// </param>
/// <param name="Alternates">
/// What arrives instead, in order, for each relic of this rarity already taken out of the shared
/// bag by an elite reward, a merchant's stock or a relic event. Empty when the deque is spent.
/// </param>
public sealed record ChestSlotDto(string Rarity, string Relic, string[] Alternates);

/// <summary>
/// An act's chest. Run-level, not per player: one relic is rolled per player and the whole party
/// votes on the set, so the seed fixes what is offered but not who ends up with it.
/// </summary>
public sealed record ChestDto(int Act, int Floor, ChestSlotDto[] Slots);

/// <summary>
/// What a Neow relic would hand this player if they took it.
/// </summary>
/// <param name="Cards">
/// One rare for Arcane Scroll, three for Hefty Tablet, in the order the factory produced them.
/// </param>
/// <remarks>
/// Reported for every offer that contains one of those two, whether or not the search asked
/// about it, because it is the thing the player is choosing between and it costs one draw to
/// answer.
/// </remarks>
public sealed record NeowPayloadDto(int Slot, string Relic, string[] Cards);

/// <summary>
/// What a Small or Large Capsule, or Neow's Bones, would hand this player.
/// </summary>
/// <param name="Relics">Relic slugs, in pull order for a capsule and list order for Bones.</param>
/// <param name="Curse">
/// Neow's Bones' curse as a card slug. Null for a capsule, and for the Bones deals whose curse
/// depends on which of the two relics is claimed first (a capsule that may pull War Paint or
/// Whetstone).
/// </param>
public sealed record NeowRelicPayloadDto(
    int Slot, string Relic, string[] Relics, string? Curse);

/// <summary>
/// A Neow option whose RELIC payload can be named, and how many relics it hands over.
/// <paramref name="Kind"/> is <c>capsule</c> (pulled from the player's own bag) or <c>bones</c>
/// (dealt from Neow's own options, plus a curse).
/// </summary>
public sealed record NeowRelicPayloadKindDto(string Slug, string Kind, int Relics);

/// <summary>
/// A relic a capsule can pull: any Common, Uncommon or Rare in a player's bag.
/// <paramref name="Character"/> is the character whose own pool holds it, or null when shared,
/// since a capsule only ever pulls from its own player's bag.
/// </summary>
public sealed record CapsuleRelicDto(
    string Slug, string Name, string Rarity, string? Character, bool HasArt, string? Description);

public sealed record SeedResultDto(
    string Seed, NeowOfferDto[] Neow, ActDto[] Acts, AncientOfferDto[] AncientOffers,
    FirstFightDto[] FirstFight, ShopSequenceDto[] Shops, ChestDto[] Chests,
    NeowPayloadDto[] NeowPayloads, SpecializedDto[] Specialized, AllStarDto[] AllStar,
    DraftDto[] Draft, NeowRelicPayloadDto[] NeowRelicPayloads);

/// <summary>
/// What one player starts five copies of, under the Specialized modifier. Empty unless the
/// lobby has it ticked on.
/// </summary>
public sealed record SpecializedDto(int Slot, string Card, string Name, bool HasArt);

/// <summary>
/// The five colourless cards AllStar hands one player, in draw order. Empty unless the lobby
/// has AllStar ticked on.
/// </summary>
/// <param name="Cards">
/// Draw order, and repeats are kept. Each of the five draws sees the whole pool again, so the
/// same card twice is a real outcome rather than a display artefact.
/// </param>
public sealed record AllStarDto(int Slot, string[] Cards, string[] Names, bool[] HasArt);

/// <summary>
/// The ten three-card rewards Draft offers one player, in the order they are walked through.
/// Empty unless the lobby has Draft ticked on.
/// </summary>
/// <param name="Rewards">
/// Ten entries of three slugs. Reward order and grouping are both load-bearing: exactly one card
/// is taken from each, so two wanted cards in the same entry can never both be had.
/// </param>
public sealed record DraftDto(int Slot, string[][] Rewards, string[][] Names);

/// <summary>
/// One run modifier, for the Modifiers picker.
/// </summary>
/// <param name="Predictable">
/// Whether this tool can name what the modifier hands out. True only for Specialized. The others
/// are still worth listing, because ticking any of them is what tells the finder that Neow has
/// no offer to predict.
/// </param>
/// <param name="Good">Which of the game's two lists it comes from, purely for grouping.</param>
/// <param name="BlocksSpecialized">
/// Whether having this on makes Specialized unpredictable. True for Draft and Sealed Deck, the
/// two that take a Neow option ahead of Specialized without a fixed number of draws.
/// </param>
/// <param name="NeowDraws">
/// What this modifier's forced Neow option costs a player's Rewards stream, or null when that is
/// not countable. The UI needs it to say how far the card rewards below have been pushed along.
/// </param>
/// <param name="Inert">
/// Whether this modifier changes nothing the finder predicts, so that any subset of the inert
/// ones being on is indistinguishable from all of them. The picker groups these behind one
/// switch instead of a tickbox each. See <see cref="RunModifiers.Inert"/> for why membership is
/// decided by the hooks a modifier overrides rather than by its draw cost.
/// </param>
public sealed record ModifierDto(
    string Slug, string Name, bool Good, bool Predictable, bool BlocksSpecialized, int? NeowDraws,
    bool Inert);

// ---- Query parsing ------------------------------------------------------------------------

public static class Query
{
    /// <summary>
    /// The branch a request is for when it names none: the one Steam has installed, else beta.
    /// Set once at startup, from the same install the rest of the app reads.
    /// </summary>
    public static GameRules DefaultRules { get; set; } = GameRules.Beta;

    /// <summary>
    /// ?branch=main|beta. Every endpoint that predicts reads it, because a seed generates
    /// differently on each branch and the page can be pointed at either.
    /// </summary>
    public static GameRules Rules(IQueryCollection q)
    {
        var raw = q["branch"].ToString();
        if (string.IsNullOrWhiteSpace(raw)) return DefaultRules;
        return GameRules.Parse(raw) ?? throw new ArgumentException($"branch must be main or beta, got '{raw}'.");
    }

    public static ulong? ULong(IQueryCollection q, string key) =>
        q.TryGetValue(key, out var v) && ulong.TryParse(v, out var n) ? n : null;

    public static int? Int(IQueryCollection q, string key) =>
        q.TryGetValue(key, out var v) && int.TryParse(v, out var n) ? n : null;

    public static IReadOnlyList<Character> Characters(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return Array.Empty<Character>();
        return csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Enum.TryParse<Character>(s, ignoreCase: true, out var c)
                ? c
                : throw new ArgumentException($"unknown character '{s}'"))
            .ToArray();
    }

    /// <summary>
    /// A random index far enough into the space that seeds use the full alphabet, with
    /// headroom so a scan cannot run off the end.
    /// </summary>
    public static ulong RandomStart()
    {
        var space = SeedCodec.SpaceSize() ?? ulong.MaxValue;
        return (ulong)System.Random.Shared.NextInt64(0, (long)Math.Min(space / 2, long.MaxValue));
    }

    /// <summary>
    /// Ascension level from the query. Only A10 changes generation, but it is read as a level
    /// rather than a boolean so the UI can match the lobby screen the user is looking at.
    /// </summary>
    public static int Ascension(IQueryCollection q)
    {
        var raw = q["ascension"].ToString();
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        if (!int.TryParse(raw.TrimStart('a', 'A'), out var n) || n < 0 || n > AscensionLevels.Max)
            throw new ArgumentException($"ascension must be 0-{AscensionLevels.Max}, got '{raw}'.");
        return n;
    }

    /// <summary>
    /// The unlock state a request should generate against.
    ///
    /// Defaults to the local profile's, falling back to fully unlocked when there is no save to
    /// read. That fallback is a guess, and the UI says so — pool sizes decide draw counts, so
    /// generating against the wrong ones is wrong from the first act, not merely imprecise.
    /// <c>?unlocks=all</c> forces the guess, for anyone predicting for a lobby that is not theirs.
    /// </summary>
    public static UnlockState Unlocks(IQueryCollection q, string? savesDirectory)
    {
        if (q["unlocks"].ToString() is "all") return new UnlockState();
        return ProfileReader.Read(savesDirectory)?.Unlocks ?? new UnlockState();
    }

    /// <summary>
    /// Everyone's unlock state: one per player, plus the run-level superset the game generates
    /// the shared parts against.
    ///
    /// Repeated ?epochs=&lt;player&gt;:&lt;code&gt; — e.g. epochs=p2:36-fffffffff — where the code
    /// comes from importing that player's <c>progress.save</c>. Anyone not named is assumed to
    /// match the local profile, which is the only thing knowable about an account on another
    /// machine and is what the tool assumed for everybody before this existed.
    ///
    /// Returns a null per-player list when nothing was imported. That is not a shortcut but the
    /// point: <c>RunGenerator</c> caches its bag plan on reference equality, and a list saying
    /// "everyone matches the run" would rebuild that plan for no change in the answer.
    /// </summary>
    public static (UnlockState Run, IReadOnlyList<UnlockState>? PerPlayer) LobbyUnlocks(
        IQueryCollection q, int players, string? savesDirectory)
    {
        var mine = Unlocks(q, savesDirectory);

        var imported = new UnlockState?[players];
        bool any = false;

        foreach (var raw in (StringValues)q["epochs"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var parts = raw.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts[1].Length == 0)
                throw new ArgumentException($"epochs wants <player>:<code>, got '{raw}'");

            var t = parts[0].StartsWith('p') || parts[0].StartsWith('P') ? parts[0][1..] : parts[0];
            if (!int.TryParse(t, out var n) || n < 1 || n > players)
                throw new ArgumentException($"'{parts[0]}' is not a player in a {players}-player lobby");

            imported[n - 1] = UnlockCode.Decode(parts[1])
                ?? throw new ArgumentException(
                    $"'{parts[1]}' is not an unlock code this build can read. Codes are tied to "
                    + "the epochs a build knows about, so one made by a different version has to "
                    + "be imported again.");
            any = true;
        }

        if (!any) return (mine, null);

        var perPlayer = new UnlockState[players];
        for (int i = 0; i < players; i++) perPlayer[i] = imported[i] ?? mine;

        // The game builds the run's state as the superset of every player's, and that is what
        // act generation, the Ancients and the shared chest bag all read.
        return (UnlockState.Union(perPlayer), perPlayer);
    }

    /// <summary>
    /// Per slot, whether that player has every character unlocked, from the same states
    /// <see cref="LobbyUnlocks"/> resolved: their own when imported, the run's otherwise.
    /// </summary>
    public static bool[] AllCharactersBySlot(
        GameRules rules, (UnlockState Run, IReadOnlyList<UnlockState>? PerPlayer) lobby, int players)
    {
        var result = new bool[players];
        for (int i = 0; i < players; i++)
            result[i] = (lobby.PerPlayer is { } own && i < own.Count ? own[i] : lobby.Run).AllCharactersUnlocked(rules);
        return result;
    }

    public static (SearchCriteria, int Players, IReadOnlyList<Character>) BuildCriteria(
        IQueryCollection q, string? savesDirectory = null)
    {
        int players = (int)(ULong(q, "players") ?? 2);
        if (players is < 1 or > 4)
            throw new ArgumentException("players must be 1-4.");

        var chars = Characters(q["characters"]);
        var ctx = new NeowContext
        {
            Rules = Rules(q),
            PlayerCount = players,
            AllCharactersUnlocked = q["allCharacters"] != "false",
            ScrollBoxesAvailable = q["scrollBoxes"] != "false",
        };

        var where = q["where"].ToString() switch
        {
            "curse" => OfferSlot.CurseOnly,
            "positive" => OfferSlot.PositiveOnly,
            _ => OfferSlot.Anywhere,
        };

        // The search-wide rule. Still read, because it is what a one-relic link carries and
        // what a row without its own rule falls back to.
        var (requirement, slots) = ParseRequire(q["require"].ToString(), players);

        var lobbyUnlocks = LobbyUnlocks(q, players, savesDirectory);

        // Whether Neow can offer Kaleidoscope is each player's own question, read off their own
        // unlocks: yours from progress.save, a partner's from their imported code, and yours
        // again for anyone not imported, which is the same assumption every other per-player
        // pool makes. ?allCharacters=false still takes it away from everybody.
        ctx = ctx with { AllCharactersUnlockedBySlot = AllCharactersBySlot(ctx.Rules, lobbyUnlocks, players) };

        // Repeated ?relic=<slug>[:<require>] — e.g. silken_tress, silken_tress:all,
        // golden_pearl:p2. Shaped like ?ancient= on purpose: wanting one relic for the whole
        // lobby and a different one for a single player is the ordinary co-op ask, and a single
        // shared rule cannot express it. A lone ?relic=silken_tress with ?require=all keeps
        // meaning exactly what it did before rows existed.
        var neowWanted = new List<NeowCriterion>();
        foreach (var raw in (StringValues)q["relic"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var parts = raw.Split(':', 3, StringSplitOptions.TrimEntries);
            if (parts[0].Length == 0 || parts[0] == "any") continue;

            var found = NeowRelics.Find(parts[0])
                ?? throw new ArgumentException($"unknown relic '{parts[0]}'");

            var (rowRule, rowSlots) = parts.Length >= 2 && parts[1].Length > 0
                ? ParseRequire(parts[1], players)
                : (requirement, slots);

            // A capsule or Neow's Bones names RELICS in the same place, and Bones a curse too:
            // relic=large_capsule:p1:vajra,lantern or relic=neows_bones:any:golden_pearl,doubt.
            if (parts.Length == 3 && parts[2].Length > 0 && NeowRelicPayload.IsPredictable(found.Slug))
            {
                var (relics, curse) = ParsePayloadRelics(parts[2], found);
                neowWanted.Add(new NeowCriterion(found, rowRule, rowSlots, where,
                                                 PayloadRelics: relics, PayloadCurse: curse));
                continue;
            }

            // A third field names the cards the relic itself hands over, comma separated:
            // relic=arcane_scroll:p1:corruption. Resolved against the pools of the players the
            // row is aimed at, since a card slug only means something inside a character's pool.
            var payload = parts.Length == 3 && parts[2].Length > 0
                ? ParsePayloadCards(Rules(q), parts[2], found, rowRule, rowSlots, chars, players)
                : null;

            neowWanted.Add(new NeowCriterion(found, rowRule, rowSlots, where, payload));
        }

        var act1 = q["act1"].ToString();
        if (string.IsNullOrWhiteSpace(act1) || act1 == "any") act1 = null;

        // Repeated ?ancient=<who>[:<relic>][:<require>] — e.g. vakuu, vakuu:fiddle,
        // vakuu:fiddle:all, vakuu:any:p1. Each row carries its own slot rule.
        var ancients = new List<AncientCriterion>();
        foreach (var raw in (StringValues)q["ancient"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var parts = raw.Split(':', 3, StringSplitOptions.TrimEntries);
            if (!AncientOffers.TryParse(parts[0], out var who))
                throw new ArgumentException($"unknown Ancient '{parts[0]}'");

            string? wanted = null;
            if (parts.Length >= 2 && parts[1].Length > 0 && parts[1] != "any")
            {
                wanted = AncientOffers.AllRelics(who)
                    .FirstOrDefault(r => AncientOffers.Slug(r).Equals(parts[1], StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"{who} never offers '{parts[1]}'");
            }

            SlotRequirement? rowRule = null;
            IReadOnlyList<int>? rowSlots = null;
            if (parts.Length == 3 && parts[2].Length > 0)
                (rowRule, rowSlots) = ParseRequire(parts[2], players);

            ancients.Add(new AncientCriterion(who, wanted, rowRule, rowSlots));
        }

        var criteria = new SearchCriteria
        {
            NeowRelicsWanted = neowWanted,
            Act1 = act1,
            // ?cardOrder=any lets the picks land in any fight order. Default stays exact, so an
            // existing link keeps meaning what it meant.
            CardOrder = q["cardOrder"].ToString() == "any" ? CardOrder.AnyPermutation : CardOrder.Exact,
            Context = ctx,
            Requirement = requirement,
            RequiredSlots = slots,
            Where = where,
            Ancients = ancients,
            Bosses = ParseBosses(q),
            Events = ParseEvents(q),
            Cards = ParseCards(q, chars, players, CharacterCardPools(q)),
            Modifiers = ParseModifiers(q),
            CharacterCardPools = CharacterCardPools(q),
            Specialized = ParseSpecialized(q, chars, players),
            AllStar = ParseAllStar(q, players),
            Draft = ParseDraft(q, chars, players, CharacterCardPools(q)),
            ShopRelicsWanted = ParseShopRelics(q, players),
            ChestRelicsWanted = ParseChestRelics(q),
            ExtraChestPicks = ExtraChestPicks(q),
            NeowPicks = NeowPicks(q, players),
            Ascension = Ascension(q),
            Characters = chars,
            Unlocks = lobbyUnlocks.Run,
            PlayerUnlocks = lobbyUnlocks.PerPlayer,
        };
        return (criteria, players, chars);
    }

    /// <summary>
    /// Repeated ?chest=&lt;act&gt;:&lt;slug&gt;[:&lt;tolerance&gt;] — e.g. chest=1:vajra, or
    /// chest=2:vajra:3 to allow for three relics of that rarity having left the shared bag first.
    ///
    /// No player slot, unlike shops and cards: a chest is a shared pick, so what is on the table
    /// is a property of the seed while who takes it is not.
    /// </summary>
    private static IReadOnlyList<ChestRelicCriterion> ParseChestRelics(IQueryCollection q)
    {
        var wanted = new List<ChestRelicCriterion>();
        foreach (var raw in (StringValues)q["chest"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var parts = raw.Split(':', 3, StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts[1].Length == 0)
                throw new ArgumentException($"chest wants <act>:<relic>[:<tolerance>], got '{raw}'");

            if (!int.TryParse(parts[0], out var act) || act is < 1 or > 3)
                throw new ArgumentException($"chest act must be 1, 2 or 3, got '{parts[0]}'");

            var relic = ChestRelics.Find(Rules(q), parts[1])
                ?? throw new ArgumentException($"no chest relic called '{parts[1]}'");

            int tolerance = 0;
            if (parts.Length == 3 && parts[2].Length > 0
                && (!int.TryParse(parts[2], out tolerance) || tolerance < 0))
                throw new ArgumentException($"chest tolerance must be 0 or higher, got '{parts[2]}'");

            wanted.Add(new ChestRelicCriterion(act, relic.Slug, tolerance));
        }
        return wanted;
    }

    /// <summary>
    /// The comma-separated card slugs on a ?relic= row, resolved to the game's type names.
    ///
    /// Which pools to look in follows the row's own slot rule, exactly as the validator does:
    /// a row for P1 resolves against P1's character, and a row for "any player" against
    /// anybody's. Resolving here rather than in Core keeps slugs a wire concern.
    /// </summary>
    /// <summary>
    /// The relics, and for Neow's Bones the curse, a capsule or Bones row names. Whether this
    /// lobby's bags can produce them is Validate's question, asked with the unlock states.
    /// </summary>
    private static (IReadOnlyList<string> Relics, string? Curse) ParsePayloadRelics(string csv, NeowRelic relic)
    {
        bool bones = NeowRelicPayload.ShapeOf(relic.Slug) == RelicPayloadShape.Bones;
        var relics = new List<string>();
        string? curse = null;
        foreach (var name in csv.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (bones && NeowRelicPayload.FindCurse(name) is { } c)
            {
                if (curse is not null) throw new ArgumentException("Neow's Bones adds one curse.");
                curse = c;
                continue;
            }
            relics.Add((bones ? NeowRelics.Find(name)?.Slug : NeowRelicPayload.FindCapsuleRelic(name)?.Slug)
                ?? throw new ArgumentException(bones
                    ? $"'{name}' is neither a Neow relic nor a curse Neow's Bones can add."
                    : $"'{name}' is not a relic a capsule can pull."));
        }
        return (relics, curse);
    }

    private static IReadOnlyList<string> ParsePayloadCards(
        GameRules rules, string csv, NeowRelic relic, SlotRequirement rule, IReadOnlyList<int> slots,
        IReadOnlyList<Character> chars, int players)
    {
        if (chars.Count != players)
            throw new ArgumentException(
                "naming the cards a Neow relic gives needs every player's character, because "
                + "they come out of that player's own rare pool.");

        var looking = rule switch
        {
            SlotRequirement.Specific => slots,
            SlotRequirement.All => Enumerable.Range(0, players).ToArray(),
            _ => Enumerable.Range(0, players).ToArray(),
        };

        var resolved = new List<string>();
        foreach (var name in csv.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            // Against the RELIC's own pool, not the character's. Massive Scroll draws from the
            // character pool and the colourless one together, so resolving by character alone
            // refuses colourless cards it really does hand over.
            string? found = null;
            foreach (var slot in looking)
                if (CardCatalog.FindIn(
                        NeowCardPayload.Offerable(rules, chars[slot], relic.Slug, null, players > 1),
                        name) is { } hit) { found = hit; break; }

            resolved.Add(found ?? throw new ArgumentException(
                $"'{name}' is not a card {relic.Name} can hand to "
                + (rule == SlotRequirement.Any
                    ? "anyone in this party"
                    : string.Join(" or ", looking.Select(x => $"P{x + 1}")))));
        }
        return resolved;
    }

    /// <summary>
    /// Repeated ?pick=&lt;slot&gt;:&lt;relic&gt; — which Neow option a player is assumed to take.
    ///
    /// Not a criterion: it asks nothing of the seed. It exists because the ten stream-drawing
    /// options draw off the same stream the fight rewards come from, so taking one shifts every
    /// card that player is later offered. The slot is 1-based on the wire, as everywhere else.
    /// </summary>
    public static IReadOnlyList<NeowPick> NeowPicks(IQueryCollection q, int players)
    {
        var picks = new List<NeowPick>();
        foreach (var raw in (StringValues)q["pick"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var parts = raw.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts[1].Length == 0 || parts[1] == "none") continue;

            var t = parts[0].StartsWith('p') || parts[0].StartsWith('P') ? parts[0][1..] : parts[0];
            if (!int.TryParse(t, out var n) || n < 1 || n > players)
                throw new ArgumentException($"'{parts[0]}' is not a player in a {players}-player lobby");

            var relic = NeowRelics.Find(parts[1])
                ?? throw new ArgumentException($"unknown relic '{parts[1]}'");

            picks.Add(new NeowPick(n - 1, relic.Slug));
        }
        return picks;
    }

    /// <summary>
    /// ?pick= as per-slot draws off the Rewards stream, which is the only thing a prediction
    /// does with it. Zero for a player who took nothing that hands out cards.
    /// </summary>
    /// <summary>Slots whose ?pick= is Neow's Bones, whose cost is worked out per seed.</summary>
    public static int[] BonesTakers(IQueryCollection q, int players) =>
        NeowPicks(q, players).Where(p => p.RelicSlug == "neows_bones").Select(p => p.Slot).ToArray();

    public static int[] RewardPriorDraws(
        IQueryCollection q, int players, IReadOnlyList<Character> chars)
    {
        var draws = new int[players];
        if (chars.Count != players) return draws;

        foreach (var pick in NeowPicks(q, players))
            draws[pick.Slot] = Math.Max(
                CardRewardGenerator.NeowRewardDrawCost(pick.RelicSlug, chars[pick.Slot]), 0);

        // A Custom run's forced Neow options draw off the same stream, before the first fight.
        // Inspect has to account for it exactly as a search does, or the same seed would report
        // different card rewards depending on which of the two you asked.
        if (RunModifiers.TotalNeowRewardDraws(Modifiers(q)) is { } fromModifiers)
            for (int slot = 0; slot < draws.Length; slot++) draws[slot] += fromModifiers;

        return draws;
    }

    /// <summary>?extraChests=n — ? rooms that became treasure rooms before Act 1's chest.</summary>
    private static int ExtraChestPicks(IQueryCollection q)
    {
        var raw = q["extraChests"].ToString();
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        if (!int.TryParse(raw, out var n) || n < 0)
            throw new ArgumentException($"extraChests must be 0 or more, got '{raw}'");
        return n;
    }

    /// <summary>
    /// Repeated ?shop=&lt;slot&gt;:&lt;slug&gt;[:&lt;visit&gt;] — e.g. shop=1:belt_buckle, or
    /// shop=1:toolbox:2 for that player's second merchant. Slot and visit are both 1-based on
    /// the wire, as they are in the UI.
    /// </summary>
    private static IReadOnlyList<ShopRelicCriterion> ParseShopRelics(IQueryCollection q, int players)
    {
        var wanted = new List<ShopRelicCriterion>();
        foreach (var raw in (StringValues)q["shop"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var parts = raw.Split(':', 3, StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts[1].Length == 0)
                throw new ArgumentException($"shop wants <player>:<relic>[:<visit>], got '{raw}'");

            int slot = -1;
            if (parts[0] is not ("any" or ""))
            {
                var t = parts[0].StartsWith('p') || parts[0].StartsWith('P') ? parts[0][1..] : parts[0];
                if (!int.TryParse(t, out var n) || n < 1 || n > players)
                    throw new ArgumentException($"'{parts[0]}' is not a player in a {players}-player lobby");
                slot = n - 1;
            }

            var relic = ShopRelics.Find(Rules(q), parts[1])
                ?? throw new ArgumentException($"no shop relic called '{parts[1]}'");

            int visit = 1;
            if (parts.Length == 3 && parts[2].Length > 0
                && (!int.TryParse(parts[2], out visit) || visit < 1))
                throw new ArgumentException($"shop visit must be 1 or higher, got '{parts[2]}'");

            wanted.Add(new ShopRelicCriterion(slot, relic.Slug, visit - 1));
        }
        return wanted;
    }

    /// <summary>
    /// Repeated ?card=&lt;slot&gt;:&lt;slug&gt; — e.g. card=1:anger for P1, or card=any:anger for
    /// whoever. The slot is 1-based on the wire, as it is in the UI.
    /// </summary>
    /// <param name="addedPools">
    /// The lobby's CharacterCards ticks. A card from an added pool really is offerable, so it
    /// has to resolve here or the page would refuse a search the finder can answer.
    /// </param>
    private static IReadOnlyList<CardCriterion> ParseCards(
        IQueryCollection q, IReadOnlyList<Character> chars, int players,
        IReadOnlyList<Character>? addedPools = null)
    {
        var cards = new List<CardCriterion>();
        foreach (var raw in (StringValues)q["card"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var parts = raw.Split(':', 3, StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts[1].Length == 0)
                throw new ArgumentException($"card wants <player>:<card>[:<fight>], got '{raw}'");

            int slot = -1;
            if (parts[0] is not ("any" or ""))
            {
                var t = parts[0].StartsWith('p') || parts[0].StartsWith('P') ? parts[0][1..] : parts[0];
                if (!int.TryParse(t, out var n) || n < 1 || n > players)
                    throw new ArgumentException($"'{parts[0]}' is not a player in a {players}-player lobby");
                slot = n - 1;
            }

            // Resolving needs the character, since the pools differ. Searching without one is
            // already refused downstream, but naming the card is where the user notices.
            if (chars.Count != players)
                throw new ArgumentException(
                    "card criteria need a character for every player, because the pool is theirs.");

            var lookIn = slot < 0 ? Enumerable.Range(0, players) : [slot];
            var found = lookIn
                .Select(s => CardCatalog.Find(
                    Rules(q), chars[s], parts[1], isMultiplayer: players > 1,
                    addedCharacters: CharacterCardsModifier.AddedFor(chars[s], addedPools)))
                .FirstOrDefault(x => x is not null);

            // Which fight, 1-based. Only fight 1 is guaranteed by the map; see CardCriterion.
            int fight = 1;
            if (parts.Length == 3 && parts[2].Length > 0
                && (!int.TryParse(parts[2], out fight)
                    || fight < 1 || fight > CardRewardGenerator.MaxPredictableFight))
                throw new ArgumentException(
                    $"card fight must be between 1 and {CardRewardGenerator.MaxPredictableFight}, "
                    + $"got '{parts[2]}'");

            cards.Add(new CardCriterion(slot, found
                ?? throw new ArgumentException(
                    $"no card called '{parts[1]}' in " +
                    (slot < 0 ? "any of the party's pools" : $"the {chars[slot]}'s pool")), fight));
        }
        return cards;
    }

    /// <summary>
    /// Repeated ?modifier=&lt;slug&gt; — the run modifiers this Custom lobby has ticked on.
    ///
    /// Sorted into the game's own list order rather than the order they arrive, because that
    /// order decides how much of the Rewards stream is spent before Specialized takes its turn.
    /// </summary>
    /// <summary>The modifiers on this request, for callers outside the search path.</summary>
    public static IReadOnlyList<RunModifier> Modifiers(IQueryCollection q) => ParseModifiers(q);

    /// <summary>
    /// Repeated ?draft=&lt;player&gt;:&lt;card&gt; — which player must be able to draft which
    /// card. Up to ten a player, and the same card twice asks to take it twice, which needs it
    /// in two different rewards.
    /// </summary>
    private static IReadOnlyList<DraftCriterion> ParseDraft(
        IQueryCollection q, IReadOnlyList<Character> chars, int players,
        IReadOnlyList<Character>? addedPools = null)
    {
        var wanted = new List<DraftCriterion>();
        foreach (var raw in (StringValues)q["draft"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var parts = raw.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length < 2)
                throw new ArgumentException($"draft wants <player>:<card>, got '{raw}'");

            int slot = -1;
            if (parts[0] is not ("any" or ""))
            {
                var t = parts[0].StartsWith('p') || parts[0].StartsWith('P') ? parts[0][1..] : parts[0];
                if (!int.TryParse(t, out var n) || n < 1 || n > players)
                    throw new ArgumentException($"'{parts[0]}' is not a player in a {players}-player lobby");
                slot = n - 1;
            }

            if (chars.Count != players)
                throw new ArgumentException(
                    "a drafted card needs a character for every player, because Draft offers "
                    + "cards from that player's own pool.");

            var lookIn = slot < 0 ? Enumerable.Range(0, players) : [slot];
            var found = lookIn
                .Select(s => CardCatalog.Find(
                    Rules(q), chars[s], parts[1], isMultiplayer: players > 1,
                    addedCharacters: CharacterCardsModifier.AddedFor(chars[s], addedPools)))
                .FirstOrDefault(x => x is not null);

            wanted.Add(new DraftCriterion(slot, found
                ?? throw new ArgumentException(
                    $"no card called '{parts[1]}' in "
                    + (slot < 0 ? "any of the party's pools" : $"the {chars[slot]}'s pool"))));
        }
        return wanted;
    }

    /// <summary>
    /// Repeated ?allstar=&lt;player&gt;:&lt;card&gt; — which player AllStar must hand which
    /// card. Up to five a player, and the same card twice asks for it twice.
    ///
    /// No character needed, unlike ?specialized: the colourless pool is the same for everyone.
    /// </summary>
    private static IReadOnlyList<AllStarCriterion> ParseAllStar(IQueryCollection q, int players)
    {
        var wanted = new List<AllStarCriterion>();
        foreach (var raw in (StringValues)q["allstar"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var parts = raw.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length < 2)
                throw new ArgumentException($"allstar wants <player>:<card>, got '{raw}'");

            int slot = -1;
            if (parts[0] is not ("any" or ""))
            {
                var t = parts[0].StartsWith('p') || parts[0].StartsWith('P') ? parts[0][1..] : parts[0];
                if (!int.TryParse(t, out var n) || n < 1 || n > players)
                    throw new ArgumentException($"'{parts[0]}' is not a player in a {players}-player lobby");
                slot = n - 1;
            }

            wanted.Add(new AllStarCriterion(slot, CardCatalog.FindColorless(Rules(q), parts[1], null, players > 1)
                ?? throw new ArgumentException(
                    $"no colourless card called '{parts[1]}'. AllStar draws from the colourless "
                    + "pool only.")));
        }
        return wanted;
    }

    /// <summary>
    /// Repeated ?charCards=&lt;character&gt; — which CharacterCards tickboxes are on. Separate
    /// from ?modifier because this one modifier is five tickboxes, each carrying a character.
    /// Returned in the game's own tickbox order, since that is the order its pools concatenate.
    /// </summary>
    public static IReadOnlyList<Character> CharacterCardPools(IQueryCollection q)
    {
        var ticked = new List<Character>();
        foreach (var raw in (StringValues)q["charCards"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!Enum.TryParse<Character>(raw.Trim(), ignoreCase: true, out var c))
                throw new ArgumentException($"'{raw}' is not a character");
            ticked.Add(c);
        }
        return CharacterCardsModifier.Normalize(ticked);
    }

    private static IReadOnlyList<RunModifier> ParseModifiers(IQueryCollection q)
    {
        var enabled = new List<RunModifier>();
        foreach (var raw in (StringValues)q["modifier"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            enabled.Add(RunModifiers.TryParse(raw)
                ?? throw new ArgumentException($"'{raw}' is not a run modifier"));
        }

        // Naming whose cards are added IS ticking CharacterCards, so the page does not have to
        // send both and cannot send one without the other. Validate refuses the halves
        // disagreeing, which is the error this derivation exists to make unreachable.
        if (CharacterCardPools(q).Count > 0) enabled.Add(RunModifier.CharacterCards);
        if (((StringValues)q["allstar"]).Count > 0) enabled.Add(RunModifier.AllStar);
        if (((StringValues)q["draft"]).Count > 0) enabled.Add(RunModifier.Draft);

        return enabled.Distinct().OrderBy(m => m).ToList();
    }

    /// <summary>
    /// Repeated ?specialized=&lt;player&gt;:&lt;card&gt; — which player starts with five copies
    /// of which card. Same slot syntax as ?card, and the same reason a character is needed.
    /// </summary>
    private static IReadOnlyList<SpecializedCriterion> ParseSpecialized(
        IQueryCollection q, IReadOnlyList<Character> chars, int players)
    {
        var wanted = new List<SpecializedCriterion>();
        foreach (var raw in (StringValues)q["specialized"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var parts = raw.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts[1].Length == 0)
                throw new ArgumentException($"specialized wants <player>:<card>, got '{raw}'");

            int slot = -1;
            if (parts[0] is not ("any" or ""))
            {
                var t = parts[0].StartsWith('p') || parts[0].StartsWith('P') ? parts[0][1..] : parts[0];
                if (!int.TryParse(t, out var n) || n < 1 || n > players)
                    throw new ArgumentException($"'{parts[0]}' is not a player in a {players}-player lobby");
                slot = n - 1;
            }

            if (chars.Count != players)
                throw new ArgumentException(
                    "a starting card needs a character for every player, because Specialized "
                    + "draws from that player's own pool.");

            // The player's own pool, with no CharacterCards widening: Specialized never sets
            // the IsCardReward flag that hook requires, so its card comes from their own pool
            // however many character tickboxes are on.
            var lookIn = slot < 0 ? Enumerable.Range(0, players) : [slot];
            var found = lookIn
                .Select(s => CardCatalog.Find(Rules(q), chars[s], parts[1], isMultiplayer: players > 1))
                .FirstOrDefault(x => x is not null);

            wanted.Add(new SpecializedCriterion(slot, found
                ?? throw new ArgumentException(
                    $"no card called '{parts[1]}' in "
                    + (slot < 0 ? "any of the party's pools" : $"the {chars[slot]}'s pool"))));
        }
        return wanted;
    }

    /// <summary>
    /// Repeated ?boss=&lt;act&gt;:[!]&lt;slug&gt; — e.g. boss=2:kaiser_crab, or boss=3:!queen to
    /// rule one out.
    /// </summary>
    private static IReadOnlyList<BossCriterion> ParseBosses(IQueryCollection q)
    {
        var bosses = new List<BossCriterion>();
        foreach (var raw in (StringValues)q["boss"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var (act, name, _) = SplitAct(Rules(q), raw, "boss", "<act>:[!]<boss>");

            bool exclude = name.StartsWith('!');
            if (exclude) name = name[1..].Trim();

            bosses.Add(new BossCriterion(act, ActCatalog.FindBoss(Rules(q), act, name)
                ?? throw new ArgumentException($"Act {act} never ends with '{name}'"), exclude));
        }
        return bosses;
    }

    /// <summary>Repeated ?event=&lt;act&gt;:&lt;slug&gt;[:&lt;n&gt;] — e.g. event=1:trash_heap:5.</summary>
    private static IReadOnlyList<EventCriterion> ParseEvents(IQueryCollection q)
    {
        var events = new List<EventCriterion>();
        foreach (var raw in (StringValues)q["event"])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var (act, name, tail) = SplitAct(Rules(q), raw, "event", "<act>:<event>[:<within-first>]");

            int within = 3;
            if (tail is not null && (!int.TryParse(tail, out within) || within < 1))
                throw new ArgumentException($"'{tail}' is not a position; it has to be 1 or more.");

            events.Add(new EventCriterion(act, ActCatalog.FindEvent(Rules(q), act, name)
                ?? throw new ArgumentException($"Act {act} never offers '{name}'"), within));
        }
        return events;
    }

    private static (int Act, string Name, string? Tail) SplitAct(GameRules rules, string raw, string key, string shape)
    {
        var parts = raw.Split(':', 3, StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || !int.TryParse(parts[0], out var act))
            throw new ArgumentException($"{key} wants {shape}, got '{raw}'");
        if (!ActCatalog.ActNumbers(rules).Contains(act))
            throw new ArgumentException($"there is no act {act}");
        return (act, parts[1], parts.Length == 3 && parts[2].Length > 0 ? parts[2] : null);
    }

    private static (SlotRequirement, IReadOnlyList<int>) ParseRequire(string raw, int players)
    {
        raw = raw.Trim().ToLowerInvariant();
        if (raw is "" or "any") return (SlotRequirement.Any, Array.Empty<int>());
        if (raw == "all") return (SlotRequirement.All, Array.Empty<int>());

        var slots = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s =>
            {
                var t = s.StartsWith('p') ? s[1..] : s;
                if (!int.TryParse(t, out var n) || n < 1 || n > players)
                    throw new ArgumentException($"'{s}' is not a player in a {players}-player lobby");
                return n - 1;
            })
            .ToArray();
        return (SlotRequirement.Specific, slots);
    }
}

// ---- Turning core output into wire shapes -------------------------------------------------

public static class Predictions
{
    /// <summary>
    /// How much of each act's event order to send. The whole thing runs to ~28 entries per act,
    /// which across three acts and a page of results is a lot of wire for a tail nobody reaches.
    /// </summary>
    private const int EventsShown = 10;

    /// <summary>How many shop visits to send. Few runs fit more than five merchants.</summary>
    private const int ShopsShown = 5;

    /// <summary>
    /// How many fallbacks to send per chest slot. Enough to stay useful once a shop or an elite
    /// has drained the shared bag, without implying more precision than the prediction has.
    /// </summary>
    private const int ChestAlternatesShown = 4;

    /// <param name="extraChestPicks">
    /// ? rooms that became treasure rooms before Act 1's chest. Must match what the search used,
    /// or the chest shown would be a different one from the chest matched.
    /// </param>
    /// <param name="playerUnlocks">
    /// Each player's own state, when a partner's has been imported. Card pools and relic bags
    /// are per player, so a slot reads its own rather than the run's superset.
    /// </param>
    public static SeedResultDto Describe(
        GameRules rules, string seed, int players, IReadOnlyList<Character> characters, SeedHit? hit = null,
        int ascension = 0, UnlockState? unlocks = null, int extraChestPicks = 0,
        int[]? priorDraws = null, IReadOnlyList<UnlockState>? playerUnlocks = null,
        IReadOnlyList<RunModifier>? modifiers = null,
        IReadOnlyList<Character>? characterCardPools = null,
        IReadOnlyList<int>? bonesTakers = null)
    {
        unlocks ??= new UnlockState();

        UnlockState Own(int slot) =>
            playerUnlocks is { } own && (uint)slot < (uint)own.Count ? own[slot] : unlocks;

        // Which CharacterCards pools reach THIS slot. Lobby-wide tickboxes, but a player
        // playing the ticked character gains nothing from it, so this is per slot.
        IReadOnlyList<Character> AddedPoolsFor(int slot) =>
            characterCardPools is { Count: > 0 } ticked && (uint)slot < (uint)characters.Count
                ? CharacterCardsModifier.AddedFor(characters[slot], ticked)
                : Array.Empty<Character>();
        ulong runSeed = SeedCodec.RunSeed(seed);

        // Each player's own unlocks decide whether Kaleidoscope is in their positive pool, the
        // same rule the search applies, so Inspect and a search hit cannot show different offers.
        var ctx = new NeowContext
        {
            Rules = rules,
            PlayerCount = players,
            AllCharactersUnlockedBySlot = Enumerable.Range(0, players)
                .Select(s => Own(s).AllCharactersUnlocked(rules)).ToArray(),
        };

        // A Custom run never reaches Neow's own options, so there is nothing to report. See
        // SeedHit: a search hit already carries an empty array, but Inspect builds this from a
        // bare seed and has to make the same decision for itself.
        var offers = modifiers is { Count: > 0 }
            ? Array.Empty<NeowOffer>()
            : hit?.OffersBySlot ?? NeowGenerator.PredictAllOffers(runSeed, ctx);
        var neow = offers.Select((o, i) => new NeowOfferDto(
            i, new[] { o.Positive1.Name, o.Positive2.Name }, o.Curse.Name)).ToArray();

        // Which map each act uses is decided by its own RNG, before and independently of the
        // party — so we can always answer that much, even with nobody picked yet. Bosses and
        // Ancients are the part that needs a full run.
        // The mode changes act selection itself, not just what follows: a solo run takes an
        // undiscovered act without rolling, and every act is one room longer.
        bool isMultiplayer = players > 1;
        var selected = RunGenerator.SelectActs(rules, runSeed, unlocks, isMultiplayer);

        if (characters.Count == 0)
            return new SeedResultDto(
                seed, neow,
                selected.Select((a, i) => new ActDto(i + 1, a.Name, [], "", [])).ToArray(),
                Array.Empty<AncientOfferDto>(),
                Array.Empty<FirstFightDto>(),
                Array.Empty<ShopSequenceDto>(),
                Array.Empty<ChestDto>(),
                // A payload is drawn from the character's own rare pool, so with nobody picked
                // there is nothing to say — unlike the offer itself, which is party-independent.
                Array.Empty<NeowPayloadDto>(),
                Array.Empty<SpecializedDto>(),
                // AllStar reads the colourless pool, so it needs no character at all. It is
                // still left empty here: with nobody picked the panel has no player rows to
                // put it against, and the lobby is not a described run yet.
                Array.Empty<AllStarDto>(),
                Array.Empty<DraftDto>(),
                // A capsule pulls from the character's own bag, so this too needs the party.
                Array.Empty<NeowRelicPayloadDto>());

        if (characters.Count != players)
            throw new ArgumentException(
                $"pick a character for each of the {players} players, in lobby order.");

        // A search hit only carries materialised deques when the search asked about them, so
        // regenerate when it did not. That is the same cost as the run we would have built
        // anyway, and it only happens for the handful of seeds actually being shown.
        var run = hit?.Run is { ShopRelics: not null, Chests: not null } ready
            ? ready
            : RunGenerator.GenerateRun(rules, runSeed, unlocks, isMultiplayer,
                                       characters, selected, ascension, withShopRelics: true,
                                       playerUnlocks: playerUnlocks,
                                       withChestRelics: true,
                                       extraChestPicksBefore: extraChestPicks);

        var acts = run.Acts.Select((a, i) => new ActDto(
            i + 1, a.Act.Name, a.Bosses.Select(b => ActCatalog.Display(b.Name)).ToArray(), a.Ancient,
            a.EventOrder.Take(EventsShown).Select(ActCatalog.Display).ToArray())).ToArray();

        var ancientOffers = new List<AncientOfferDto>();
        for (int act = 0; act < run.Acts.Count; act++)
        {
            if (!AncientOffers.TryParse(run.Acts[act].Ancient, out var ancient)) continue;

            var slots = new List<SlotOfferDto>();
            for (int slot = 0; slot < players; slot++)
            {
                var branches = AncientOffers
                    .Branches(ancient, runSeed, slot, new AncientContext
                    {
                        Rules = rules,
                        ActIndex = act,
                        DeckClearedByModifier = RunModifiers.AnyClearsDeck(modifiers),
                    })
                    .Select(b => new BranchDto(b.Condition, b.Offer.Options.Select(AncientOffers.Display).ToArray()))
                    .ToArray();
                slots.Add(new SlotOfferDto(slot, branches));
            }
            ancientOffers.Add(new AncientOfferDto(act + 1, ancient.ToString(), slots.ToArray()));
        }

        // Row 1 of the map is always a normal fight, so every player has a first card reward
        // regardless of the route taken. It comes off a per-player stream that act generation
        // never touches, so it needs nothing from the run above.
        // Both fights come off ONE walk of each player's stream: fight 2 continues where fight 1
        // stopped and inherits both of its pity counters, so they cannot be computed apart.
        // What each player's assumed Neow pick already spent on that stream, computed by the
        // caller so a search and the seed it displays cannot disagree: naming the cards a relic
        // gives is itself a claim that the player took it, and only the criteria know that.
        var prior = priorDraws is { } given && given.Length >= players ? given : new int[players];

        // What Arcane Scroll or Hefty Tablet would hand each player, reported against the OFFER
        // rather than against a pick: it is what that player is deciding about, and it costs one
        // draw per card off a stream nothing else has touched yet.
        //
        // Guarded on `offers` rather than on `players`, because a Custom run has no offer at all
        // and so nothing here to draw from. The two used to be the same length by construction.
        var payloads = new List<NeowPayloadDto>();
        for (int slot = 0; slot < players && slot < offers.Length; slot++)
        {
            var offer = offers[slot];
            foreach (var relic in new[] { offer.Positive1, offer.Positive2, offer.Curse })
            {
                if (!NeowCardPayload.IsPredictable(relic.Slug)) continue;

                var cards = NeowCardPayload.Generate(
                    rules, runSeed, slot, characters[slot], relic.Slug, Own(slot), isMultiplayer, ascension);
                if (cards.Count > 0)
                    payloads.Add(new NeowPayloadDto(slot, relic.Slug, cards.Select(c => c.Slug).ToArray()));
            }
        }

        // The same for the options that hand over relics. Each reads only its own player's bag
        // and Rewards stream, so it is exact whatever anyone else picks; only Bones' curse is
        // shared, and it says so.
        var relicPayloads = new List<NeowRelicPayloadDto>();
        for (int slot = 0; slot < players && slot < offers.Length; slot++)
        {
            foreach (var relic in offers[slot].All)
            {
                switch (NeowRelicPayload.ShapeOf(relic.Slug))
                {
                    case RelicPayloadShape.Capsule:
                        relicPayloads.Add(new NeowRelicPayloadDto(slot, relic.Slug,
                            NeowRelicPayload.Capsule(rules, runSeed, slot, characters, unlocks, playerUnlocks, relic.Slug)
                                .Select(r => r.Slug).ToArray(),
                            null));
                        break;
                    case RelicPayloadShape.Bones:
                        var bones = NeowRelicPayload.BonesRelics(runSeed, slot, ctx);
                        relicPayloads.Add(new NeowRelicPayloadDto(slot, relic.Slug,
                            bones.Select(r => r.Slug).ToArray(),
                            NeowRelicPayload.BonesCurse(runSeed, slot, ctx, bones, characters, unlocks,
                                                        playerUnlocks) is { } curse
                                ? CardCatalog.Slug(curse) : null));
                        break;
                }
            }
        }

        // Neow's Bones costs this player a different amount on every seed: what the two relics
        // it deals draw. Null for the one case the claim order decides (a
        // Defect dealt Scroll Boxes and a relic that draws), whose fights are then not shown.
        prior = (int[])prior.Clone();
        var unreadable = new HashSet<int>();
        foreach (int slot in bonesTakers ?? Array.Empty<int>())
        {
            if (slot < 0 || slot >= players || slot >= characters.Count) continue;
            if (NeowRelicPayload.BonesRewardDraws(runSeed, slot, ctx, characters[slot]) is { } cost)
                prior[slot] += cost;
            else
                unreadable.Add(slot);
        }

        var firstFight = Enumerable.Range(0, players).Where(slot => !unreadable.Contains(slot)).SelectMany(slot =>
            CardRewardGenerator
                .Hallway(rules, runSeed, slot, characters[slot],
                         CardRewardGenerator.MaxPredictableFight, ascension, Own(slot),
                         prior[slot], isMultiplayer, AddedPoolsFor(slot))
                .Fights
                .Select((reward, i) => new FirstFightDto(
                    slot, reward.Cards.Select(c => c.Slug).ToArray(), reward.HasPotion, i + 1)))
            .ToArray();

        // The merchant's third slot is hardcoded to Shop rarity and filling it draws no RNG, so
        // it is the back of the player's shuffled Shop deque, one taken per visit. The other two
        // slots roll against a pity counter the run has already moved, and are not predictable.
        var shops = (run.ShopRelics ?? []).Select((seq, slot) => new ShopSequenceDto(
            slot, seq.Take(ShopsShown).Select(r => r.Slug).ToArray())).ToArray();

        // One chest per act, at a map row nothing can reroute around. Rarity is exact; the relic
        // is the front of the SHARED bag, so the alternates carry what happens once earlier picks
        // have drained it.
        var chests = (run.Chests?.Slots ?? []).Select((slots, i) => new ChestDto(
            i + 1,
            ChestRelics.FloorOf(i, isMultiplayer),
            slots.Select(s => new ChestSlotDto(
                s.Rarity,
                s.Expected?.Slug ?? "",
                s.Candidates.Skip(1).Take(ChestAlternatesShown).Select(r => r.Slug).ToArray())).ToArray()
        )).ToArray();

        // The starting card, when this lobby is a Custom run with Specialized on. One draw per
        // player, so it is computed here rather than carried, except that a search hit already
        // has it and can hand it straight over.
        var specialized = new List<SpecializedDto>();
        if (modifiers is { Count: > 0 } mods && mods.Contains(RunModifier.Specialized)
            && RunModifiers.PriorRewardDraws(RunModifier.Specialized, mods) is { } specPrior)
        {
            for (int slot = 0; slot < players; slot++)
            {
                var card = hit?.SpecializedCards is { } known && slot < known.Length && known[slot] is { } t
                    ? t
                    : SpecializedPayload.Predict(
                        rules, runSeed, slot, characters[slot], Own(slot), isMultiplayer, specPrior)?.TypeName;

                if (card is null) continue;
                specialized.Add(new SpecializedDto(
                    slot, CardCatalog.Slug(card), CardCatalog.Display(card), true));
            }
        }

        // AllStar's five, per player. Taken from the hit when the search already drew them, so
        // the result shows the same hand the match was made on.
        var allStar = new List<AllStarDto>();
        if (modifiers is { Count: > 0 } withAllStar && withAllStar.Contains(RunModifier.AllStar)
            && RunModifiers.PriorRewardDraws(RunModifier.AllStar, withAllStar) is { } allStarPrior)
        {
            for (int slot = 0; slot < players; slot++)
            {
                var names = hit?.AllStarCards is { } drawn && slot < drawn.Length
                    ? drawn[slot]
                    : AllStarPayload
                        .Predict(rules, runSeed, slot, Own(slot), isMultiplayer, allStarPrior)
                        .Select(c => c.TypeName).ToArray();

                if (names.Length == 0) continue;
                allStar.Add(new AllStarDto(
                    slot,
                    names.Select(CardCatalog.Slug).ToArray(),
                    names.Select(CardCatalog.Display).ToArray(),
                    names.Select(_ => true).ToArray()));
            }
        }

        // Draft's ten rewards, per player. Taken from the hit where the search already walked
        // them, so the result shows the rewards the match was made against.
        var draft = new List<DraftDto>();
        if (modifiers is { Count: > 0 } withDraft && withDraft.Contains(RunModifier.Draft)
            && RunModifiers.PriorRewardDraws(RunModifier.Draft, withDraft) is { } draftPrior)
        {
            for (int slot = 0; slot < players; slot++)
            {
                var rewards = hit?.DraftRewards is { } walked && slot < walked.Length
                    ? walked[slot]
                    : DraftPayload
                        .Predict(rules, runSeed, slot, characters[slot], Own(slot), isMultiplayer,
                                 ascension, draftPrior, AddedPoolsFor(slot))
                        .Select(r => r.Select(c => c.TypeName).ToArray())
                        .ToArray();

                if (rewards.Length == 0) continue;
                draft.Add(new DraftDto(
                    slot,
                    rewards.Select(r => r.Select(CardCatalog.Slug).ToArray()).ToArray(),
                    rewards.Select(r => r.Select(CardCatalog.Display).ToArray()).ToArray()));
            }
        }

        return new SeedResultDto(
            seed, neow, acts, ancientOffers.ToArray(), firstFight, shops, chests,
            payloads.ToArray(), specialized.ToArray(), allStar.ToArray(), draft.ToArray(),
            relicPayloads.ToArray());
    }
}

// ---- Tooltip copy -------------------------------------------------------------------------

/// <summary>
/// The finder's own annotations, as opposed to the game's descriptions. Deliberately narrow:
/// anything the surrounding UI already says — which pool a relic is in, whether an Ancient's
/// offer depends on your deck — is stated once by the picker heading or the Ancient row, and
/// repeating it in a tooltip is noise. What survives here is the conditions that decide
/// whether a relic can show up for you at all.
/// </summary>
public static class RelicNotes
{
    /// <summary>Which kind of run a relic is limited to, for the page to filter on.</summary>
    public static string? ModeOf(NeowRelic r) => r.Availability switch
    {
        RelicAvailability.SingleplayerOnly => "singleplayer",
        RelicAvailability.MultiplayerOnly => "multiplayer",
        _ => null,
    };

    public static string? For(NeowRelic r) => r.Availability switch
    {
        RelicAvailability.MultiplayerOnly => "Multiplayer only.",
        RelicAvailability.SingleplayerOnly => "Singleplayer only.",
        RelicAvailability.RequiresAllCharactersUnlocked => "Needs every character unlocked.",
        RelicAvailability.RequiresBundleableCardPool => "Needs 4+ commons and 2+ uncommons in your pool.",
        _ => null,
    };

    public static string? ForAncientRelic(Ancient a, string _) => null;

    public static int[] ActsFor(Ancient a) => a switch
    {
        Ancient.Orobas or Ancient.Pael or Ancient.Tezcatara => new[] { 2 },
        Ancient.Nonupeipe or Ancient.Tanx or Ancient.Vakuu => new[] { 3 },
        Ancient.Darv => new[] { 2, 3 },
        _ => Array.Empty<int>(),
    };

    /// <summary>Only Vakuu's offer is decided entirely by the seed.</summary>
    public static bool IsSeedDetermined(Ancient a) => a is Ancient.Vakuu or Ancient.Darv;

    public static string? DeckNoteFor(Ancient a) => a switch
    {
        Ancient.Vakuu => null,
        Ancient.Darv => null,
        Ancient.Tanx => "Adds Tri-Boomerang if your deck has 3+ Instinct-enchantable cards.",
        Ancient.Nonupeipe => "Adds Beautiful Bracelet if your deck has 4+ Swift-enchantable cards.",
        Ancient.Tezcatara => "Adds Nutritious Soup if a basic Strike is still in your deck.",
        Ancient.Pael => "Pool changes with Goopy-enchantable cards, removable cards, and whether you have an event pet.",
        Ancient.Orobas => "Archaic Tooth drops out if your transcendence starter card was removed.",
        _ => null,
    };
}

// ---- Provider selection -------------------------------------------------------------------

public static class AssetProviderFactory
{
    public static IGameAssetProvider Create(IConfiguration config)
    {
        var requested = Environment.GetEnvironmentVariable("STS2_ASSETS")
                        ?? config["Assets:Provider"]
                        ?? "local";

        // A provider that cannot load must degrade, never take the app down with it.
        try
        {
            switch (requested.Trim().ToLowerInvariant())
            {
                case "none":
                    return new NoAssetProvider("disabled by configuration");

                case "bundled":
                    var dir = config["Assets:Directory"]
                              ?? Path.Combine(AppContext.BaseDirectory, "assets");
                    return new BundledAssetProvider(dir);

                default:
                    return (IGameAssetProvider?)LocalGameAssetProvider.TryCreate(config["Assets:GameDirectory"])
                           ?? new NoAssetProvider(
                               "game install not found. Set Assets__GameDirectory to your " +
                               "\"Slay the Spire 2\" folder to show relic art");
            }
        }
        catch (Exception ex)
        {
            return new NoAssetProvider($"asset loading failed ({ex.GetType().Name}), showing monograms instead");
        }
    }
}
