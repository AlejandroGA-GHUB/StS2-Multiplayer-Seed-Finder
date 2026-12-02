'use strict';

const $ = s => document.querySelector(s);
const el = (tag, cls, text) => {
  const n = document.createElement(tag);
  if (cls) n.className = cls;
  if (text != null) n.textContent = text;
  return n;
};

let catalog = null;

// This machine's own profile, once /api/profile answers. Held because the epoch sheet offers
// this account's code for sending to somebody else, which is the same exchange in reverse.
let myProfile = null;

// The last request this page actually made, for a bug report to quote. Captured at the moment
// it is sent rather than rebuilt on demand: someone who notices a wrong result and then edits
// the lobby before reporting would otherwise describe criteria that never ran.
let lastQuery = null;
// `bosses` and `events` are free lists of rows rather than one slot per act. Bosses need it
// because Ascension 10 gives the final act two of them, so "exactly this pair" is two rows;
// events because wanting two out of one act is normal.
//   bosses: { act, boss, exclude }
//   events: { act, event, within }
// `cards` is one slot per player rather than a free list: the first fight is a single reward
// per player, so there is nothing to add rows for.
/**
 * Every criterion, at its default. A function rather than a literal because Clear needs a fresh
 * one: handing back the same object would share the arrays with the state being replaced.
 */
function defaultState() {
  return {
    // The Steam branch predicted for, 'main' or 'beta'. Null until the catalog says which one
    // this machine has installed, which is the default. Not reset by Clear: it says which game
    // you play, not what you are looking for.
    branch: null,
    players: 2, characters: ['Ironclad', 'Silent'], act1: 'any', ascension: 0,
    // Neow requirements, one per row: { relic, require, cards }. A list for the same reason
    // the Ancients are one, each row carrying its own slot rule. `cards` is only ever filled
    // for the two relics that hand cards over, and naming one says that player takes it.
    neow: [],
    // Which Neow option each player is assumed to take, by slot: '' for nothing that draws
    // cards. Not a criterion — it asks nothing of the seed, it says how to READ that player's
    // card rewards, because ten of Neow's options draw off the same stream first.
    neowPicks: [],
    // Which slots of `neowPicks` the user has set themselves, by slot. An untouched slot is
    // purely derived from the Neow requirements and is refilled on every redraw; a touched one
    // is left exactly where it was put. Without this, choosing "Nothing that shifts rewards" on a
    // player whose row names a scroll would be undone by the next render, which reads as the
    // page arguing with you.
    neowPickSet: [],
    // What each player's account has revealed, by slot: null for "assumed to match yours",
    // otherwise { code, revealed, total, missing } as imported from their progress.save.
    // Not a criterion either. It is an INPUT to generation, and getting it wrong is not
    // confined to the player it is wrong about: the relic bags are shuffled one per player off
    // one shared stream, so a partner with differently sized pools moves every draw after their
    // bag, the acts included.
    epochs: [],
    ancients: [], bosses: [], events: [], cards: [], shops: [], chests: [],
    // Exact by default: a pick's badge means the fight it names until the user says otherwise.
    cardOrder: 'exact',
    // Keyed by act, NOT stored on each chest row. How far the shared bag had been drained when
    // the party reached a chest is one fact about the run, so every relic named for that chest
    // has to be read at the same drain count. See ChestSatisfies.
    chestTolerance: {},
    extraChests: 0,
    // Custom run modifiers. Either of these makes it a Custom run, which is what takes Neow
    // away; `specialized` is one { card } per player, the card they start five copies of.
    //
    // `otherModsOn` is a single switch standing for all seven modifiers that change nothing the
    // finder predicts. It is one switch rather than seven tickboxes because the prediction
    // cannot tell them apart: each spends no Rewards draws and touches no generation hook, so
    // the search is sent all seven and reads the same answer any subset would have given.
    specializedOn: false,
    // AllStar hands every player five colourless cards and keeps them all, so this is up to five
    // wanted slugs per slot rather than one. The same slug twice asks for it to be drawn twice,
    // which is possible: each of the five draws sees the whole pool again.
    allStarOn: false,
    allStar: [],
    // Draft offers ten rewards of three and the player takes one from each, so this is up to ten
    // wanted slugs per slot, and they have to land in DIFFERENT rewards to all be takeable.
    draftOn: false,
    draft: [],
    otherModsOn: false,
    specialized: [],
    // Which CharacterCards tickboxes are on, by character name. Lobby-wide, but what each adds
    // is per player: the game's hook unions pool INSTANCES, so a player already playing a ticked
    // character gains nothing from it while everyone else gains a whole pool.
    charCards: [],
  };
}

let state = defaultState();

/**
 * The two ascension levels a prediction can depend on, and they are not interchangeable.
 * Ascension 10 is the only one that changes RUN generation, by adding the final act's second
 * boss. Ascension 7 leaves generation alone and moves the card rarity odds, so it shows up in
 * rewards from the second fight onward rather than anywhere in the acts.
 */
const DOUBLE_BOSS = 10;
const SCARCITY = 7;
const MAX_ASCENSION = 10;

/**
 * How many consecutive fights a card criterion can name. Reported by the catalog rather than
 * written here, because it is CardRewardGenerator.MaxPredictableFight and the two drifting apart
 * would show as a picker that lets you ask for something the server then rejects.
 */
let MAX_FIGHT = 3;

/** How many bosses an act ends with under the current settings. */
function bossSlots(act) {
  const last = catalog.actContent.length;
  return act === last && state.ascension >= DOUBLE_BOSS ? 2 : 1;
}

// ---- What an act can actually contain, given the Act 1 map choice ---------------------------
//
// Act 1 is the only act with two maps, and they share neither bosses nor most events. Once a
// map is chosen the other one's content is unreachable, so offering it would let a user build
// a search with no answers. These three are the single place that filtering happens.

/** The maps this act could still draw. One entry unless Act 1 is left on "Either". */
function mapsFor(act) {
  const maps = catalog.actContent.find(c => c.act === act).maps;
  const forced = soloForcedMap(act);
  if (forced) return maps.filter(m => m === forced);
  return act === 1 && state.act1 !== 'any' ? maps.filter(m => m === state.act1) : maps;
}

/**
 * The map a solo run on this profile is given for this act without a roll, or null. Only ever
 * set for a non-default act the profile has never played, which today means Underdocks. Comes
 * from the server, which applies the same rule the search does.
 */
function soloForcedMap(act) {
  return state.players === 1 ? (myProfile?.soloForcedActs?.[act - 1] ?? null) : null;
}

function reachable(list, act) {
  const maps = mapsFor(act);
  return list.filter(x => x.maps.some(m => maps.includes(m)));
}

function bossesFor(act) {
  return reachable(catalog.actContent.find(c => c.act === act).bosses, act);
}

function eventsFor(act) {
  return reachable(catalog.actContent.find(c => c.act === act).events, act);
}

/** Drops selections the current map choice has just made unreachable. */
function pruneForMap() {
  for (const b of state.bosses)
    if (b.boss && !bossesFor(b.act).some(x => x.slug === b.boss)) b.boss = '';
  for (const e of state.events)
    if (e.event && !eventsFor(e.act).some(x => x.slug === e.event)) e.event = '';
}

// ---- A themed replacement for the native <select> -------------------------------------------

/** The one open list, if any. Opening another closes it, as a native select would. */
let openList = null;

/**
 * A dropdown we draw ourselves.
 *
 * The native popup is painted by the browser rather than by the page: its highlight bar is the
 * system accent, a bright blue, and no stylesheet reaches it. `color-scheme: dark` fixes the
 * popup's background but not that bar. Owning the list is the only way to make it match the
 * panel it belongs to.
 *
 * The root is a <button> deliberately: every "disable the whole panel" pass in this file
 * already selects `button`, so `disabled` keeps working with no special case.
 *
 * @param items  [{label, value, disabled, icon}] or [{group, items:[...]}] — one level of
 *               grouping. `icon` is optional and is a zero-argument factory returning a node,
 *               so each place it appears gets its own element rather than one being moved
 *               between the closed button and the open list.
 * @param value  the selected value
 * @param onChange called with the new value; the caller re-renders, as everywhere else here
 */
function dropdown(items, value, onChange) {
  // Groups become inert header rows in the same flat list, so keyboard movement is one index.
  const rows = [];
  for (const item of items) {
    if (item.items) {
      rows.push({ group: item.group });
      for (const o of item.items) rows.push(o);
    } else {
      rows.push(item);
    }
  }
  const pickable = i => rows[i] && !rows[i].group && !rows[i].disabled;
  const chosen = rows.find(r => !r.group && r.value === value);

  const root = el('button', 'dd');
  root.type = 'button';
  root.setAttribute('aria-haspopup', 'listbox');
  root.setAttribute('aria-expanded', 'false');
  if (chosen?.icon) root.appendChild(chosen.icon());
  root.append(el('span', 'dd-value', chosen ? chosen.label : ''), el('span', 'dd-caret', '▾'));

  // The bit of the <select> API worth keeping, so callers and tests can read and set without
  // opening the list. Matching loosely means a caller need not care that act values are
  // numbers while most others are strings; the option's own value is what gets passed on.
  Object.defineProperty(root, 'value', { get: () => value });
  root.options = rows.filter(r => !r.group);
  root.pick = v => {
    const hit = root.options.find(o => String(o.value) === String(v));
    if (hit && !hit.disabled && hit.value !== value) onChange(hit.value);
  };

  let list = null;
  let active = rows.findIndex(r => !r.group && r.value === value);

  /**
   * Size and position the list so it always fits on screen.
   *
   * The height has to be computed, not capped by a constant: the page is exactly one viewport
   * tall and never scrolls, so anything the list pushes past the bottom edge is unreachable —
   * a long list like Ascension's eleven entries would simply appear to stop early.
   */
  function place() {
    const a = root.getBoundingClientRect();
    const margin = 8;
    const gap = 4;
    const below = window.innerHeight - a.bottom - gap - margin;
    const above = a.top - gap - margin;

    // Measure what it wants uncapped, so "does it fit" is asked of the real height.
    list.style.maxHeight = 'none';
    const wanted = list.offsetHeight;

    const down = wanted <= below || below >= above;
    list.style.maxHeight = Math.max(100, Math.min(wanted, down ? below : above)) + 'px';

    list.style.left = a.left + 'px';
    list.style.width = a.width + 'px';
    list.style.top = (down ? a.bottom + gap : a.top - gap - list.offsetHeight) + 'px';
  }

  function paint() {
    for (const node of list.children) {
      const i = Number(node.dataset.i);
      node.classList.toggle('is-active', i === active);
    }
    const on = list.querySelector('.is-active');
    if (on) {
      root.setAttribute('aria-activedescendant', on.id);
      on.scrollIntoView({ block: 'nearest' });
    }
  }

  function move(delta) {
    let i = active;
    for (let n = 0; n < rows.length; n++) {
      i = (i + delta + rows.length) % rows.length;
      if (pickable(i)) { active = i; paint(); return; }
    }
  }

  function close() {
    if (!list) return;
    list.remove();
    list = null;
    openList = null;
    root.setAttribute('aria-expanded', 'false');
    root.removeAttribute('aria-activedescendant');
  }

  function open() {
    if (list || root.disabled) return;
    openList?.();
    openList = close;

    list = el('div', 'dd-list');
    list.setAttribute('role', 'listbox');
    rows.forEach((r, i) => {
      const node = el('div', r.group ? 'dd-group' : 'dd-opt', r.group ?? r.label);
      // Prepended after construction so the label stays the node's text content, which the
      // type-ahead below reads.
      if (!r.group && r.icon) node.prepend(r.icon());
      node.dataset.i = i;
      node.id = `dd-${Math.random().toString(36).slice(2, 8)}-${i}`;
      if (!r.group) {
        node.setAttribute('role', 'option');
        node.setAttribute('aria-selected', String(r.value === value));
        if (r.value === value) node.classList.add('is-chosen');
        if (r.disabled) {
          node.classList.add('is-disabled');
          node.setAttribute('aria-disabled', 'true');
        } else {
          // mousedown, not click: the button would otherwise take focus back first and the
          // document-level "click outside" handler would close the list under the cursor.
          node.onmousedown = e => { e.preventDefault(); close(); onChange(r.value); };
          node.onmousemove = () => { if (active !== i) { active = i; paint(); } };
        }
      }
      list.appendChild(node);
    });

    document.body.appendChild(list);
    root.setAttribute('aria-expanded', 'true');
    if (!pickable(active)) { active = -1; move(1); }
    place();
    paint();
  }

  root.onclick = () => (list ? close() : open());

  root.onkeydown = e => {
    if (!list) {
      if (['ArrowDown', 'ArrowUp', 'Enter', ' '].includes(e.key)) { e.preventDefault(); open(); }
      return;
    }
    if (e.key === 'ArrowDown') { e.preventDefault(); move(1); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); move(-1); }
    else if (e.key === 'Home') { e.preventDefault(); active = -1; move(1); }
    else if (e.key === 'End') { e.preventDefault(); active = rows.length; move(-1); }
    else if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      if (pickable(active)) { const v = rows[active].value; close(); onChange(v); }
    } else if (e.key === 'Escape' || e.key === 'Tab') {
      close();
    } else if (e.key.length === 1) {
      // Type-ahead, the one native behaviour worth keeping.
      const from = active + 1;
      for (let n = 0; n < rows.length; n++) {
        const i = (from + n) % rows.length;
        if (pickable(i) && rows[i].label.toLowerCase().startsWith(e.key.toLowerCase())) {
          active = i;
          paint();
          return;
        }
      }
    }
  };

  root.onblur = close;
  return root;
}

// The list is positioned against the viewport, so anything that moves the button invalidates
// it. Closing is what a scroll should do anyway when the panel under it is scrolling away.
//
// Except when the scroll IS the list. This listener is on the capture phase to catch the
// scrolling criteria panel, which also means it sees a wheel over the list's own overflow —
// and closing there makes every entry below the fold unreachable, so a long list looks like
// it simply stops early.
window.addEventListener('scroll', e => {
  if (!e.target?.closest?.('.dd-list')) openList?.();
}, true);
window.addEventListener('resize', () => openList?.());
document.addEventListener('mousedown', e => {
  // `closest` is optional-chained because not every mousedown target is an Element: a press
  // on the document itself hands us one without it, and the throw would leave the list stuck
  // open with no way to dismiss it.
  if (openList && !e.target?.closest?.('.dd, .dd-list')) openList();
});

// ---- A themed replacement for the native number spinner -------------------------------------

/**
 * The browser's own spinner is a fixed widget that ignores the page's colours, so it lands as
 * a white box in the middle of a dark panel. This is the same control drawn by us.
 */
function stepper(value, min, max, onChange) {
  const wrap = el('div', 'stepper');
  const input = el('input');
  input.type = 'number';
  input.min = String(min);
  input.max = String(max);
  input.value = String(value);

  const clamp = n => Math.min(max, Math.max(min, n));

  const commit = n => {
    const v = clamp(Number.isFinite(n) ? n : min);
    input.value = String(v);
    sync();
    onChange(v);
  };

  const step = (label, delta) => {
    // type=button matters: these live inside the criteria <form>, and a bare <button>
    // submits it, which would fire a search on every click.
    const b = el('button', 'step', label);
    b.type = 'button';
    b.tabIndex = -1;
    b.onclick = () => commit(Number(input.value) + delta);
    return b;
  };

  const dec = step('−', -1);
  const inc = step('+', 1);
  function sync() {
    dec.disabled = Number(input.value) <= min;
    inc.disabled = Number(input.value) >= max;
  }

  input.onchange = () => commit(Number(input.value));
  sync();

  wrap.append(dec, input, inc);
  return wrap;
}
let stream = null;

// Whether the start index in the box was typed by the user. A random start is reported in the
// status line but never fed back into the field, so leaving it blank means "random every time".
let startIsUserSet = false;
let lastStart = null;

// Which engine the last search ran on, named either way. It used to be shown only when a GPU
// took part, on the grounds that the CPU was the normal case; now that most criteria can be
// accelerated, which one you got is the thing worth knowing, and silence reads as "no idea".
let lastEngine = 'CPU';

// Seeds examined by the last search, which on an accelerated one is very different from the
// number that reached the criteria chain. See SearchProgress.
let lastScanned = 0;

// Seeds per second, as a phrase. Null when there is nothing to divide yet, which is the first
// tick of every search and the whole of a search too short to have one.
function formatRate(seeds, seconds) {
  if (!(seeds > 0) || !(seconds > 0)) return null;
  const rate = seeds / seconds;
  // B rather than the SI G. This is read by players, not by engineers, and "3.07 B seeds/s"
  // is the phrase they would say out loud.
  if (rate >= 1e9) return `${(rate / 1e9).toFixed(2)} B seeds/s`;
  if (rate >= 1e6) return `${(rate / 1e6).toFixed(1)} M seeds/s`;
  if (rate >= 1e3) return `${Math.round(rate / 1e3).toLocaleString()} k seeds/s`;
  return `${Math.round(rate).toLocaleString()} seeds/s`;
}

// ---- Art, with a generated monogram whenever there is none ----------------------------------
//
// Relics and cards are both drawn by everything below, and a card can share a slug with a
// relic, so every lookup is keyed by kind as well. `kind` is also the asset route, so a new
// kind needs nothing here beyond an endpoint that serves it.

const artIndex = new Map();   // "kind:slug" -> true when the server said it can serve art

const key = (kind, slug) => kind + ':' + slug;

/** Deterministic hue per relic so monograms stay distinguishable and stable. */
function hueOf(name) {
  let h = 0;
  for (const c of name) h = (h * 31 + c.charCodeAt(0)) | 0;
  return Math.abs(h) % 360;
}

function iconFor(slug, name, size, kind = 'relic') {
  if (artIndex.get(key(kind, slug))) {
    const img = el('img', 'icon' + (kind === 'relic' ? '' : ' is-' + kind));
    // Tint the box while the icon is in flight so the grid never shows empty holes — the
    // first request for each one has to decode a compressed texture server-side.
    img.style.background = `hsl(${hueOf(name)} 26% 30%)`;
    img.src = `/api/asset/${kind}/${slug}`;
    img.alt = '';
    img.loading = 'lazy';
    img.onload = () => { img.style.background = ''; };
    // If art fails at request time, swap in the monogram rather than showing a broken image.
    img.onerror = () => img.replaceWith(monogram(name, size));
    if (size) { img.style.width = img.style.height = size + 'px'; }
    return img;
  }
  return monogram(name, size);
}

/** The "nothing chosen" tile. Neutral grey and a question mark, so it reads as a wildcard
 *  rather than as a relic whose art failed to load. */
function anyIcon(size) {
  const n = el('span', 'icon mono is-any', '?');
  if (size) { n.style.width = n.style.height = size + 'px'; }
  return n;
}

function monogram(name, size) {
  const n = el('span', 'icon mono', name.replace(/[^A-Za-z ]/g, '').split(' ')
    .filter(Boolean).slice(0, 2).map(w => w[0]).join(''));
  n.style.background = `hsl(${hueOf(name)} 32% 46%)`;
  if (size) { n.style.width = n.style.height = size + 'px'; }
  return n;
}

// ---- Descriptions -----------------------------------------------------------------------------

const textIndex = new Map();   // "kind:slug" -> { description, note }

/**
 * Renders the game's own markup into DOM nodes. Descriptions arrive as [gold]…[/gold] spans
 * around keywords and numbers; building elements rather than assigning innerHTML keeps the
 * text inert no matter what a future patch puts in there.
 */
// Event text uses a wider palette than relic text does, plus two animation tags. Anything not
// listed still parses — the tag is consumed and simply adds no class — so an unknown one costs
// styling rather than leaving "[jitter]" sitting in the middle of a sentence. The animations are
// deliberately not reproduced: a tooltip that shakes is harder to read, not more faithful.
const TAGS = new Set([
  'gold', 'blue', 'red', 'purple', 'green', 'shake', 'orange', 'aqua', 'rainbow', 'b',
]);

function renderMarkup(text, into) {
  const stack = [];                       // open tags, innermost last
  const re = /\[(\/?)([a-z]+)\]/g;
  let at = 0, m;

  const emit = s => {
    if (!s) return;
    const cls = stack.filter(t => TAGS.has(t)).map(t => 'mk-' + t).join(' ');
    into.appendChild(cls ? el('span', cls, s) : document.createTextNode(s));
  };

  while ((m = re.exec(text)) !== null) {
    emit(text.slice(at, m.index));
    if (m[1]) {
      // Close the matching tag. Unbalanced markup closes nothing rather than unwinding.
      const i = stack.lastIndexOf(m[2]);
      if (i >= 0) stack.splice(i, 1);
    } else {
      stack.push(m[2]);
    }
    at = re.lastIndex;
  }
  emit(text.slice(at));
}

// ---- Tooltip ----------------------------------------------------------------------------------

let tipFor = null;

function showTip(anchor, name, slug, kind = 'relic') {
  const info = textIndex.get(key(kind, slug));
  if (!info || (!info.description && !info.note)) return;

  const tip = $('#tip');
  tip.replaceChildren();
  tip.appendChild(el('b', null, name));
  if (info.description) {
    const body = el('div', 'tip-body');
    renderMarkup(info.description, body);
    tip.appendChild(body);
  }
  if (info.note) tip.appendChild(el('div', 'tip-note', info.note));

  // While the picker is open it owns the top layer, so the tooltip has to be inside it.
  const host = $('#picker').open ? $('#picker') : document.body;
  if (tip.parentElement !== host) host.appendChild(tip);

  tip.hidden = false;
  tipFor = anchor;

  // Place it above the anchor, or below when there is no room, clamped to the viewport.
  const a = anchor.getBoundingClientRect();
  const t = tip.getBoundingClientRect();
  const margin = 8;
  let top = a.top - t.height - margin;
  if (top < margin) top = a.bottom + margin;
  let left = a.left + a.width / 2 - t.width / 2;
  left = Math.max(margin, Math.min(left, window.innerWidth - t.width - margin));
  tip.style.top = top + 'px';
  tip.style.left = left + 'px';
}

function hideTip(anchor) {
  if (anchor && tipFor !== anchor) return;
  $('#tip').hidden = true;
  tipFor = null;
}

/** Makes a node explain itself on hover, if we have anything to say about it. */
function withTip(node, slug, name, kind = 'relic') {
  if (!textIndex.has(key(kind, slug))) return node;
  node.addEventListener('mouseenter', () => showTip(node, name, slug, kind));
  node.addEventListener('mouseleave', () => hideTip(node));
  return node;
}

// Any scroll invalidates the position, and the picker body scrolls under the cursor.
window.addEventListener('scroll', () => hideTip(), true);

// ---- Relic picker --------------------------------------------------------------------------

let pickerResolve = null;
// Set only while a multi-select picker is open. Its presence is what makes closing the dialog
// COMMIT the picks rather than discard them, which is the behaviour that lets someone name two
// fights and simply leave.
let pickerMulti = null;

/**
 * Opens the picker.
 *
 * Single-select by default: one click resolves with the item and closes. Passing `multi` turns
 * it into a running list instead, resolving with an array of slugs in click order.
 *
 * @param multi `{ max, initial, disableAt }` or null.
 *   `disableAt(item, position)` is true when the item cannot be the pick at that 0-based
 *   position. Cards use it for rares, which only some fights can roll (never fight 1, and only
 *   fight 3 from Ascension 7), and it has to be re-evaluated on every render because taking a
 *   pick back changes which fight the remaining ones mean.
 *   `skippable` shows a strip of the fights with buttons to skip one, so a pick can be for a
 *   later fight alone. A skip is a null in the chosen list: position is still the fight.
 */
function openPicker(title, groups, kind = 'relic', multi = null) {
  $('#pickerTitle').textContent = title;
  $('#pickerSearch').value = '';

  pickerMulti = multi ? { ...multi, chosen: [...(multi.initial ?? [])] } : null;

  const hint = $('#pickerHint');
  hint.hidden = !multi;
  if (multi) hint.textContent = multi.hint
    ?? `Click up to ${multi.max} cards. The first is fight 1, the next fight 2, and so on. `
       + (multi.skippable ? 'Skip a fight to leave it open, so a card can be for fight 3 alone. ' : '')
       + 'Close this when you have the ones you want.';

  render('');

  // Must be wired before the return, not after it. `render` is a hoisted function declaration
  // so calling it above works either way, but a plain assignment below the return is simply
  // unreachable — which is what silently left the search box inert.
  $('#pickerSearch').oninput = e => render(e.target.value);

  $('#picker').showModal();
  $('#pickerSearch').focus();
  return new Promise(res => { pickerResolve = res; });

  function render(filter) {
    renderFights(filter);
    const body = $('#pickerBody');
    body.replaceChildren();
    const f = filter.trim().toLowerCase();

    for (const g of groups) {
      const items = g.items.filter(r => !f || r.name.toLowerCase().includes(f) || r.slug.includes(f));
      if (!items.length) continue;

      body.appendChild(el('div', 'group-title', g.title));
      const grid = el('div', 'grid');
      for (const r of items) {
        const tile = el('button', 'tile');
        tile.type = 'button';
        tile.appendChild(iconFor(r.slug, r.name, 26, kind));
        const label = el('div', 'label');
        label.appendChild(el('b', null, r.name));
        if (g.sub) label.appendChild(el('small', null, g.sub));
        tile.appendChild(label);

        if (pickerMulti) {
          // Every position this card holds, not just the first. A card can be asked for more
          // than once: twice in a fight picker means two different fights, and in a set picker
          // it means drawn or offered twice.
          const held = [];
          for (let i = 0; i < pickerMulti.chosen.length; i++)
            if (pickerMulti.chosen[i] === r.slug) held.push(i);

          const full = pickerMulti.chosen.length >= pickerMulti.max;
          // Judged at the position the NEXT pick would take, which is the fight it would name.
          // The same card can be illegal as fight 1 and legal as fight 3.
          const blocked = pickerMulti.disableAt?.(r, pickerMulti.chosen.length, pickerMulti.chosen)
            ?? false;

          if (held.length > 0) {
            tile.classList.add('is-picked');

            // Numbered only where the order MEANS something. A Neow payload shows all its
            // cards at once and you keep one, so a badge reading "2" there would invent an
            // ordering the search does not have; a count does not, so a repeat reads "x2".
            tile.appendChild(pickerMulti.ordered === false
              ? el('span', 'fight-badge is-tick', held.length > 1 ? `×${held.length}` : '✓')
              : el('span', 'fight-badge', held.map(i => i + 1).join('·')));

            // The stepper, which is the only way to ask for a second copy. It appears once a
            // card is picked rather than always, so the common case of picking one card is
            // exactly as it was: click to pick, click again to clear.
            //
            // Suppressed entirely where a repeat cannot happen. A Neow payload blacklists each
            // pick from the ones after it, so every card it hands over is distinct and a "give
            // me two of these" can never be satisfied; offering the control would be inviting a
            // search the server then refuses.
            const step = pickerMulti.unique ? null : el('span', 'step');
            if (step && held.length > 1) {
              const minus = el('span', 'step-btn', '−');
              minus.dataset.step = 'down';
              minus.title = 'Ask for one fewer';
              step.appendChild(minus);
            }
            const plus = el('span', 'step-btn' + (full || blocked ? ' is-off' : ''));
            plus.textContent = '+';
            plus.dataset.step = full || blocked ? 'none' : 'up';
            plus.title = full
              ? 'That is as many as this can hold'
              : blocked
                ? 'Another copy cannot land where it would have to'
                : 'Ask for another copy';
            if (step) {
              step.appendChild(plus);
              tile.appendChild(step);
            }
          }

          tile.disabled = held.length === 0 && blocked;
          tile.onclick = e => {
            const step = e.target.dataset?.step;
            if (step === 'none') return;
            if (step === 'up') addOne(r, filter);
            else if (step === 'down') removeOne(r, filter);
            else toggle(r, filter);
          };
        } else {
          tile.onclick = () => { $('#picker').close(); pickerResolve?.(r); pickerResolve = null; };
        }
        grid.appendChild(withTip(tile, r.slug, r.name, kind));
      }
      body.appendChild(grid);
    }
    if (!body.children.length) body.appendChild(el('div', 'empty', 'Nothing matches that.'));
  }

  /**
   * What each fight holds, and the buttons that skip one. Only a card picker asks for it.
   *
   * A skip is a placeholder in the chosen list, so the next card lands one fight later; it is
   * only offered while a later fight is left to pick for, since skipping the last fight is the
   * same as not picking. Undo takes the most recent skip back.
   */
  function renderFights(filter) {
    const strip = $('#pickerFights');
    strip.hidden = !pickerMulti?.skippable;
    if (strip.hidden) return;
    strip.replaceChildren();

    const chosen = pickerMulti.chosen;
    for (let f = 0; f < pickerMulti.max; f++) {
      const slot = el('span', 'fight-slot');
      slot.appendChild(el('span', 'fight-badge', String(f + 1)));
      if (f < chosen.length && chosen[f] === null) {
        slot.classList.add('is-skip');
        slot.appendChild(el('span', null, 'Skipped'));
      } else if (f < chosen.length) {
        slot.appendChild(el('span', null, pickerMulti.itemFor?.(chosen[f])?.name ?? chosen[f]));
      } else if (f === chosen.length) {
        slot.classList.add('is-next');
        slot.appendChild(el('span', null, 'Next pick'));
      } else {
        slot.classList.add('is-empty');
        slot.appendChild(el('span', null, 'Open'));
      }
      strip.appendChild(slot);
    }

    if (chosen.length < pickerMulti.max - 1) {
      const skip = el('button', 'icon-btn', `Skip fight ${chosen.length + 1}`);
      skip.type = 'button';
      skip.onclick = () => { chosen.push(null); render(filter); };
      strip.appendChild(skip);
    }
    if (chosen.length && chosen[chosen.length - 1] === null) {
      const undo = el('button', 'icon-btn', 'Undo skip');
      undo.type = 'button';
      undo.onclick = () => { chosen.pop(); render(filter); };
      strip.appendChild(undo);
    }
  }

  /**
   * Picks a card, or clears it entirely. Clicking a picked tile removes EVERY copy, which keeps
   * the one-card case behaving exactly as it always has: click to pick, click again to undo.
   * A second copy is only ever added through the stepper, so it cannot happen by accident.
   */
  function toggle(item, filter) {
    const chosen = pickerMulti.chosen;
    if (chosen.includes(item.slug)) {
      for (let i = chosen.length - 1; i >= 0; i--)
        if (chosen[i] === item.slug) chosen.splice(i, 1);
      settle(filter);
      return;
    }
    addOne(item, filter);
  }

  /** One more copy, if there is room for it. */
  function addOne(item, filter) {
    if (pickerMulti.chosen.length >= pickerMulti.max) return;
    pickerMulti.chosen.push(item.slug);
    settle(filter);
  }

  /** One fewer copy: the LAST one, so earlier positions keep the fights they already name. */
  function removeOne(item, filter) {
    const chosen = pickerMulti.chosen;
    const at = chosen.lastIndexOf(item.slug);
    if (at < 0) return;
    chosen.splice(at, 1);
    settle(filter);
  }

  /**
   * Re-checks the picks after any change, then redraws or closes.
   *
   * Order IS the fight number, so removing an earlier pick renumbers everything after it, and
   * that can push a card into a fight that cannot roll it: a rare from fight 2 into fight 1, or
   * at A7+ from fight 3 into fight 2. Dropping it is the only consistent answer; the alternative
   * is refusing a removal for a reason that happens two rows further down.
   *
   * Reaching the cap closes the dialog rather than making the user find the close button for a
   * choice they have finished making.
   */
  function settle(filter) {
    const chosen = pickerMulti.chosen;
    for (let i = 0; i < chosen.length;) {
      // Judged against everything BEFORE it, which is what the position would see on the way in.
      if (pickerMulti.disableAt?.(pickerMulti.itemFor?.(chosen[i]), i, chosen.slice(0, i)))
        chosen.splice(i, 1);
      else i++;
    }

    if (chosen.length >= pickerMulti.max) { $('#picker').close(); return; }
    render(filter);
  }
}

$('#picker').addEventListener('close', () => {
  hideTip();
  // Hand the tooltip back to the page, or it goes with the dialog when that hides.
  document.body.appendChild($('#tip'));
  // A multi-select picker COMMITS on close, however it was closed. Escape, the backdrop and the
  // × all mean "done", because stopping at one or two picks is the ordinary case rather than a
  // cancellation. Single-select still resolves null, where closing really is a cancel.
  // Skips left at the end skip nothing, so they are dropped rather than handed back.
  pickerResolve?.(pickerMulti ? trimSkips(pickerMulti.chosen) : null);
  pickerResolve = null;
  pickerMulti = null;
});
$('#pickerClose').onclick = () => $('#picker').close();

// Clicking the backdrop closes too — the dialog element itself fills only the panel, so a
// click whose target is the dialog is a click outside the panel.
$('#picker').addEventListener('click', e => { if (e.target === $('#picker')) $('#picker').close(); });

// ---- The two header buttons ------------------------------------------------------------------

// All prose, written in index.html, so opening it is the whole feature. Same close behaviour as
// the picker rather than a second convention.
$('#whyBtn').onclick = () => $('#whySheet').showModal();
$('#whyClose').onclick = () => $('#whySheet').close();
$('#whySheet').addEventListener('click', e => { if (e.target === $('#whySheet')) $('#whySheet').close(); });

// ---- Per-section info ------------------------------------------------------------------------
//
// Every criteria panel used to carry its explanation as a paragraph under its own controls. That
// text is worth having and none of it has been cut, but it is read once and then scrolled past for
// the rest of the session, and in the card panel it outweighed the controls three to one.
//
// So it moved behind the ? on each section header, into one dialog reused by all of them. Bodies
// are functions rather than strings because several name values that only exist at runtime: how
// many fights are predictable, and how many players are in the lobby.
//
// What did NOT move is anything that answers back about the criteria you currently have. A search
// that can never match, and a panel that is disabled until characters are set, are both about the
// state of the form rather than about the game, and neither is any use behind a click.

const INFO = {
  act1map: {
    title: 'Act 1 map',
    body: () => [
      { lead: 'Act 1 is one of two maps and the seed decides which. Choosing here narrows the '
            + 'search to seeds that give you that one.' },
      'It is drawn on its own RNG, separate from everything else, so narrowing to one map costs '
        + 'almost nothing as it is the first thing each seed is tested against.',
      'The two maps have separate bosses, so naming an Act 1 boss under Bosses pins the map as '
        + 'well. Setting this on its own is what you want when the map matters and the boss does '
        + 'not.',
    ],
  },

  neow: {
    title: 'Neow (Act 1)',
    body: () => [
      { lead: 'Neow is the Ancient at the start of Act 1, and every player is offered their own '
            + 'roll. P1 and P2 do not see the same thing, which is why each row here carries its '
            + 'own player rule.' },
      { h: 'Where an offer comes from' },
      'Three groups feed one player’s options. The curse branch trades a curse for the relic. The '
        + 'positive pool is what is offered with nothing attached. The coin-flip pairs are settled '
        + 'first, with one relic of each pair joining the pool and the other dropping out, so a '
        + 'relic from a pair is only there some of the time.',
      { h: 'Stacking rows' },
      'Rows are separate requirements, each with its own player rule, so "Silken Tress for '
        + 'everyone, and Golden Pearl for P2" is one search rather than two.',
      { h: 'The options that hand over cards' },
      'Arcane Scroll and Hefty Tablet give cards as well as a relic. Name either one and the row '
        + 'grows a field for the rare cards it produces, drawn from that player’s own pool.',
      'Every Neow option that hands out cards, which is Arcane Scroll, Hefty Tablet, Massive '
        + 'Scroll, Scroll Boxes and Neow’s Bones, draws off the same stream that player’s fight '
        + 'rewards come from. Taking one shifts their fight predictions along, so say what they '
        + 'took and the card panel reads from the right place. It affects only the player who took '
        + 'it, and every other Neow choice is free.',
      { h: 'The options that hand over relics' },
      'Small and Large Capsule pull one or two relics from the front of that player’s own bag, '
        + 'and Neow’s Bones deals two of Neow’s own options plus a curse. Name any of them and the '
        + 'row grows a field for the relics. The relics are certain whatever anyone else picks. '
        + 'The curse is not always: it comes off a stream the whole run shares, so it is only '
        + 'matched on seeds where nobody at the table could move it first.',
    ],
  },

  ancients: {
    title: 'Ancients (Acts 2 and 3)',
    body: () => [
      { lead: 'Acts 2 and 3 each open with an Ancient, the same way Act 1 opens with Neow.' },
      'Which Ancient appears depends on player count. What it offers is rolled per player, like '
        + 'Neow.',
      'The Ancient itself is run level, so everybody in the lobby meets the same one. Only the '
        + 'relics it hands over belong to a slot, which is why these rows take a player rule and '
        + 'the Bosses rows do not.',
    ],
  },

  cards: {
    title: 'Fight card rewards',
    body: () => [
      { lead: 'The first room of a run is always a fight, and each player rolls their own reward '
            + 'for it, so fight 1 needs no assumptions.' },
      { h: 'What the rows mean' },
      `Pick up to ${MAX_FIGHT} cards per player: the first is fight 1, the next fight 2, then `
        + 'fight 3.',
      'Exact order pins each pick to the fight beside it. Any order still wants one card per '
        + 'fight, it just stops caring which, so it is the looser ask and the faster search.',
      { h: 'What has to be true when you play' },
      'Every fight after the first assumes you walk straight into the next monster room, with no '
        + `shop, elite, event or rest between, so all ${MAX_FIGHT} have to be consecutive.`,
      'Fight 1 can never offer a Rare. Below Ascension 7, fights 2 and 3 can. From Ascension 7 '
        + '(Scarcity) the rare odds climb so slowly that only the last card of fight 3 can be Rare, '
        + 'so fight 3 is the only place to ask for one there.',
      'A Rare also resets the rare odds to their floor. Below Ascension 7 a player can still be '
        + 'offered Rares in both fights 2 and 3, but only when the first comes early in fight 2, '
        + 'which makes that pair very unlikely. From Ascension 7 it is impossible: one Rare per '
        + 'player at most.',
      'None of this changes with what was taken at Neow: the rare penalty is a counter those '
        + 'relics never touch.',
      'Say what a player took at Neow above and their rewards are read from the right place in the '
        + 'stream, since the options listed there draw off it first.',
    ],
  },

  shops: {
    title: 'Shop relic (third slot)',
    body: () => [
      { lead: 'A merchant stocks three relics and only the third is predicted here. Its '
            + 'rarity is fixed rather than rolled, and filling it draws no randomness at all, so '
            + 'it is simply the next relic off that player’s bag.' },
      'Each shop takes one relic off the back of your bag, so this is a fixed order rather than a '
        + 'floor. Counting is by shops actually entered, and walking past one moves everything '
        + 'after it up.',
      'The other two relic slots roll against a counter your own run has already moved, so no seed '
        + 'decides them.',
    ],
  },

  chests: {
    title: 'Treasure chest',
    body: () => [
      { lead: 'One chest per act, at floors 9, 24 and 38 in co-op or 10, 26 and 41 solo, and no route skips it. It puts one '
            + 'relic per player on the table and the whole party votes, so this asks what is in '
            + 'the chest, not who gets it.' },
      'The rarity is exact. The relic itself assumes nobody has pulled one out of the shared bag '
        + 'yet, since an elite reward, a merchant’s stock or a relic event each remove one.',
      { h: 'Allow taken earlier' },
      'Raise it to accept the next relics of that rarity instead. The setting belongs to the chest '
        + 'rather than to one relic: it says how much of the bag was already gone by that floor, '
        + 'so naming two relics for one chest asks for both of them to be there after the same '
        + 'amount of drain.',
    ],
  },

  bosses: {
    title: 'Bosses',
    body: () => [
      { lead: 'Bosses are the same for everybody in the lobby, so unlike Neow and the Ancients '
            + 'these rows take no player rule.' },
      'Act 1’s two maps have separate bosses, so choosing one also pins the map.',
      'At Ascension 10 the final act has two bosses, so two rows on that act pin the pair.',
      { h: 'Ruling one out' },
      'A row can exclude a boss instead of asking for it, which matches every seed that does not '
        + 'give you that one. Excluding is blocked where it would leave an act with fewer bosses '
        + 'than it has to draw, since no seed could answer that.',
    ],
  },

  modifiers: {
    title: 'Modifiers',
    body: () => [
      { lead: 'Slay the Spire 2 Custom runs can be started with modifiers ticked on. This panel '
            + 'is where you tell the finder which ones, because a Custom run is a different kind '
            + 'of run rather than another filter on this one.' },
      { h: 'What is supported' },
      'Four have their own controls and are predicted in full: Specialized, Draft, All Star, and '
        + 'adding another character\u2019s cards. Each has its own "?" with the detail. Seven more '
        + 'sit behind a single switch at the bottom, because they change nothing this tool '
        + 'predicts and so one of them on is the same as all seven.',
      'The rest are left out on purpose. They move things already predicted here, so offering '
        + 'them would mean handing back answers that look right and are not.',
      { h: 'They combine' },
      'Tick as many as your lobby has. The ones that hand out cards do it in the game\u2019s own '
        + 'order, off the same per-player stream the fight card rewards come from, so the rewards '
        + 'below are read from after them. Specialized spends one draw, All Star five and Draft '
        + 'sixty, and the card panel accounts for whichever are on.',
      { h: 'What it does to Neow' },
      'A Custom run has no Neow offer at all. The game replaces the three options with one forced '
        + 'option per modifier, so the Neow panel switches off while this is on, and results show '
        + 'no offer rather than one that will never happen.',
      'Everything else still holds. The acts, bosses, Ancients, encounters, events and the map '
        + 'are all unaffected, and a run with Specialized on has been checked against the game '
        + 'to confirm it.',
      { h: 'The seven behind one switch' },
      'Hoarder, Flight, Midas, Murderous, Night Terrors, Terminal and Cursed Run change nothing '
        + 'this tool predicts. None of them adds a Neow option, so none moves a card reward, and '
        + 'none touches the acts, the bags or the map. One of them being on is therefore the same '
        + 'as all seven, which is why they share a single switch instead of a tickbox each: the '
        + 'only thing the finder learns from it is that the run is Custom.',
      { h: 'The ones still missing' },
      'Each one has to be read out of the game before it can be offered, because several move '
        + 'things this tool already predicts. Big Game Hunter rewrites the generated map, Deadly '
        + 'Events edits the relic bags and the room odds, and Vintage swaps card rewards for '
        + 'relics and drains the shared bag as you play. Listing one before it is modelled would '
        + 'let a search return answers that look right and are not.',
    ],
  },

  specialized: {
    title: 'Specialized',
    body: () => [
      { lead: 'Specialized gives every player five copies of a single card at the start of the '
            + 'run, and which card is decided by the seed.' },
      { h: 'Why it is only one draw' },
      'It picks one card flat across the player\u2019s own pool and then clones it five times. '
        + 'There is no rarity roll and no upgrade roll, so a Rare is exactly as likely as a '
        + 'Common and exactly as easy to search for. That is unusual: everywhere else in this '
        + 'tool a Rare is the expensive ask.',
      'The draw comes off the same per-player stream the fight card rewards use, so each player '
        + 'gets their own card from one seed, and the rewards below are read from after it.',
      { h: 'What it does not read' },
      'The player\u2019s own pool, even with another character\u2019s cards added. Specialized builds '
        + 'its card a different way from a reward, one the added pools are not applied to, so '
        + 'the two can be on together without the starting card changing.',
      'Verified against a real custom run, with the saved deck as the oracle.',
    ],
  },

  draft: {
    title: 'Draft',
    body: () => [
      { lead: 'Draft replaces your starting deck with ten card rewards of three, taken one after '
            + 'another at the start of the run. You keep one card from each, and you cannot '
            + 'skip, so you come away with exactly ten.' },
      { h: 'What the seed decides, and what you do' },
      'The seed fixes all thirty cards on offer and which reward each sits in. Which ten you '
        + 'come away with is your choice, so a pick here is a claim about what is REACHABLE '
        + 'rather than about what you end up holding.',
      'Two cards you ask for have to turn up in different rewards, because taking one closes '
        + 'that reward. Asking for the same card twice asks for it in two of the ten.',
      { h: 'Rares behave differently here' },
      'A fight reward starts with the rare chance pushed below zero, which is why fight 1 can '
        + 'never offer one. Draft rolls against the plain base odds instead, and never moves that '
        + 'counter, so a Rare can appear in any of the ten rewards, including the first.',
      'Because it moves no counter, it also leaves your later fight rewards starting from the '
        + 'normal odds. It spends sixty draws, so those rewards shift along, and the panel '
        + 'accounts for that.',
    ],
  },

  allStar: {
    title: 'All Star',
    body: () => [
      { lead: 'All Star hands every player five colourless cards at the start of the run, and '
            + 'they keep all five. Which five is decided by the seed, off the same per-player '
            + 'stream the fight card rewards come from.' },
      { h: 'Rares are cheap here' },
      'The colourless pool holds 65 cards, 40 Uncommon and 25 Rare, with no Commons at all. Each '
        + 'of the five is a flat pick across that pool with no rarity roll, so about two in five '
        + 'draws is a Rare. Everywhere else in this tool a Rare is the expensive ask.',
      'The five draws are independent, so the same card can come up more than once. Naming a '
        + 'card twice asks for exactly that.',
      { h: 'What it costs the card rewards' },
      'Five draws, taken before any fight. The fight card rewards below are read from after '
        + 'them, so they move, and the panel accounts for it. Specialized can be on at the same '
        + 'time: its one draw comes first, then these five.',
      'Your character does not matter here. The colourless pool is the same for everyone, which '
        + 'makes this the only card criterion in the tool that needs no character picked.',
    ],
  },

  charCards: {
    title: 'Adding a character’s cards',
    body: () => [
      { lead: 'In the game this is one modifier with a tickbox per character, and any number of '
            + 'them can be on. Each adds that character’s whole card pool to every fight '
            + 'card reward in the run, so the pickers above offer those cards as well.' },
      { h: 'It does not affect everyone equally' },
      'A player already playing a ticked character gains nothing from it. The game adds the pool '
        + 'by identity and theirs is already there, so "Ironclad cards" doubles a Silent '
        + 'player’s pool and does nothing at all for an Ironclad one, in the same lobby, '
        + 'off the same tickbox. The note under the tickboxes says which case each player is in.',
      { h: 'What it does not reach' },
      'Specialized still draws from the player’s own pool. It builds its card a different '
        + 'way, one the added pools are not applied to, so the two can be on together without '
        + 'the starting card changing.',
      'Only the five characters in the game are offered. A modded character would add a pool that '
        + 'does not exist in the game files, so nothing about that lobby could be predicted.',
    ],
  },

  events: {
    title: 'Events',
    body: () => [
      { lead: 'Each act shuffles its whole event pool once and hands them out from the front, so '
            + 'the order is fixed by the seed.' },
      'How far down that order you get is not fixed. A room gives you the next event you currently '
        + 'qualify for and have not already seen, and health, gold, deck contents and the act you '
        + 'are in all gate entries.',
      'That is what the "within the first" number is for: it says how far down the order you are '
        + 'willing to look, and a smaller one is the stronger ask. Read a match as near the front '
        + 'of the queue rather than as a promise.',
    ],
  },
};

function openInfo(key) {
  const info = INFO[key];
  if (!info) return;

  $('#infoTitle').textContent = info.title;

  const body = $('#infoBody');
  body.replaceChildren();
  for (const part of info.body()) {
    if (typeof part === 'string') body.appendChild(el('p', null, part));
    else if (part.h) body.appendChild(el('h3', null, part.h));
    else if (part.lead) body.appendChild(el('p', 'lead', part.lead));
  }
  // The dialog is reused, so a sheet read to the bottom would leave the next one scrolled.
  body.scrollTop = 0;

  $('#infoSheet').showModal();
}

for (const infoBtn of document.querySelectorAll('.info-btn'))
  infoBtn.onclick = () => openInfo(infoBtn.dataset.info);

$('#infoClose').onclick = () => $('#infoSheet').close();
$('#infoSheet').addEventListener('click', e => {
  if (e.target === $('#infoSheet')) $('#infoSheet').close();
});

/** Sets a panel hint, taking the element out of the flow entirely when there is nothing to say. */
function setHint(sel, text) {
  const n = $(sel);
  n.textContent = text || '';
  n.hidden = !text;
}

// ---- Run modifiers ---------------------------------------------------------------------------
//
// A Custom run, which is a different kind of run rather than another filter on this one. The
// game's own gate is blunt: Neow.GenerateInitialOptions opens with
// `if (RunState.Modifiers.Count <= 0)` and only then builds the curse branch, the positive pool
// and the coin flips. With any modifier ticked the player instead gets one forced option per
// modifier and no relic offer at all. So this panel does not narrow the Neow panel, it disables
// it, and the results stop showing a Neow row.
//
// The panel has two halves, because the game's sixteen modifiers fall into two kinds.
//
// Specialized is picked individually: its payload is predictable, so it has its own row of card
// pickers and its draws shift the card rewards below.
//
// The other half is one switch for the seven that change NOTHING here: Hoarder, Flight, Midas,
// Murderous, Night Terrors, Terminal and Cursed Run. None adds a Neow option, none overrides a
// generation hook, and none clears the starting deck, so the only thing the finder learns from
// them is that the run is Custom. One of them on and all seven on give the same answer, which is
// why asking which is which would be asking for detail the prediction cannot use.
//
// Several of the remaining modifiers DO move predictions (BigGameHunter rewrites the generated
// map, DeadlyEvents edits the relic bags and room odds, Vintage drains the shared bag in play),
// so they are in neither half: listing them would invite a search whose other answers were
// quietly wrong.

/** Whether this lobby is a Custom run at all, from either half of the panel. */
function anyModifier() {
  return state.specializedOn === true || state.allStarOn === true || state.draftOn === true
    || state.otherModsOn === true || state.charCards.length > 0;
}

/** The colourless pool, which AllStar draws from. The same for every player. */
function colorlessPool() {
  const cards = catalog.colorlessPool ?? [];
  return state.players === 1 ? cards.filter(c => !c.multiplayerOnly) : cards;
}

/**
 * The characters whose pools are actually added to this slot's card rewards.
 *
 * Mirrors CharacterCardsModifier.AddedFor: a ticked character the player is already playing adds
 * nothing, because the game unions pool instances and theirs is already in the list.
 */
function addedPoolsFor(slot) {
  if (state.charCards.length === 0) return [];
  const own = state.characters[slot];
  return charCardOrder().filter(c => state.charCards.includes(c) && c !== own);
}

/**
 * The game's own tickbox order, which is ModelDb.AllCharacters and NOT the order the catalog
 * lists characters in. It decides the order added pools concatenate, so the server is sent this
 * order and the picker shows it the same way.
 */
function charCardOrder() {
  const wanted = ['Ironclad', 'Silent', 'Regent', 'Necrobinder', 'Defect', 'Fool'];
  const known = (catalog.cardPools ?? []).map(p => p.character);
  return wanted.filter(c => known.includes(c));
}

/** The seven catalog rows behind the single switch, in the game's list order. */
function inertModifiers() {
  return (catalog.modifiers ?? []).filter(m => m.inert);
}

/**
 * Puts the single switch on the wire as the seven modifiers it stands for.
 *
 * Sending all seven rather than a sentinel keeps the server's modifier list literally true, so
 * every `Modifiers.Count > 0` test, the Neow refusal and the zero draw cost all fall out of code
 * that was already there. It is also the honest reading of the switch: the user is saying some of
 * these are on, and which ones cannot change the answer.
 */
/** The wanted draftable cards, one parameter each. The server derives the modifier. */
function appendDraft(q) {
  if (!state.draftOn) return;
  state.draft.forEach((cards, i) => {
    for (const slug of cards ?? []) q.append('draft', `${i + 1}:${slug}`);
  });
}

/** The wanted AllStar cards, one parameter each. The server derives the modifier from them. */
function appendAllStar(q) {
  if (!state.allStarOn) return;
  state.allStar.forEach((cards, i) => {
    for (const slug of cards ?? []) q.append('allstar', `${i + 1}:${slug}`);
  });
}

function appendOtherModifiers(q) {
  if (state.otherModsOn) for (const m of inertModifiers()) q.append('modifier', m.slug);

  // Its own parameter rather than ?modifier, because this one modifier is five tickboxes and
  // each carries a character. The server derives the modifier itself from a non-empty list.
  for (const c of charCardOrder()) if (state.charCards.includes(c)) q.append('charCards', c);
}

/** The catalog rows for the modifiers this lobby has ticked on, in the game's list order. */
function enabledModifiers() {
  return (catalog.modifiers ?? []).filter(m =>
    (state.specializedOn && m.slug === 'specialized')
    || (state.allStarOn && m.slug === 'all_star')
    || (state.draftOn && m.slug === 'draft')
    || (state.charCards.length > 0 && m.slug === 'character_cards')
    || (state.otherModsOn && m.inert));
}

/**
 * What those modifiers cost every player's card-reward stream before their first fight.
 *
 * Null would mean one of them has no countable cost, which the panel cannot currently produce
 * since only Specialized is offered; it is handled anyway so this does not become a silent zero
 * the day another one is.
 */
function modifierDraws() {
  const rows = enabledModifiers();
  return rows.some(m => m.neowDraws == null)
    ? null
    : rows.reduce((n, m) => n + m.neowDraws, 0);
}

/**
 * This slot's OWN character pool, before CharacterCards widens anything.
 *
 * The distinction matters for everything drawn at Neow. Those options go through
 * ForNonCombatWithUniformOdds or their own CardCreationOptions and never set the IsCardReward
 * flag, and the CharacterCards hook returns early without it, so the added pools reach the fight
 * rewards and nothing else.
 */
function cardPoolOwn(slot) {
  const c = state.characters[slot];
  const cards = (c && catalog.cardPools.find(p => p.character === c)?.cards) || [];
  return state.players === 1 ? cards.filter(card => !card.multiplayerOnly) : cards;
}

/** Cards Specialized could hand this slot: their whole own pool, since it ignores rarity. */
function specializedPoolFor(slot) {
  return cardPoolOwn(slot);
}

function renderModifiers() {
  const box = $('#specialized');
  hideTip();
  box.replaceChildren();

  mount('#specializedOn', [
    { label: 'Off', value: 'off' },
    { label: 'On', value: 'on' },
  ], state.specializedOn ? 'on' : 'off', v => {
    state.specializedOn = v === 'on';
    if (!state.specializedOn) state.specialized = [];
    renderModifiers();
    // Turning it on takes Neow away, and turning it off gives it back.
    renderNeow();
    syncNeowAvailability();
    // The card panel's "took at Neow" row becomes a statement rather than a choice, and the
    // rewards under it move by however many draws the modifier spends.
    renderCards();
  });

  state.specialized.length = state.players;

  if (state.specializedOn) {
    for (let i = 0; i < state.players; i++) {
      const pool = specializedPoolFor(i);
      const want = state.specialized[i] || (state.specialized[i] = { card: '' });
      // A character swap strands a card that belonged to the previous one.
      if (want.card && !pool.some(c => c.slug === want.card)) want.card = '';

      const row = el('div', 'row');
      row.appendChild(el('label', null, `P${i + 1} starts with 5x`));

      const field = el('button', 'relic-field card-field');
      field.type = 'button';
      field.disabled = pool.length === 0;

      const chosen = pool.find(c => c.slug === want.card);
      if (!chosen) {
        field.appendChild(anyIcon(28));
        field.appendChild(el('span', 'name', pool.length ? 'Any card' : 'Pick a character first'));
      } else {
        const chip = el('span', 'pick');
        chip.appendChild(iconFor(chosen.slug, chosen.name, 22, 'card'));
        chip.appendChild(el('span', null, chosen.name));
        field.appendChild(withTip(chip, chosen.slug, chosen.name, 'card'));
        const clear = el('span', 'clear', '×');
        clear.dataset.clear = '1';
        clear.title = 'Clear';
        field.appendChild(clear);
      }

      field.onclick = async e => {
        if (e.target.dataset.clear) { want.card = ''; renderModifiers(); return; }
        const picked = await openPicker(
          `P${i + 1}'s ${state.characters[i]} starts with five of…`,
          // Every rarity is equally likely here, unlike a card reward: Specialized takes the
          // Uniform branch, which skips the rarity roll and picks flat across the pool. So a
          // Rare is exactly as findable as a Common, and none of them is greyed out.
          ['Common', 'Uncommon', 'Rare'].map(r => ({
            title: r,
            items: pool.filter(c => c.rarity === r),
          })),
          'card');
        if (picked) { want.card = picked.slug; renderModifiers(); }
      };

      row.appendChild(field);
      box.appendChild(row);
    }
  }

  renderDraft();
  renderAllStar();
  renderCharCards();

  // The second half: one switch for the seven that change nothing here.
  mount('#otherModsOn', [
    { label: 'Off', value: 'off' },
    { label: 'On', value: 'on' },
  ], state.otherModsOn ? 'on' : 'off', v => {
    state.otherModsOn = v === 'on';
    renderModifiers();
    renderNeow();
    syncNeowAvailability();
    // These spend no draws, so the rewards do not move. The panel is redrawn anyway because its
    // "took at Neow" row is a statement rather than a choice once the run is Custom.
    renderCards();
  });

  const inert = inertModifiers();
  setHint('#otherModsHint', inert.length
    ? inert.map(m => m.name).join(', ')
      + '. None of these changes the RNG, so it makes no difference how many you have on: flick '
      + 'this on to tell the finder a modifier is selected. You can ignore it entirely if you '
      + 'already have one of the modifiers above on.'
    : '');

  // One text either way. It describes what a Custom run IS, which does not change with what
  // happens to be ticked, so switching the wording on the toggle would only make the panel
  // argue with itself. The support status goes last because it is the part that will date.
  setHint('#modifierHint',
    'Custom runs can be started with modifiers ticked on. Any modifier at all takes Neow’s offer '
    + 'away, so that panel switches off. The ones with their own controls are predicted in full; '
    + 'the rest are either harmless (the switch at the bottom) or not supported yet.');
}

/**
 * Draft: a toggle, then up to ten cards a player must be able to take.
 *
 * The cards come from the player's own pool, widened by any CharacterCards tickbox, because
 * Draft's rewards are ordinary card rewards. A tenth is the limit, since ten rewards means ten
 * cards come home.
 */
function renderDraft() {
  const box = $('#draft');
  box.replaceChildren();

  mount('#draftOn', [
    { label: 'Off', value: 'off' },
    { label: 'On', value: 'on' },
  ], state.draftOn ? 'on' : 'off', v => {
    state.draftOn = v === 'on';
    if (!state.draftOn) state.draft = [];
    renderModifiers();
    renderNeow();
    syncNeowAvailability();
    // Sixty draws off the stream the fight rewards share, so those move a long way.
    renderCards();
  });

  if (!state.draftOn) return;

  state.draft.length = state.players;

  for (let i = 0; i < state.players; i++) {
    const want = state.draft[i] || (state.draft[i] = []);
    const pool = cardPoolFor(i);

    // A character swap strands cards that belonged to the previous one.
    for (let at = want.length - 1; at >= 0; at--)
      if (!pool.some(c => c.slug === want[at])) want.splice(at, 1);

    box.appendChild(cardListField({
      label: `P${i + 1} can take`,
      chosen: want,
      pool,
      max: 10,
      title: `P${i + 1} can take from their draft…`,
      // Draft rolls rarity with the base odds and no pity offset, so a Rare is reachable in any
      // of the ten rewards, unlike a fight reward. Nothing is greyed out.
      rarities: ['Common', 'Uncommon', 'Rare'],
      hint: 'Click up to ten cards. Each has to turn up in a different one of the ten rewards, '
        + 'since you take one card from each, so the order you pick in does not matter. Close '
        + 'this when you have the ones you want.',
      onChange: cards => { state.draft[i] = cards; renderDraft(); },
    }));
  }

  setHint('#draftHint', state.players > 0
    ? 'One card is taken from each of the ten rewards, so cards asked for here have to turn up '
      + 'in different rewards. Asking for the same card twice asks to take it twice, which needs '
      + 'it offered in two of the ten.'
    : '');
}

/**
 * All Star: a toggle, then up to five wanted cards a player.
 *
 * Unlike Specialized this is a LIST per player, because AllStar hands out five cards and the
 * player keeps all of them. A sixth ask can never be met, so the Add button disappears at five
 * rather than letting a search be built that no seed answers.
 */
function renderAllStar() {
  const box = $('#allStar');
  box.replaceChildren();

  mount('#allStarOn', [
    { label: 'Off', value: 'off' },
    { label: 'On', value: 'on' },
  ], state.allStarOn ? 'on' : 'off', v => {
    state.allStarOn = v === 'on';
    if (!state.allStarOn) state.allStar = [];
    renderModifiers();
    renderNeow();
    syncNeowAvailability();
    // Five draws off the same stream the fight rewards use, so the rewards below move.
    renderCards();
  });

  if (!state.allStarOn) return;

  state.allStar.length = state.players;
  const pool = colorlessPool();

  for (let i = 0; i < state.players; i++) {
    const want = state.allStar[i] || (state.allStar[i] = []);
    box.appendChild(cardListField({
      label: `P${i + 1} is given`,
      chosen: want,
      pool,
      max: 5,
      title: `P${i + 1} is given, among their five…`,
      // No Commons exist in the colourless pool, and a uniform pick means a Rare is no harder
      // to find than an Uncommon, so nothing is greyed out.
      rarities: ['Uncommon', 'Rare'],
      hint: 'Click up to five cards. They are the five this player is handed, so the order you '
        + 'pick in does not matter. Close this when you have the ones you want.',
      onChange: cards => { state.allStar[i] = cards; renderAllStar(); },
    }));
  }
}

/**
 * A row that holds several wanted cards behind one multi-select picker.
 *
 * Shared by Draft and All Star, which are the two places a criterion is a SET of cards rather
 * than one. Both used to be a chip list with an Add button that reopened a single-pick dialog
 * per card, which made naming four cards four round trips through the same grid.
 *
 * The picker's fight strip stays hidden because no `skippable` is passed: neither of these has
 * anything to do with fights, and the numbered badges here only count the picks.
 */
/**
 * How many cards a summary field names before it gives up and says "…". Two fits the criteria
 * column at its narrowest without the row stretching, and the picker is one click away.
 */
const FieldChips = 2;

function cardListField({ label, chosen, pool, max, title, rarities, hint, onChange }) {
  const row = el('div', 'row');
  row.appendChild(el('label', null, label));

  const field = el('button', 'relic-field card-field');
  field.type = 'button';
  field.disabled = pool.length === 0;

  if (chosen.length === 0) {
    field.appendChild(anyIcon(28));
    field.appendChild(el('span', 'name', pool.length ? 'Any cards' : 'Pick a character first'));
  } else {
    // Repeats are collapsed to one chip with a count. Two identical chips side by side in a
    // narrow column reads as a rendering fault rather than as "this card twice", which is what
    // it means: drawn twice by All Star, or takeable from two different Draft rewards.
    const counts = new Map();
    for (const slug of chosen) counts.set(slug, (counts.get(slug) ?? 0) + 1);

    // Only the first few, then an ellipsis. These fields can hold five or ten cards and the
    // criteria column is narrow, so showing them all either pushes the panel out past its
    // edge or grows the row downwards; neither is worth it for a summary you can open in
    // full with one click. The ellipsis carries the rest in its tooltip.
    const shown = [...counts].slice(0, FieldChips);
    const rest = [...counts].slice(FieldChips);

    const picks = el('span', 'picks is-tight');
    for (const [slug, n] of shown) {
      const name = pool.find(c => c.slug === slug)?.name ?? slug;
      const chip = el('span', 'pick');
      chip.appendChild(iconFor(slug, name, 22, 'card'));
      chip.appendChild(el('span', null, name));
      if (n > 1) chip.appendChild(el('span', 'fight-badge', `×${n}`));
      picks.appendChild(withTip(chip, slug, name, 'card'));
    }
    if (rest.length) {
      const more = el('span', 'pick is-more', '…');
      more.title = rest
        .map(([slug, n]) => (pool.find(c => c.slug === slug)?.name ?? slug) + (n > 1 ? ` x${n}` : ''))
        .join(', ');
      picks.appendChild(more);
    }
    field.appendChild(picks);

    const clear = el('span', 'clear', '×');
    clear.dataset.clear = '1';
    clear.title = 'Clear';
    field.appendChild(clear);
  }

  field.onclick = async e => {
    if (e.target.dataset.clear) { onChange([]); return; }
    const picked = await openPicker(
      title,
      rarities.map(r => ({ title: r, items: pool.filter(c => c.rarity === r) })),
      'card',
      { max, initial: chosen, itemFor: slug => pool.find(c => c.slug === slug), hint });
    if (picked) onChange(picked);
  };

  row.appendChild(field);
  return row;
}

/**
 * The five CharacterCards tickboxes, in the game's own order.
 *
 * One toggle each rather than a single switch, unlike the seven inert ones, because these are
 * not interchangeable: each adds a different pool, and whether a given tickbox does anything at
 * all depends on who the player is.
 */
function renderCharCards() {
  const box = $('#charCards');
  box.replaceChildren();

  for (const name of charCardOrder()) {
    const on = state.charCards.includes(name);
    const b = el('button', null, name);
    b.type = 'button';
    b.setAttribute('aria-pressed', String(on));
    b.onclick = () => {
      state.charCards = on
        ? state.charCards.filter(c => c !== name)
        : state.charCards.concat(name);
      renderModifiers();
      // Turning one on takes Neow away, and the card pickers below grow by a whole pool.
      renderNeow();
      syncNeowAvailability();
      renderCards();
    };
    box.appendChild(b);
  }

  if (state.charCards.length === 0) {
    setHint('#charCardsHint', '');
    return;
  }

  // Said per player, because the same tickbox does different things to different slots. A
  // player already playing a ticked character is the case that surprises people.
  const lines = [];
  for (let i = 0; i < state.players; i++) {
    const added = addedPoolsFor(i);
    lines.push(`P${i + 1} (${state.characters[i] || 'no character'}): `
      + (added.length === 0 ? 'own cards only' : `own cards plus ${added.join(', ')}`));
  }
  setHint('#charCardsHint',
    'Each one adds that character’s whole pool to every fight card reward, so the pickers '
    + 'above offer those cards too. Ticking a character somebody is already playing adds nothing '
    + 'for them, since they already draw from it. ' + lines.join('. ') + '.');
}

/**
 * Neow and a Custom run are mutually exclusive, so this greys the whole panel rather than
 * letting a search be built that no seed could ever answer.
 */
function syncNeowAvailability() {
  const custom = anyModifier();
  const panel = $('#neow').closest('fieldset');

  // Turning a modifier on CLEARS whatever was in this panel, rather than leaving rows that the
  // search would then refuse. The server rejects the pair outright, so a left-behind Neow row
  // turned a modifier tick into a red error bar on the next search, with the offending control
  // greyed out and so not obviously the cause. Dropping the rows is the graceful half of the
  // same rule: the panel is already dimmed and the hint already says why.
  let cleared = false;
  if (custom) {
    if (state.neow.length) { state.neow = []; cleared = true; }
    if (state.neowPicks.some(Boolean)) {
      state.neowPicks = [];
      state.neowPickSet = [];
      cleared = true;
    }
  }
  if (cleared) renderNeow();

  panel.classList.toggle('disabled', custom);
  $('#addNeow').disabled = custom;
  for (const c of $('#neow').querySelectorAll('button, input')) c.disabled = custom;

  setHint('#neowHint', custom
    ? (cleared
        ? 'A Custom run has no Neow offer, so what was here has been cleared. The game replaces '
          + 'the three options with one forced option per modifier.'
        : 'A Custom run has no Neow offer. The game replaces its three options with one forced '
          + 'option per modifier, so there is nothing here to search for.')
    : '');
}

// ---- Act maps ------------------------------------------------------------------------------
//
// Drawn from the same generator the CLI verifies against a real run save, so what is on screen is
// the map the game will build, laid out with the coordinates the game itself would have saved.
//
// The results are hidden rather than thrown away, which is what makes Back to Results instant and
// is the reason this is not a dialog: three acts side by side want the whole width.

// Node art the game ships is a WHITE SILHOUETTE with an alpha channel, not coloured artwork —
// every visible pixel is (255,255,255) and the game tints it at runtime. So the ancients and
// bosses are painted here the same way the Ancient picker already paints them: the image becomes
// a mask and the colour is ours. Drawing them as-is gives flat white blobs.
//
// The six room types have no file of their own at any size. They live inside a sprite atlas the
// game addresses by region, so there is nothing to pull out, and these are drawn to match the
// game's colour language instead: grey fights, purple elites, a campfire, a yellow `?`.
// `sprite` is the game's own icon, cut from its map sprite sheet at request time and served
// from the player's install. `icon` is the drawn fallback for an install we cannot read.
// `color` is still used by both: it tints the ancient and boss silhouettes, which genuinely are
// white masks, and it colours the fallback tokens.
const MAP_NODES = {
  // `icon` matters for these two as well: three bosses are Spine-animated and ship no still
  // image, so without a token of their own they fell through to the generic `?` and read as
  // unknown rooms. The crowned mask is the elite's, deliberately — a boss is what it escalates
  // into, and it is unmistakable next to one at this size.
  ancient:   { color: '#5cc9bf', label: 'Ancient', icon: 'ancient' },
  boss:      { color: '#b07ce8', label: 'Boss',    icon: 'elite' },
  monster:   { color: '#a39a90', label: 'Monster',   icon: 'monster',  sprite: 'map_monster' },
  elite:     { color: '#a870d8', label: 'Elite',     icon: 'elite',    sprite: 'map_elite' },
  unknown:   { color: '#e3c14f', label: 'Unknown',   icon: 'unknown',  sprite: 'map_unknown' },
  shop:      { color: '#5fb87a', label: 'Shop',      icon: 'shop',     sprite: 'map_shop' },
  rest_site: { color: '#e08a46', label: 'Rest site', icon: 'rest',     sprite: 'map_rest' },
  treasure:  { color: '#c9993c', label: 'Treasure',  icon: 'treasure', sprite: 'map_chest' },
};

/** Icon names the current install can serve, from /api/map. Empty means draw our own. */
let mapSprites = new Set();

/**
 * Scroll position at the moment the map view took over, so Back to Results can put it back.
 *
 * Read off `main.results` rather than the window: the results column is its own scroll container,
 * so window.scrollY is always 0 here and saving it restores nothing.
 */
let resultsScrollY = 0;

const MAP_BACKDROP = 'map_node_background';

// Drawn in a 24x24 box and scaled onto the node. Paths rather than unicode so they render the
// same everywhere and can carry the game's shapes rather than whatever a font happens to have.
const MAP_ICONS = {
  // A horned mask: the shape a normal fight uses in game.
  monster: [
    'M5.5 8.5 L3.5 3.8 L9 6.4 Z',
    'M18.5 8.5 L20.5 3.8 L15 6.4 Z',
    'M12 6.2 C16.4 6.2 19.4 9 19.4 12.8 C19.4 16.9 16.2 20 12 20 C7.8 20 4.6 16.9 4.6 12.8 C4.6 9 7.6 6.2 12 6.2 Z',
  ],
  // The same mask, crowned, which is how elites read against normal fights.
  elite: [
    'M4.6 7.6 L3 2.6 L8 5.6 L12 1.8 L16 5.6 L21 2.6 L19.4 7.6 Z',
    'M12 7 C16.4 7 19.4 9.7 19.4 13.4 C19.4 17.4 16.2 20.4 12 20.4 C7.8 20.4 4.6 17.4 4.6 13.4 C4.6 9.7 7.6 7 12 7 Z',
  ],
  rest: [
    'M12 2.6 C14.6 7 17 8.6 17 12.6 A5 5 0 0 1 7 12.6 C7 9.6 8.6 8.8 9.6 7.4 C10.2 9.2 11 9.6 11.6 9 C12.4 8.2 12.2 5.6 12 2.6 Z',
    'M3.6 19.4 L20.4 16.6',
    'M3.6 16.6 L20.4 19.4',
  ],
  // A four-pointed star, for an Ancient whose own art is missing.
  ancient: [
    'M12 1.6 C13.2 7.4 16.6 10.8 22.4 12 C16.6 13.2 13.2 16.6 12 22.4 C10.8 16.6 7.4 13.2 1.6 12 C7.4 10.8 10.8 7.4 12 1.6 Z',
  ],
  shop: [
    'M3.4 8.6 L5.8 4.2 H18.2 L20.6 8.6 Z',
    'M5 8.6 V20 H19 V8.6',
    'M9.8 20 V13.6 H14.2 V20',
  ],
  treasure: [
    'M3.6 9.4 C3.6 6.4 7.4 4.4 12 4.4 C16.6 4.4 20.4 6.4 20.4 9.4 V19.4 H3.6 Z',
    'M3.6 11.6 H20.4',
    'M10.6 11.6 H13.4 V15 H10.6 Z',
  ],
};

const MAP_COL_GAP = 40;
const MAP_ROW_GAP = 38;
const MAP_PAD = 22;
const MAP_RADIUS = 13;

function svgEl(tag, attrs) {
  const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [k, v] of Object.entries(attrs || {})) node.setAttribute(k, v);
  return node;
}

/**
 * The query parameters that describe the LOBBY rather than the criteria: what a seed is
 * generated for, as opposed to what it was filtered on.
 */
const LOBBY_PARAMS = ['branch', 'players', 'characters', 'ascension', 'epochs', 'unlocks'];

/** Adds the branch to a request, so the server predicts the game the page is set to. */
function withBranch(q) {
  if (state.branch) q.set('branch', state.branch);
  return q;
}

/**
 * The lobby a set of results was produced for, taken from the query that produced them.
 *
 * A result card keeps this so that anything it opens later describes the same run the card
 * does, whatever the panel has been changed to since. The map is where that bites: ascension 1
 * takes a map from 5 elites to 8, which re-deals room types across the whole act, so a seed
 * found at A10 and mapped at A0 shows the right paths with the wrong rooms on them.
 */
function lobbyOf(queryText) {
  const from = new URLSearchParams(queryText);
  const q = new URLSearchParams();
  for (const k of LOBBY_PARAMS) for (const v of from.getAll(k)) q.append(k, v);
  return q;
}

/** The lobby as the panel currently describes it, for a map opened with no result behind it. */
function currentLobby() {
  const q = withBranch(new URLSearchParams({ players: state.players }));
  if (charactersReady()) q.set('characters', state.characters.join(','));
  if (state.ascension > 0) q.set('ascension', state.ascension);
  // Act SELECTION depends on unlock state, so the lobby has to come along or a partly unlocked
  // party would be shown maps for acts it will never see.
  state.epochs.forEach((e, i) => { if (e) q.append('epochs', `${i + 1}:${e.code}`); });
  return q;
}

async function openMapView(seed, lobby = null) {
  const q = new URLSearchParams(lobby ?? currentLobby());
  q.set('seed', seed);

  // The status bar is holding the search summary — how many seeds were scanned, on what engine.
  // setBusy empties it, and this is a side trip rather than a new search, so put it back after.
  const bar = $('#status');
  const summary = [...bar.childNodes];
  const restoreSummary = () => bar.replaceChildren(...summary);

  setBusy(true, 'Building maps…');
  let body;
  try {
    const res = await fetch('/api/map?' + q);
    body = await res.json();
    if (!res.ok) throw new Error(body.error || 'Could not build the maps.');
  } catch (err) {
    setBusy(false, '');
    restoreSummary();
    // Surfaced where every other failure on this page is, rather than in a dialog: the results
    // are still on screen and still correct, so this is a failed side trip, not a broken search.
    $('#out').prepend(el('div', 'err', err.message));
    return;
  }
  setBusy(false, '');
  restoreSummary();

  mapSprites = new Set(body.icons || []);
  $('#mapSeed').textContent = body.seed;

  const cols = $('#mapCols');
  cols.replaceChildren();
  for (const act of body.acts) cols.appendChild(renderActMap(act));

  renderMapLegend();

  // Where the results were, so Back to Results returns you to the card you opened rather than
  // to the top of a list you had scrolled a long way down.
  const pane = $('.results');
  resultsScrollY = pane.scrollTop;

  $('#out').hidden = true;
  $('.top-bar').hidden = true;
  $('#mapView').hidden = false;
  pane.scrollTo({ top: 0, behavior: 'smooth' });
}

function closeMapView() {
  $('#mapView').hidden = true;
  $('#out').hidden = false;
  $('.top-bar').hidden = false;

  // Restored after the results are visible again, since a hidden pane has no height to scroll
  // into. Instant rather than smooth: this is a return to a known place, and animating it just
  // makes the list appear to lurch.
  $('.results').scrollTo({ top: resultsScrollY, behavior: 'instant' });
}

function renderMapLegend() {
  const legend = $('#mapLegend');
  legend.replaceChildren();

  for (const [type, def] of Object.entries(MAP_NODES)) {
    // Ancients and bosses are named in each column's own captions and are unmistakable on the
    // map, so they earn no legend row. Skipped BY TYPE rather than by whether they have a token,
    // since they do have one now: it is what an artless boss falls back to.
    if (type === 'ancient' || type === 'boss') continue;

    const item = el('span');

    // Drawn with the same builder the map uses, so the key cannot drift from the nodes. The two
    // that carry real art get a plain dot: their shape is whichever ancient or boss turned up.
    const swatch = svgEl('svg', { viewBox: '0 0 20 20', width: 15, height: 15 });
    if (def.sprite && mapSprites.has(def.sprite)) {
      swatch.appendChild(svgEl('image', {
        href: `/api/asset/mapicon/${def.sprite}`,
        x: 1, y: 1, width: 18, height: 18, preserveAspectRatio: 'xMidYMid meet',
      }));
    } else if (def.icon) {
      swatch.appendChild(mapIconFor({ ...def }, 10, 10));
    } else {
      swatch.appendChild(svgEl('circle', {
        cx: 10, cy: 10, r: 6, fill: def.color + '40', stroke: def.color, 'stroke-width': 1.5,
      }));
    }

    item.appendChild(swatch);
    item.appendChild(document.createTextNode(def.label));
    legend.appendChild(item);
  }
}

/**
  * The room-type token, drawn from a 24x24 path set and scaled onto the node.
  *
  * Named apart from the page's own iconFor, which serves relic and Ancient art: function
  * declarations share one scope here, so a second iconFor would silently replace it everywhere.
  */
function mapIconFor(def, x, y) {
  // `?` stays type rather than a path: it is a character, and drawing it as one keeps it crisp.
  if (def.icon === 'unknown' || !MAP_ICONS[def.icon]) {
    // Centring is set here rather than left to the stylesheet, because the legend reuses this
    // outside .map-node where those rules do not reach.
    const label = svgEl('text', {
      x, y, fill: def.color, 'text-anchor': 'middle', 'dominant-baseline': 'central',
      'font-size': 13, 'font-weight': 600,
    });
    label.textContent = '?';
    return label;
  }

  const size = MAP_RADIUS * 1.5;
  const g = svgEl('g', {
    transform: `translate(${x - size / 2} ${y - size / 2}) scale(${size / 24})`,
    fill: def.color, stroke: def.color,
    'stroke-width': 1.6, 'stroke-linejoin': 'round', 'stroke-linecap': 'round',
  });

  // Strokes carry the shape and a light fill gives it body, so the token reads at 20px without
  // becoming a solid dot.
  g.setAttribute('fill-opacity', '0.35');
  for (const d of MAP_ICONS[def.icon]) g.appendChild(svgEl('path', { d }));
  return g;
}

/** The node's own art from the player's install, or null to fall back to a drawn token. */
function nodeArt(act, node) {
  if (node === act.start) return act.ancientArt ? `/api/asset/ancient/${act.ancientArt}` : null;
  if (node === act.bossNode) return act.bossArt ? `/api/asset/boss/${act.bossArt}` : null;
  if (node === act.secondBossNode) return act.secondBossArt ? `/api/asset/boss/${act.secondBossArt}` : null;
  return null;
}

function renderActMap(act) {
  const box = el('div', 'map-col');
  box.appendChild(el('h3', '', `Act ${act.index}: ${act.act}`));

  // The boss is named here because the map shows only that a boss is at the end, and knowing
  // which one is usually why somebody is looking at this act at all.
  const boss = act.secondBoss ? `${act.boss} + ${act.secondBoss}` : act.boss;
  box.appendChild(el('p', 'map-boss', boss));

  // Every node the map can draw, including the two that live outside the grid.
  const nodes = act.nodes.slice();
  nodes.push(act.start, act.bossNode);
  if (act.secondBossNode) nodes.push(act.secondBossNode);

  const maxRow = nodes.reduce((m, n) => Math.max(m, n.row), 0);
  const width = (act.width - 1) * MAP_COL_GAP + MAP_PAD * 2;
  const height = maxRow * MAP_ROW_GAP + MAP_PAD * 2;

  // A fixed box height with `meet` scales each act to fit inside it and centres what is left
  // over. That is what keeps the three columns level despite act 1 being two rows taller, and
  // what lets a whole act be read without scrolling.
  const svg = svgEl('svg', {
    viewBox: `0 0 ${width} ${height}`,
    preserveAspectRatio: 'xMidYMid meet',
    role: 'img',
    'aria-label': `Act ${act.index} map`,
  });

  // Row 0 is the ancient and the highest row is the boss, but the game draws the boss at the
  // TOP and has you climb towards it, so rows are inverted on the way to the screen.
  const at = (col, row) => [MAP_PAD + col * MAP_COL_GAP, MAP_PAD + (maxRow - row) * MAP_ROW_GAP];

  // Edges first so the nodes sit on top of them.
  for (const node of nodes) {
    const [x1, y1] = at(node.col, node.row);
    for (const child of node.children) {
      const [col, row] = child.split(',').map(Number);
      const [x2, y2] = at(col, row);
      svg.appendChild(svgEl('line', { class: 'map-edge', x1, y1, x2, y2 }));
    }
  }

  for (const node of nodes) {
    const def = MAP_NODES[node.type] || { glyph: '●', color: '#888', label: node.type };
    const [x, y] = at(node.col, node.row);

    const g = svgEl('g', { class: 'map-node' });

    const title = svgEl('title');
    title.textContent = node === act.start ? `Ancient: ${act.ancient}`
      : node === act.bossNode ? `Boss: ${act.boss}`
      : node === act.secondBossNode ? `Second boss: ${act.secondBoss}`
      : def.label;
    g.appendChild(title);

    // The ancient and the bosses are the two nodes the game ships as individual images, so they
    // are drawn with the player's own art. Everything else lives inside a sprite atlas the game
    // addresses by region, which is not something we can pull a single icon out of, so those keep
    // a drawn token. Art is only requested when the install was found to have it.
    const art = nodeArt(act, node);
    if (art) {
      // Drawn as it is. This is the run-history icon set, which is real colour art rather than
      // the white silhouettes the map folder holds, so there is nothing to tint.
      const size = MAP_RADIUS * 2.9;
      g.appendChild(svgEl('image', {
        href: art, x: x - size / 2, y: y - size / 2, width: size, height: size,
        preserveAspectRatio: 'xMidYMid meet',
      }));
    } else if (def.sprite && mapSprites.has(def.sprite)) {
      // The game's own icon, on the game's own disc. Both are cut from the map sprite sheet in
      // the player's install, so this is the art they see in game rather than an approximation.
      if (mapSprites.has(MAP_BACKDROP)) {
        const disc = MAP_RADIUS * 2.5;
        g.appendChild(svgEl('image', {
          href: `/api/asset/mapicon/${MAP_BACKDROP}`,
          x: x - disc / 2, y: y - disc / 2, width: disc, height: disc,
        }));
      }
      // Fitted by the LONGER edge so the tall campfire and the wide chest end up the same
      // visual weight rather than one filling the disc and the other rattling around in it.
      const box = MAP_RADIUS * 1.7;
      g.appendChild(svgEl('image', {
        href: `/api/asset/mapicon/${def.sprite}`,
        x: x - box / 2, y: y - box / 2, width: box, height: box,
        preserveAspectRatio: 'xMidYMid meet',
      }));
    } else {
      g.appendChild(svgEl('circle', {
        cx: x, cy: y, r: MAP_RADIUS, fill: def.color + '20', stroke: def.color,
      }));
      g.appendChild(mapIconFor(def, x, y));
    }

    svg.appendChild(g);
  }

  box.appendChild(svg);

  // The boss is named at the top because that is where it sits; the Ancient is named at the
  // bottom for the same reason. Both are worth saying outright: the node art is a silhouette,
  // and nobody should have to recognise an Ancient by its outline.
  box.appendChild(el('p', 'map-ancient', act.ancient));

  return box;
}

$('#mapBack').onclick = closeMapView;

$('#mapCopy').onclick = async () => {
  const btn = $('#mapCopy');
  try {
    await navigator.clipboard.writeText($('#mapSeed').textContent);
    btn.textContent = 'Copied';
  } catch {
    btn.textContent = 'Copy blocked';
  }
  setTimeout(() => { btn.textContent = 'Copy'; }, 1200);
};

// ---- Bug reports ---------------------------------------------------------------------------
//
// Nothing is sent from here. The report is assembled locally and handed to the user, who files
// it on GitHub or pastes it wherever they like. That keeps the whole feature free of servers,
// tokens and accounts, and it means the user sees every character of what they are sending
// before they send it.

// What the server knows about this install, fetched when the sheet opens rather than at boot:
// it is wanted once, and the accelerator it reports should be the one in use now.
let reportFacts = null;

// GitHub truncates a prefilled issue body somewhere past 8k of URL. Well short of that, the
// button stops being the right route and Copy is offered instead.
const REPORT_URL_LIMIT = 7000;

$('#reportBtn').onclick = async () => {
  $('#reportSeed').value = $('#reportSeed').value || $('#inspectSeed').value.trim();
  $('#reportSheet').showModal();
  renderReport();

  if (!reportFacts) {
    try {
      const res = await fetch('/api/report');
      reportFacts = res.ok ? await res.json() : null;
    } catch { reportFacts = null; }
    renderReport();
  }
};

$('#reportClose').onclick = () => $('#reportSheet').close();
$('#reportSheet').addEventListener('click', e => {
  if (e.target === $('#reportSheet')) $('#reportSheet').close();
});

$('#reportWhat').oninput = renderReport;
$('#reportSeed').oninput = renderReport;

/**
 * The report itself, as the text that will be filed.
 *
 * Written as plain labelled lines rather than a markdown table so it reads the same on a GitHub
 * issue and pasted into an email, which are the two places it goes.
 */
function reportBody() {
  const what = $('#reportWhat').value.trim();
  const seed = $('#reportSeed').value.trim().toUpperCase();
  const f = reportFacts;

  const lines = ['**What happened**', what || '(not described)', ''];

  if (seed) lines.push(`**Seed** \`${seed}\``);
  lines.push(lastQuery
    ? `**Last ${lastQuery.kind}** \`${lastQuery.text}\``
    : '**Last query** (nothing run yet this session)');

  const imported = state.epochs
    .map((e, i) => (e ? `P${i + 1} ${e.revealed}/${e.total}` : null))
    .filter(Boolean);
  if (imported.length) lines.push(`**Imported partners** ${imported.join(', ')}`);

  lines.push('');

  if (!f) {
    lines.push('**Diagnostics** could not be read from the local server.');
    return lines.join('\n');
  }

  lines.push(
    `**Tool** ${f.toolVersion}`,
    `**Game** ${f.gameVersion} (verified against ${f.verifiedVersion}, drift ${f.drift})`,
    `**Branch** predicting ${state.branch ?? 'the installed branch'}`
      + (catalog?.installedBranch ? `, Steam has ${catalog.installedBranch} installed` : ''),
    `**Mods** ${f.hasMods ? 'a mods folder is present' : 'none detected'}`,
    `**Engine** ${f.engine}${f.device && f.device !== '-' ? ` (${f.device})` : ''}`,
    `**Profile** ${f.profileFound
      ? `found, ${f.revealedEpochs}/${f.totalEpochs} epochs revealed`
      : 'no save found, assuming fully unlocked'}`,
    `**Platform** ${f.platform}`);

  if (f.driftWarning) lines.push('', '**Drift warning shown to the user**', f.driftWarning);

  return lines.join('\n');
}

/** A title that says something in an issue list, without asking for one. */
function reportTitle() {
  const what = $('#reportWhat').value.trim().split('\n')[0].trim();
  if (!what) return '[bug] Unexpected result';
  return '[bug] ' + (what.length > 70 ? what.slice(0, 67).trimEnd() + '…' : what);
}

function reportUrl() {
  const repo = reportFacts?.repository;
  if (!repo) return null;
  return `https://github.com/${repo}/issues/new`
    + `?labels=bug&title=${encodeURIComponent(reportTitle())}`
    + `&body=${encodeURIComponent(reportBody())}`;
}

function renderReport() {
  const body = reportBody();
  $('#reportPreview').textContent = reportFacts ? body : body + '\n\nGathering…';

  const url = reportUrl();
  const note = $('#reportNote');
  const github = $('#reportGithub');

  const tooLong = url !== null && url.length > REPORT_URL_LIMIT;
  github.disabled = url === null || tooLong;

  note.classList.toggle('is-warn', tooLong);
  note.textContent = url === null
    ? 'Waiting for the local server before a GitHub issue can be prepared.'
    : tooLong
      ? 'That description is too long to carry in a link. Use Copy report and paste it into a '
        + 'new issue, or shorten it.'
      : 'GitHub issues are public, and filing one needs a GitHub account. Copy report works '
        + 'without either.';
}

$('#reportGithub').onclick = () => {
  const url = reportUrl();
  if (url) window.open(url, '_blank', 'noopener,noreferrer');
};

$('#reportCopy').onclick = async () => {
  const btn = $('#reportCopy');
  try {
    await navigator.clipboard.writeText(reportBody());
    btn.textContent = 'Copied';
  } catch {
    btn.textContent = 'Copy blocked';
  }
  setTimeout(() => { btn.textContent = 'Copy report'; }, 1400);
};

// ---- Somebody else's unlock state --------------------------------------------------------

$('#epochBtn').onclick = () => { renderEpochSlots(); $('#epochSheet').showModal(); };
$('#epochClose').onclick = () => $('#epochSheet').close();
$('#epochSheet').addEventListener('click', e => {
  if (e.target === $('#epochSheet')) $('#epochSheet').close();
});

/**
 * The count on the Lobby button, so an import is visible without opening the sheet.
 *
 * Worth surfacing because this is the one setting on the page that changes every answer while
 * looking like nothing happened: an imported partner moves the bosses, and a badge is the only
 * thing separating "I set that" from "why is this seed different from yesterday".
 */
function renderEpochButton() {
  const n = state.epochs.filter(Boolean).length;
  const badge = $('#epochCount');
  badge.hidden = n === 0;
  badge.textContent = n;
}

/** One block per player, rebuilt whenever the sheet opens or an import lands. */
function renderEpochSlots() {
  const host = $('#epochSlots');
  host.replaceChildren();
  state.epochs.length = state.players;

  for (let i = 0; i < state.players; i++) host.appendChild(epochSlotRow(i));
  if (myProfile?.code) host.appendChild(epochOwnCode(myProfile.code));
  renderEpochButton();
}

/**
 * This account's own code, for sending the other way.
 *
 * Here rather than in the header because it is only wanted while thinking about somebody else's
 * lobby, and the header already says whether this profile is fully unlocked.
 */
function epochOwnCode(code) {
  const row = el('div', 'epoch-own');
  const btn = el('button', 'epoch-copy', code);
  btn.type = 'button';
  btn.title = 'Copy';
  btn.onclick = async () => {
    try {
      await navigator.clipboard.writeText(code);
      btn.textContent = 'Copied';
      setTimeout(() => { btn.textContent = code; }, 1200);
    } catch { /* clipboard refused, and the code is on screen to read anyway */ }
  };
  row.append(el('span', null, 'Your own code, to send to somebody else: '), btn);
  return row;
}

function epochSlotRow(slot) {
  const row = el('div', 'epoch-slot');
  const got = state.epochs[slot];

  const head = el('div', 'epoch-slot-head');
  head.append(
    el('b', null, `P${slot + 1}`),
    el('span', 'epoch-who', state.characters[slot] || ''));

  if (got) {
    const clear = el('button', 'epoch-clear', 'Clear');
    clear.type = 'button';
    clear.onclick = () => { state.epochs[slot] = null; renderEpochSlots(); };
    head.appendChild(clear);
  }
  row.appendChild(head);

  // The drop zone is also the status line. One thing to look at per player, whether or not
  // anything has been imported yet.
  const drop = el('button', 'epoch-drop');
  drop.type = 'button';
  if (got) {
    drop.classList.add('is-set');
    drop.appendChild(el('span', null, got.fullyUnlocked
      ? 'Imported: everything unlocked, so nothing here changes the prediction'
      : `Imported: ${got.revealed} of ${got.total} epochs revealed`));
    if (!got.fullyUnlocked)
      drop.appendChild(el('span', 'epoch-missing', 'Missing: ' + got.missing.join(', ')));
  } else {
    drop.appendChild(el('span', null,
      'Drop their progress.save here, or click to choose it'));
    drop.appendChild(el('span', 'epoch-missing', 'Assumed to match your own account'));
  }

  const file = el('input');
  file.type = 'file';
  file.hidden = true;
  file.onchange = () => { if (file.files[0]) importEpochFile(slot, file.files[0], drop); };

  drop.onclick = () => file.click();
  drop.ondragover = e => { e.preventDefault(); drop.classList.add('is-over'); };
  drop.ondragleave = () => drop.classList.remove('is-over');
  drop.ondrop = e => {
    e.preventDefault();
    drop.classList.remove('is-over');
    const f = e.dataTransfer.files[0];
    if (f) importEpochFile(slot, f, drop);
  };

  // Second route, for a friend who runs this tool themselves: their own profile line carries a
  // code, and pasting one is easier over chat than sending a file.
  const code = el('input', 'epoch-code');
  code.type = 'text';
  code.placeholder = 'or paste their unlock code';
  code.onkeydown = e => {
    if (e.key !== 'Enter') return;
    e.preventDefault();
    if (code.value.trim()) importEpochCode(slot, code.value.trim(), drop);
  };
  code.onblur = () => { if (code.value.trim()) importEpochCode(slot, code.value.trim(), drop); };

  row.append(drop, file, code);
  return row;
}

/** Reads a dropped progress.save. The bytes go to the local server and are not kept. */
async function importEpochFile(slot, file, drop) {
  await applyEpochImport(slot, drop, () =>
    fetch('/api/epochs/import', { method: 'POST', body: file }));
}

async function importEpochCode(slot, code, drop) {
  await applyEpochImport(slot, drop, () =>
    fetch('/api/epochs/decode?code=' + encodeURIComponent(code)));
}

/**
 * Shared tail of both routes: run the request, store what came back, redraw.
 *
 * The failure is reported into the drop zone rather than thrown away, because the two ways this
 * goes wrong are both things the user can fix, a wrong file and a code from another build, and
 * neither is obvious from a row that simply refuses to change.
 */
async function applyEpochImport(slot, drop, request) {
  drop.replaceChildren(el('span', null, 'Reading…'));
  try {
    const res = await request();
    const body = await res.json();
    if (!res.ok) {
      drop.replaceChildren(
        el('span', null, 'Drop their progress.save here, or click to choose it'),
        el('span', 'epoch-missing epoch-err', body.error || 'that file could not be read'));
      return;
    }
    state.epochs[slot] = body;
  } catch {
    drop.replaceChildren(
      el('span', null, 'Drop their progress.save here, or click to choose it'),
      el('span', 'epoch-missing epoch-err', 'could not reach the local server'));
    return;
  }
  renderEpochSlots();
}

/**
 * Asks the server to compare this copy with the newest GitHub release.
 *
 * On click only. Everything else this tool does is local, and a version check is a request to a
 * third party, so it happens when somebody asks for it and not on page load. The server caches
 * the answer, which is why pressing this repeatedly is cheap.
 */
$('#updateBtn').onclick = async () => {
  const btn = $('#updateBtn');
  const note = $('#updateNote');

  btn.disabled = true;
  btn.textContent = 'Checking…';
  note.hidden = true;

  let r;
  try {
    r = await (await fetch('/api/update')).json();
  } catch {
    // The server is the thing that failed here, not GitHub, so it gets its own wording: the
    // usual cause is the window being left open after the console it was launched from closed.
    r = { status: 'Unreachable', message: 'The seed finder is not responding. Restart it and try again.' };
  }

  btn.disabled = false;
  btn.textContent = 'Check again';

  note.hidden = false;
  note.className = 'update-note';
  note.replaceChildren();
  note.removeAttribute('title');

  const say = (text, cls) => { if (cls) note.classList.add(cls); note.append(text); };

  // Dismissable, because the answer is a one-time thing to read and the header is on screen for
  // the rest of the session. Appended after the text below, so it always sits at the end.
  const dismiss = () => {
    const x = el('button', 'update-dismiss', '×');
    x.type = 'button';
    x.title = 'Dismiss';
    x.setAttribute('aria-label', 'Dismiss update result');
    x.onclick = () => { note.hidden = true; btn.textContent = 'Check for updates'; };
    note.append(x);
  };

  if (r.status === 'Current') {
    say(`Up to date${r.latest ? ` (${r.latest})` : ''}`, 'ok');
  } else if (r.status === 'Outdated') {
    say(`${r.latest} is out · `, 'stale');
    const a = el('a', null, 'download');
    a.href = r.url;
    a.target = '_blank';
    a.rel = 'noopener noreferrer';
    note.append(a);
    // Only a version this one can be ordered against is worth a title; the rest is noise.
    note.title = `You are on ${r.current}. Released ${r.publishedOn ?? 'recently'}.`;
  } else if (r.status === 'Ahead') {
    say(`Newer than the latest release (${r.latest})`, 'ok');
  } else {
    say(r.message ?? 'Could not check.', 'bad');
  }

  dismiss();
};

// ---- Relic fields --------------------------------------------------------------------------

/**
 * Draws the current pick into a `.relic-field` button. Both Neow and every Ancient row use
 * this, so a relic looks and behaves the same wherever it is chosen.
 *
 * The hover listeners are bound once per button and read the pick through `_relic`, because
 * the contents are replaced on every change and re-adding them here would stack up a fresh
 * pair each time.
 */
function fillRelicField(field, relic, placeholder, kind = 'relic') {
  field._relic = relic;
  field._kind = kind;
  field.dataset.slug = relic ? relic.slug : '';

  field.replaceChildren();
  field.appendChild(relic ? iconFor(relic.slug, relic.name, 28, kind) : anyIcon(28));
  field.appendChild(el('span', 'name', relic ? relic.name : placeholder));
  const clear = el('span', 'clear', '×');
  clear.dataset.clear = '1';
  clear.title = 'Clear';
  field.appendChild(clear);

  if (!field._tipBound) {
    field._tipBound = true;
    field.addEventListener('mouseenter', () => {
      if (field._relic) showTip(field, field._relic.name, field._relic.slug, field._kind);
    });
    field.addEventListener('mouseleave', () => hideTip(field));
  }
  return field;
}

function newRelicField() {
  const b = el('button', 'relic-field');
  b.type = 'button';
  return b;
}

// ---- Criteria panel ------------------------------------------------------------------------

function renderCharacters() {
  const box = $('#characters');
  box.replaceChildren();
  for (let i = 0; i < state.players; i++) {
    const row = el('div', 'row');
    row.appendChild(el('label', null, `P${i + 1} plays`));
    row.appendChild(dropdown(
      [
        { label: 'Pick a character…', value: '' },
        ...catalog.characters.map(c => ({
          label: c.name,
          value: c.name,
          icon: () => iconFor(c.slug, c.name, 24, 'character'),
        })),
      ],
      state.characters[i] || '',
      v => { state.characters[i] = v; renderCharacters(); }));
    box.appendChild(row);
  }
  state.characters.length = state.players;
  // Card pools are per character, so this panel has to follow every character change. So does
  // the shop panel: a character contributes one relic to their own bag that nobody else can see.
  renderCards();
  renderShops();
  // Not for the characters — a chest draws from the shared bag, so who is playing changes
  // nothing — but for the player count, which sets how many relics one chest can be asked for.
  renderChests();
  // Specialized draws from the character's own pool, so a swap can strand the chosen card.
  renderModifiers();
  syncActAvailability();
  syncNeowAvailability();
}

function charactersReady() {
  return state.characters.length === state.players && state.characters.every(Boolean);
}

const NEED_CHARACTERS = 'Pick a character for every player to enable these.';

/**
 * Bosses, events and Ancients all come out of the same run generation, which needs one
 * character per player before it can run at all. So they enable and disable together.
 */
function syncActAvailability() {
  const ok = charactersReady();

  $('#addAncient').disabled = !ok;
  $('#addEvent').disabled = !ok;
  $('#addBoss').disabled = !ok;
  for (const box of ['#ancients', '#bosses', '#events'])
    // Dropdowns are <button>s, which is half the reason they are: one selector disables
    // every control in the panel, including them, with no special case.
    // A control locked for its own reason, like a solo slot rule, stays locked when the panel
    // as a whole is enabled.
    for (const s of $(box).querySelectorAll('button, input')) s.disabled = !ok || s.dataset.locked === '1';

  // How each of these works is behind the ? on its header now. The gate is not: "you cannot use
  // this yet" is about the state of the form, and hiding it would leave three dead panels with no
  // explanation for why they are dead.
  for (const sel of ['#ancientHint', '#bossHint', '#eventHint'])
    setHint(sel, ok ? '' : NEED_CHARACTERS);
}

// ---- First fight card reward -----------------------------------------------------------------
//
// One row per player, because a card pool belongs to a character rather than to the lobby: P1's
// Ironclad and P2's Silent are choosing from entirely different lists. That also makes the
// per-player Rewards stream visible in the shape of the panel, which is the thing that lets a
// co-op search ask for two different cards at once.

/** The card list for whoever is in this slot, or an empty list until they pick a character. */
function cardPoolFor(slot) {
  const c = state.characters[slot];
  const cards = (c && catalog.cardPools.find(p => p.character === c)?.cards) || [];
  // A solo run strips the five multiplayer-only cards per character, so none of them can be asked
  // for, and none can turn up in a reward or as a Specialized pick.
  const own = state.players === 1 ? cards.filter(card => !card.multiplayerOnly) : cards;

  // Specialized is deliberately NOT widened by this: its CardCreationOptions never set the
  // IsCardReward flag the CharacterCards hook requires, so it always draws from the player's own
  // pool. Only rewards are widened, which is what specializedPoolFor exists to keep separate.
  const added = addedPoolsFor(slot);
  if (added.length === 0) return own;

  return own.concat(...added.map(name => {
    const extra = catalog.cardPools.find(p => p.character === name)?.cards || [];
    return state.players === 1 ? extra.filter(card => !card.multiplayerOnly) : extra;
  }));
}

/**
 * The Neow option a criterion has already committed this player to, or null.
 *
 * Naming the cards a relic gives says that player TOOK it, so the pick is settled and the
 * control below shows it rather than offering a second, contradictable answer. Only a row that
 * PINS the slot can do this: "for any player" does not say whose stream moved.
 */
function pinnedPick(slot) {
  // A capsule or Neow's Bones row that names what it hands over settles the pick the same way.
  // Bones costs a different amount on every seed, which the server works out per result.
  const row = state.neow.find(n =>
    n.relic
    && ((n.cards?.length ?? 0) > 0
        || ((n.relics?.length ?? 0) > 0 && neowRelicPayload(n.relic))
        || (n.curse && neowRelicPayload(n.relic)?.kind === 'bones'))
    && (n.require === 'all' || n.require === `p${slot + 1}`));
  return row ? row.relic : null;
}

/**
 * What a Neow requirement SUGGESTS this player took, as opposed to what it settles.
 *
 * A requirement naming a card-drawing relic for a named player is not proof they take it, since
 * Neow offers three options and being offered one obliges nothing. But someone who went to the
 * trouble of searching for a scroll almost certainly means to take it, and forgetting to say so
 * is invisible: fights 1 to 3 are simply read from the wrong place in the stream with nothing on
 * screen looking wrong. So it is filled in and left editable, which is the difference between
 * this and `pinnedPick`.
 *
 * Only rows that name a player, for the same reason the server derives nothing from an "any
 * player" row: it does not say WHOSE stream moves. Only relics that actually draw, Neow's Bones
 * included (its draw count is negative, meaning it depends on the seed).
 */
function impliedPick(slot) {
  const row = state.neow.find(n =>
    n.relic
    && (n.require === 'all' || n.require === `p${slot + 1}`)
    && (neowCardRelic(n.relic)?.draws ?? 0) !== 0);
  return row ? row.relic : null;
}

/**
 * How many draws a player's assumed Neow pick costs their card stream, for the hint. The
 * Defect pays two more for Scroll Boxes, which is a real difference rather than a rounding.
 */
function pickDraws(slot, slug) {
  const relic = neowCardRelic(slug);
  if (!relic) return 0;
  return state.characters[slot] === 'Defect' ? relic.defectDraws : relic.draws;
}

/**
 * The fights that can offer a Rare at the chosen ascension: 2 and 3 below A7, only 3 from A7.
 * Sent by the server from the same pity arithmetic the search validates against, so the page
 * never keeps its own copy of the rule. The fallback is the A0 answer, for a catalog that
 * predates the field.
 */
function rareFights() {
  return catalog.rareFights?.[state.ascension] ?? [2, 3];
}

/** Whether a card can be the pick at 0-based position `at`, which is the fight it names. */
function cardAllowedAt(card, at) {
  return card?.rarity !== 'Rare' || rareFights().includes(at + 1);
}

/**
 * A player's picks with any that cannot land where they sit turned into skips. Position is the
 * fight, so emptying one keeps every other pick in the fight it was chosen for, where dropping it
 * would renumber them, and could strand a rare that was legal where it was.
 */
function legalCardPicks(picks, pool) {
  return trimSkips(picks.map((slug, at) =>
    slug && !cardAllowedAt(pool.find(c => c.slug === slug), at) ? null : slug));
}

/**
 * Picks with the trailing skips removed. A skip only means something with a pick after it, and
 * a list that is nothing but skips is no picks at all.
 */
function trimSkips(picks) {
  const out = [...picks];
  while (out.length && !out[out.length - 1]) out.pop();
  return out;
}

/** The picker's heading for rares, saying where they can go at this ascension. */
function rareGroupTitle() {
  const fights = rareFights();
  if (!fights.length) return 'Rare (none can land at this ascension)';
  if (fights.length === 1) return `Rare (fight ${fights[0]} only at this ascension)`;
  return `Rare (never on fight 1)`;
}

function renderCards() {
  const box = $('#cards');
  hideTip();
  box.replaceChildren();

  state.cards.length = state.players;

  state.neowPicks.length = state.players;
  state.neowPickSet.length = state.players;

  for (let i = 0; i < state.players; i++) {
    const pool = cardPoolFor(i);
    const want = state.cards[i] || (state.cards[i] = { picks: [] });

    // What that player took at Neow, which decides where their stream starts. Ten of Neow's
    // options draw off it before the first fight ever rolls; everything else is free.
    const pinned = pinnedPick(i);
    if (pinned) {
      state.neowPicks[i] = pinned;
    } else if (!state.neowPickSet[i]) {
      // Untouched, so this slot is a pure function of the Neow requirements: filled when one
      // names this player and a card-drawing relic, and cleared again when that row is deleted
      // or aimed elsewhere. A stored value would linger after its reason had gone.
      state.neowPicks[i] = impliedPick(i) ?? '';
    }

    const pickRow = el('div', 'row');
    pickRow.appendChild(el('label', null, `P${i + 1} took at Neow`));

    // A Custom run leaves nothing to have taken: the modifier's option is forced on every player
    // and there is no relic offer to choose from instead. It still costs this stream draws, which
    // is exactly what this row exists to say, so it states the modifier rather than going blank.
    // state.neowPicks stays empty so no contradictory ?pick= reaches the server, which refuses
    // a pick and a modifier together.
    const forcedByModifier = anyModifier() ? enabledModifiers() : null;
    if (forcedByModifier) state.neowPicks[i] = '';

    const options = forcedByModifier
      ? [{ label: `${forcedByModifier.map(m => m.name).join(' + ')} (${modifierDraws()} `
                + `draw${modifierDraws() === 1 ? '' : 's'})`, value: '' }]
      : [
          { label: 'Nothing that shifts rewards', value: '' },
          ...(catalog.neowCardRelics ?? [])
            .filter(r => r.draws !== 0 && allowedHere(r))
            .map(r => ({
              // Neow's Bones has no single number: its shuffle, plus whatever the two relics
              // it deals draw. Each result is read with that seed's own count.
              label: pickDraws(i, r.slug) < 0
                ? `${r.name} (draws depend on the seed)`
                : `${r.name} (${pickDraws(i, r.slug)} draw${pickDraws(i, r.slug) === 1 ? '' : 's'})`,
              value: r.slug,
            })),
        ];
    if (!options.some(o => o.value === (state.neowPicks[i] || ''))) state.neowPicks[i] = '';

    const picker = dropdown(options, state.neowPicks[i] || '', v => {
      state.neowPicks[i] = v;
      // From here on this slot is yours, and nothing derived writes over it again.
      state.neowPickSet[i] = true;
      renderCards();
    });
    // Settled by a criterion above, so it is shown rather than offered: changing it here would
    // let the search look for one thing and the results be read as another.
    if (forcedByModifier) {
      picker.disabled = true;
      picker.title = 'Forced by the Modifiers panel. A Custom run replaces Neow’s options '
                   + 'with one per modifier, so there is nothing to choose. The rewards below '
                   + 'are already read from after it.';
    } else if (pinned) {
      // Genuinely settled: you cannot be handed the cards a relic gives without taking it, so
      // there is no state where this and the requirement above could honestly disagree.
      picker.disabled = true;
      picker.title = 'Set by the Neow requirement that names the cards this relic gives.';
    } else if (!state.neowPickSet[i] && state.neowPicks[i]) {
      picker.title = 'Filled in from your Neow requirement. Change it if you plan to take '
                   + 'something else from that offer.';
    }
    pickRow.appendChild(picker);
    box.appendChild(pickRow);
    // Changing character strands whatever was picked for the old one.
    want.picks = trimSkips((want.picks ?? []).map(slug =>
      slug && !pool.some(c => c.slug === slug) ? null : slug));
    // So does changing the ascension: from A7 a rare can only sit in fight 3, so a rare picked
    // for fight 2 has nowhere left to land.
    want.picks = legalCardPicks(want.picks, pool);

    const row = el('div', 'row');
    row.appendChild(el('label', null, `P${i + 1} is offered`));

    // A slot with no character has no pool to choose from, and saying so beats an empty
    // control that just refuses to open.
    const field = el('button', 'relic-field card-field');
    field.type = 'button';
    field.disabled = pool.length === 0;

    if (!want.picks.length) {
      field.appendChild(anyIcon(28));
      field.appendChild(el('span', 'name', pool.length ? 'Any card' : 'Pick a character first'));
    } else {
      // One chip per pick, each carrying the fight it stands for. The badge is the whole point
      // of the multi-select: it replaces what used to be a per-fight dropdown on every row.
      const list = el('span', 'picks');
      want.picks.forEach((slug, k) => {
        // A skipped fight has no chip; the badges on the others say which fights they are.
        if (!slug) return;
        const card = pool.find(c => c.slug === slug);
        const chip = el('span', 'pick');
        chip.appendChild(el('span', 'fight-badge', String(k + 1)));
        chip.appendChild(iconFor(slug, card?.name ?? slug, 22, 'card'));
        chip.appendChild(el('span', null, card?.name ?? slug));
        list.appendChild(withTip(chip, slug, card?.name ?? slug, 'card'));
      });
      field.appendChild(list);
      const clear = el('span', 'clear', '×');
      clear.dataset.clear = '1';
      clear.title = 'Clear';
      field.appendChild(clear);
    }

    field.onclick = async e => {
      if (e.target.dataset.clear) { want.picks = []; renderCards(); return; }
      const picked = await openPicker(
        `P${i + 1}'s ${state.characters[i]} is offered…`,
        // Grouped by rarity because that is what decides how likely the search is to land:
        // roughly two thirds of draws are Common, so an Uncommon takes noticeably longer.
        // Rares are listed rather than hidden even where they cannot land, since a greyed tile
        // says "not here" where a missing one just looks like a gap in the pool.
        ['Common', 'Uncommon', 'Rare'].map(r => ({
          title: r === 'Rare' ? rareGroupTitle() : r,
          items: pool.filter(c => c.rarity === r),
        })),
        'card',
        {
          max: MAX_FIGHT,
          initial: want.picks,
          itemFor: slug => pool.find(c => c.slug === slug),
          disableAt: (c, at) => !cardAllowedAt(c, at),
          skippable: true,
        });
      if (picked) { want.picks = picked; renderCards(); }
    };
    row.appendChild(field);

    box.appendChild(row);
  }

  // Unlike the act panels this needs only the one player's character, so it comes alive a row
  // at a time rather than all at once.
  // Only meaningful when a player has picked more than one card: with a single pick there is
  // only one assignment, so the control would claim to change something it cannot.
  const anyMultiPick = state.cards.some(c => (c?.picks ?? []).filter(Boolean).length > 1);
  $('#cardOrderRow').hidden = !anyMultiPick;
  if (!anyMultiPick) state.cardOrder = 'exact';
  mount('#cardOrder', [
    { label: 'Exact order', value: 'exact' },
    { label: 'Any order', value: 'any' },
  ], state.cardOrder ?? 'exact', v => { state.cardOrder = v; renderCards(); });

  setHint('#cardHint', state.characters.some(Boolean)
    ? '' : 'Pick a character to choose from their card pool.');
}

// ---- Shop relics ---------------------------------------------------------------------------
//
// A merchant stocks three relics. Only the third is predicted: its rarity is hardcoded to Shop
// rather than rolled, and filling it draws no RNG at all, so it is simply the back of that
// player's Shop-rarity relic bag, shuffled once during generation. The other two roll their
// rarity on the Shops stream since v0.113 (Rewards before it); see GAME_MECHANICS.md, shops.
//
// Per player, because each player has their own bag and their own merchant. The visit number is
// a count of shops entered, not a floor, so walking past one shifts the rest along.

/** Shop relics this slot could see: the shared ones plus their own character's. */
function shopPoolFor(slot) {
  const mine = state.characters[slot];
  return catalog.shopRelics.filter(r => !r.character || r.character === mine);
}

function renderShops() {
  const box = $('#shops');
  hideTip();
  box.replaceChildren();

  state.shops.length = state.players;

  for (let i = 0; i < state.players; i++) {
    const pool = shopPoolFor(i);
    const want = state.shops[i] || (state.shops[i] = { relic: '', visit: 1 });
    // A character swap can strand a relic that belonged to the previous one.
    if (want.relic && !pool.some(r => r.slug === want.relic)) want.relic = '';

    const row = el('div', 'row');
    row.appendChild(el('label', null, `P${i + 1} shop`));

    const field = fillRelicField(
      newRelicField(), pool.find(r => r.slug === want.relic) ?? null, 'Any relic', 'relic');
    field.onclick = async e => {
      if (e.target.dataset.clear) { want.relic = ''; renderShops(); return; }
      const own = pool.filter(r => r.character);
      const picked = await openPicker(`P${i + 1}'s shop stocks…`, [
        { title: 'Shared pool', items: pool.filter(r => !r.character) },
        ...(own.length ? [{ title: `${state.characters[i]} only`, items: own }] : []),
      ], 'relic');
      if (picked) { want.relic = picked.slug; renderShops(); }
    };
    row.appendChild(field);

    // Which shop, counted by visits. Hidden until a relic is chosen, since on its own it
    // constrains nothing.
    // Our own dropdown, not a <select>, for the same reason as the fight picker above.
    // It re-renders on change because the closed button's label is built once, so nothing else
    // would update it.
    const visit = dropdown(
      [1, 2, 3, 4, 5].map(n => ({
        label: n === 1 ? '1st shop' : n === 2 ? '2nd shop' : n === 3 ? '3rd shop' : `${n}th shop`,
        value: n,
      })),
      want.visit,
      v => { want.visit = v; renderShops(); });
    visit.classList.add('visit');
    visit.title = 'Which shop this player walks into, counting from the first';
    visit.hidden = !want.relic;
    row.appendChild(visit);

    box.appendChild(row);
  }
}

// ---- Treasure chests -------------------------------------------------------------------------
//
// Run-level, so there is no player column. Every act has exactly one chest, on a map row that
// cannot be rerouted around, and it puts one relic per player on the table for the whole party
// to vote on — so the seed decides what is offered, not who walks away with it.
//
// The rarity roll is exact. The relic is the front of the SHARED bag, which every relic anyone
// picks up earlier in the run removes an entry from, hence the "allow n taken" stepper.

/** How many relics one act's chest can be asked for: one per player. */
function chestRowsFor(act) {
  return state.chests.filter(c => c.act === act && c.relic).length;
}

function renderChests() {
  const box = $('#chests');
  hideTip();
  box.replaceChildren();

  state.chests.forEach((crit, idx) => {
    const row = el('div', 'ancient-row');

    const where = dropdown(
      catalog.actContent.map(c => ({ label: `Act ${c.act}`, value: c.act })),
      crit.act,
      v => { crit.act = v; renderChests(); });

    const rm = el('button', 'icon-btn', '×');
    rm.type = 'button';
    rm.title = 'Remove';
    rm.onclick = () => { state.chests.splice(idx, 1); renderChests(); };

    row.append(where, rm);

    // Grouped by rarity, which is the thing the seed actually rolls — picking a Rare is a
    // different proposition from picking a Common, and the groups make the odds legible.
    const chosen = catalog.chestRelics.find(r => r.slug === crit.relic) ?? null;
    const field = fillRelicField(newRelicField(), chosen, 'Any relic', 'relic');
    field.classList.add('span');
    field.onclick = async e => {
      if (e.target.dataset.clear) { crit.relic = ''; renderChests(); return; }
      const byRarity = ['Common', 'Uncommon', 'Rare'].map(rarity => ({
        title: rarity,
        items: catalog.chestRelics.filter(r => r.rarity === rarity),
      }));
      const picked = await openPicker(`Act ${crit.act}'s chest holds…`, byRarity, 'relic');
      if (picked) { crit.relic = picked.slug; renderChests(); }
    };
    row.appendChild(field);

    box.appendChild(row);
  });

  // One drain allowance per CHEST, below the rows rather than on them. It used to sit on each
  // relic, which let two relics in one chest be accepted at drain counts that cannot both be
  // true of the same run — so the search returned chests that can never hold both. It is a
  // claim about how much of the shared bag was gone by that floor, which is a fact about the
  // act, so there is exactly one of it per act.
  for (const act of catalog.actContent.map(c => c.act)) {
    if (!state.chests.some(c => c.act === act && c.relic)) continue;

    const wrap = el('div', 'row within chest-tol');
    wrap.appendChild(el('label', null, `Act ${act}: allow taken earlier`));
    wrap.appendChild(stepper(state.chestTolerance[act] || 0, 0, 10,
      v => { state.chestTolerance[act] = v; renderChests(); }));
    box.appendChild(wrap);
  }

  // Asking one chest for more relics than it has slots can never match, so say so here rather
  // than letting the server reject the search.
  const over = catalog.actContent
    .map(c => c.act)
    .filter(act => chestRowsFor(act) > state.players);

  const hint = $('#chestHint');
  if (over.length) {
    hint.classList.add('warn');
    setHint('#chestHint',
      `Act ${over.join(' and ')}'s chest holds one relic per player, so a ${state.players}-player `
      + 'lobby cannot have that many named in it. Remove one, or add a player.');
    return;
  }
  hint.classList.remove('warn');
  setHint('#chestHint', '');
}

$('#addChest').onclick = () => {
  // No tolerance on the row: it lives in state.chestTolerance, keyed by act.
  state.chests.push({ act: 1, relic: '' });
  renderChests();
};

// ---- Bosses --------------------------------------------------------------------------------

/**
 * Does at least one of the act's maps still satisfy these rows? Mirrors
 * SeedSearcher.ValidateActCriteria, so the panel and the server never disagree about what is
 * possible — the panel just says it before you press Search.
 */
function actIsFeasible(act, rows) {
  const all = catalog.actContent.find(c => c.act === act).bosses;
  const slots = bossSlots(act);
  const include = [...new Set(rows.filter(r => r.boss && !r.exclude).map(r => r.boss))];
  const exclude = new Set(rows.filter(r => r.boss && r.exclude).map(r => r.boss));

  if (include.some(b => exclude.has(b))) return false;
  if (include.length > slots) return false;

  return mapsFor(act).some(map => {
    const pool = all.filter(b => b.maps.includes(map)).map(b => b.slug);
    return include.every(b => pool.includes(b))
      && pool.filter(b => !exclude.has(b)).length >= slots;
  });
}

/**
 * Whether this row could be an exclusion at all, i.e. some boss it can still choose would
 * leave the act satisfiable.
 *
 * The candidates have to exclude bosses other rows already hold, or this says yes on the
 * strength of re-excluding one that is already excluded: a duplicate collapses to a single
 * name and looks free, while the row's own dropdown will not offer it.
 */
function canExclude(act, row) {
  const others = state.bosses.filter(r => r !== row && r.act === act);
  const taken = new Set(others.filter(r => r.boss).map(r => r.boss));
  return bossesFor(act)
    .filter(b => !taken.has(b.slug))
    .some(b => actIsFeasible(act, [...others, { act, boss: b.slug, exclude: true }]));
}

/** Why this act's rows can never match, or null. */
function bossProblem(act) {
  const rows = state.bosses.filter(r => r.act === act && r.boss);
  if (rows.length === 0 || actIsFeasible(act, rows)) return null;

  const slots = bossSlots(act);
  const include = [...new Set(rows.filter(r => !r.exclude).map(r => r.boss))];
  const exclude = rows.filter(r => r.exclude).map(r => r.boss);
  const name = slug => catalog.actContent.find(c => c.act === act)
    .bosses.find(b => b.slug === slug)?.name ?? slug;

  const both = include.find(b => exclude.includes(b));
  if (both) return `Act ${act} cannot both contain and not contain ${name(both)}.`;

  if (include.length > slots)
    return slots === 1
      ? `Act ${act} has one boss, so it cannot contain both ${include.map(name).join(' and ')}. Ascension 10 gives the final act two.`
      : `Act ${act} has ${slots} bosses at Ascension 10, so it cannot contain all ${include.length}.`;

  if (exclude.length)
    return `Act ${act} draws ${slots} boss${slots === 1 ? '' : 'es'} from ${mapsFor(act).length > 1 ? 3 : bossesFor(act).length}, so ruling out ${exclude.map(name).join(', ')} leaves too few.`;

  return `No Act ${act} map has all of that.`;
}

/** One boss row for the picker, with its map-node art when the install has it. */
function bossOption(b) {
  return { label: b.name, value: b.slug, icon: () => iconFor(b.slug, b.name, 20, 'boss') };
}

function renderBosses() {
  const box = $('#bosses');
  hideTip();
  box.replaceChildren();

  state.bosses.forEach((crit, idx) => {
    const row = el('div', 'ancient-row');

    const where = dropdown(
      catalog.actContent.map(c => ({ label: `Act ${c.act}`, value: c.act })),
      crit.act,
      v => { crit.act = v; crit.boss = ''; renderBosses(); });

    const rm = el('button', 'icon-btn', '×');
    rm.type = 'button';
    rm.title = 'Remove';
    rm.onclick = () => { state.bosses.splice(idx, 1); renderBosses(); };

    row.append(where, rm);

    // One exclusion is all an act can usually afford: ruling out a second would leave fewer
    // bosses than it draws. Blocked here rather than allowed and then rejected on Search.
    const mode = dropdown(
      [
        { label: 'Contains boss', value: '' },
        {
          label: "Doesn't contain boss",
          value: '!',
          disabled: !crit.exclude && !canExclude(crit.act, crit),
        },
      ],
      crit.exclude ? '!' : '',
      v => { crit.exclude = v === '!'; renderBosses(); });
    mode.classList.add('span');
    row.appendChild(mode);

    // Only bosses this act can actually produce, which the Act 1 map choice narrows, and
    // never one another row of the same act has already claimed.
    const taken = new Set(state.bosses.filter(r => r !== crit && r.act === crit.act && r.boss)
      .map(r => r.boss));
    const options = bossesFor(crit.act).filter(b => !taken.has(b.slug) || b.slug === crit.boss);
    const maps = mapsFor(crit.act);

    // Grouping by map is what tells the user that an Act 1 boss decides the map too. One map
    // left, whether by choice or because the act only has one, means a flat list.
    const items = [{ label: 'Any boss', value: '' }];
    if (maps.length > 1) {
      for (const map of maps)
        items.push({
          group: map,
          items: options.filter(x => x.maps.includes(map)).map(bossOption),
        });
    } else {
      items.push(...options.map(bossOption));
    }

    const which = dropdown(items, crit.boss, v => { crit.boss = v; renderBosses(); });
    which.classList.add('span');
    row.appendChild(which);

    box.appendChild(row);
  });

  // A combination no seed can satisfy, said beside the rows rather than leaving Search to be
  // the thing that explains. Mostly unreachable now that the controls block the common cases,
  // but it still catches map mismatches the dropdowns cannot express.
  const problems = catalog.actContent.map(c => bossProblem(c.act)).filter(Boolean);
  const warn = $('#bossWarn');
  warn.textContent = problems.join(' ');
  warn.hidden = problems.length === 0;

  syncActAvailability();
}

// ---- Events --------------------------------------------------------------------------------

function renderEvents() {
  const box = $('#events');
  box.replaceChildren();

  state.events.forEach((crit, idx) => {
    const row = el('div', 'ancient-row');

    const where = dropdown(
      catalog.actContent.map(c => ({ label: `Act ${c.act}`, value: c.act })),
      crit.act,
      v => { crit.act = v; crit.event = ''; renderEvents(); });

    const rm = el('button', 'icon-btn', '×');
    rm.type = 'button';
    rm.title = 'Remove';
    rm.onclick = () => { state.events.splice(idx, 1); renderEvents(); };

    row.append(where, rm);

    // Only events this act can hand out, which the Act 1 map choice narrows. A searchable
    // picker rather than a dropdown: an act's pool runs past twenty entries, which is more
    // than a list is comfortable to scan.
    const maps = mapsFor(crit.act);
    // With both Act 1 maps still in play, say which one a map-specific event needs. Once a map
    // is pinned there is nothing to disambiguate.
    const label = e => maps.length > 1 && e.maps.length === 1 ? `${e.name} (${e.maps[0]})` : e.name;
    const options = eventsFor(crit.act).map(e => ({ ...e, name: label(e) }));

    const which = fillRelicField(
      newRelicField(), options.find(e => e.slug === crit.event) ?? null, 'Any event', 'event');
    which.classList.add('span');
    which.onclick = async ev => {
      if (ev.target.dataset.clear) { crit.event = ''; renderEvents(); return; }
      const picked = await openPicker(
        `Act ${crit.act} hands out…`, [{ title: 'In this act', items: options }], 'event');
      if (picked) { crit.event = picked.slug; renderEvents(); }
    };
    row.appendChild(which);

    if (crit.event) {
      const wrap = el('div', 'row span within');
      wrap.appendChild(el('label', null, 'Within the first'));
      // Capped at the act's pool size: asking for an event within the first 40 of a 25-entry
      // order is just "somewhere", and the game would never look that far anyway. Pinning a
      // map shrinks that pool, so an existing choice can need pulling back down.
      const most = eventsFor(crit.act).length;
      crit.within = Math.min(crit.within, most);
      wrap.appendChild(stepper(crit.within, 1, most, v => { crit.within = v; }));
      row.appendChild(wrap);
    }

    box.appendChild(row);
  });
  syncActAvailability();
}

function renderAncients() {
  const box = $('#ancients');
  // Rows are rebuilt wholesale, so a tooltip anchored to one of them would be orphaned on
  // screen: the node it is following goes away without ever firing mouseleave.
  hideTip();
  box.replaceChildren();

  state.ancients.forEach((crit, idx) => {
    const row = el('div', 'ancient-row');

    const who = dropdown(
      catalog.ancients.map(a => ({
        label: `${a.name} (Act ${a.acts.join(' or ')})`,
        value: a.id,
        icon: () => iconFor(a.id.toLowerCase(), a.name, 20, 'ancient'),
        // Greyed when it could not share a run with the other rows, e.g. a second Act 2 Ancient.
        disabled: !ancientsFit([...state.ancients.filter((_, i) => i !== idx).map(x => x.ancient), a.id]),
      })),
      crit.ancient,
      v => { crit.ancient = v; crit.relic = ''; renderAncients(); });

    const def = catalog.ancients.find(a => a.id === crit.ancient);

    // Same field and same picker as Neow, so art and descriptions are available here too.
    const what = fillRelicField(
      newRelicField(), def.relics.find(r => r.slug === crit.relic) ?? null, 'Any relic');
    what.classList.add('span');
    what.onclick = async e => {
      if (e.target.dataset.clear) { crit.relic = ''; renderAncients(); return; }
      const picked = await openPicker(`${def.name} offers…`, [
        { title: `Everything ${def.name} can offer`, items: def.relics },
      ]);
      if (picked) { crit.relic = picked.slug; renderAncients(); }
    };

    const rm = el('button', 'icon-btn', '×');
    rm.type = 'button';
    rm.title = 'Remove';
    rm.onclick = () => { state.ancients.splice(idx, 1); renderAncients(); };

    row.append(who, rm, what);

    // Each row gets its own "who must get it" — inheriting Neow's would make
    // "Silken Tress for everyone, but Fiddle for P1" unexpressible.
    if (crit.relic) {
      const choices = [
        { label: 'for any player', value: 'any' },
        { label: 'for every player', value: 'all' },
        ...Array.from({ length: state.players }, (_, i) => ({ label: `for P${i + 1} only`, value: `p${i + 1}` })),
      ];
      // Shrinking the lobby can strand a selection on a player who no longer exists.
      if (!choices.some(o => o.value === crit.require)) crit.require = 'any';

      if (state.players === 1) crit.require = 'p1';

      const req = dropdown(choices, crit.require, v => { crit.require = v; renderAncients(); });
      req.classList.add('span');
      if (state.players === 1) { req.disabled = true; req.dataset.locked = '1'; req.title = 'A solo run has only P1.'; }
      row.appendChild(req);
    }

    const note = def.seedDetermined
      ? 'Fully determined by the seed.'
      : def.deckNote;
    if (note) {
      const n = el('div', 'hint note', note);
      row.appendChild(n);
    }
    box.appendChild(row);
  });
  syncActAvailability();
  // Nothing left that could share a run with the rows already there.
  if (!catalog.ancients.some(a => ancientsFit([...state.ancients.map(x => x.ancient), a.id])))
    $('#addAncient').disabled = true;
}

/**
 * Whether these Ancients can all turn up in one run. Each act opens with exactly one, so every
 * DIFFERENT Ancient needs an act of its own. Darv can take Act 2 or 3, which is why this tries the
 * assignments rather than just looking for two on the same act. Mirrors ValidateAncientActs.
 */
function ancientsFit(ids) {
  const unique = [...new Set(ids)];
  const actsOf = id => catalog.ancients.find(a => a.id === id)?.acts ?? [];
  const place = (i, used) => i === unique.length
    || actsOf(unique[i]).some(act => !used.has(act) && place(i + 1, new Set([...used, act])));
  return place(0, new Set());
}

// ---- Results -------------------------------------------------------------------------------

/**
 * The game's own slug rule (StringHelper.Slugify): whitespace becomes an underscore and every
 * other non-alphanumeric is DROPPED, not replaced. The difference is not cosmetic — replacing
 * them turned "Neow's Sacrifice" into neow_s_sacrifice, which matches no art or description, so
 * it silently fell back to a monogram in results while the picker, which uses the slug the
 * server sent, showed the icon correctly. Same for every Pael's and Neow's relic.
 */
function slugOf(name) {
  return name.toLowerCase()
    .replace(/[^a-z0-9\s]+/g, '')
    .trim()
    .replace(/\s+/g, '_');
}

function pill(name, kind) {
  const slug = slugOf(name);
  // Highlight whatever the search was actually asking for, so it is findable at a glance.
  const wanted = state.neow.some(n => n.relic === slug) || state.ancients.some(a => a.relic === slug);
  const p = el('span', 'pill' + (kind ? ' is-' + kind : '') + (wanted ? ' is-match' : ''));
  p.appendChild(iconFor(slug, name, 20));
  p.appendChild(el('span', null, name));
  return withTip(p, slug, name);
}

/**
 * "Act 2 · Hive · boss Xolotl · Pael", dropping whatever this seed cannot tell us yet.
 * At Ascension 10 the final act reads "bosses Queen + Aeonglass".
 */
/**
 * The act's header line, with the Ancient's own icon in front of its name.
 *
 * Returns a node rather than a string, which the callers used as text before — the icon has to
 * be an element, and building the line here keeps the two call sites identical.
 */
function actHead(n, act, ancient) {
  const bosses = act?.bosses ?? [];
  const label = bosses.length === 0 ? null
    : bosses.length === 1 ? 'boss ' + bosses[0]
    : 'bosses ' + bosses.join(' + ');

  const head = el('span', 'act-head-line');
  head.appendChild(el('span', null, ['Act ' + n, act?.name, label].filter(Boolean).join(' · ')));
  if (ancient) {
    head.appendChild(el('span', null, ' · '));
    head.appendChild(iconFor(ancient.toLowerCase(), ancient, 18, 'ancient'));
    head.appendChild(el('span', null, ancient));
  }
  return head;
}

const cardNames = new Map();   // slug -> display name, across every character's pool
const relicNames = new Map();  // slug -> display name, for shop relics shown in results

/**
 * "Arcane Scroll gives -> Corruption", under the offer it belongs to.
 *
 * Wanted cards are highlighted the same way a fight reward's are, and against the same rule:
 * a payload is a set rather than an order, so a named card counts wherever in it it landed.
 */
function payloadRow(pay) {
  const row = el('div', 'slot is-payload');
  const name = relicNames.get(pay.relic) ?? pay.relic;
  const label = el('div', 'slot-label');
  label.appendChild(iconFor(pay.relic, name, 16));
  label.appendChild(el('span', null, 'gives'));
  row.appendChild(label);

  const wanted = new Set(state.neow.filter(n => n.relic === pay.relic).flatMap(n => n.cards ?? []));

  // Scroll Boxes hands over a whole BUNDLE, so its six are drawn as two rows of three rather
  // than one row of six. Which three you would come away with is the only thing a reader
  // actually needs from it, and a flat list hides exactly that.
  const bundle = neowCardRelic(pay.relic)?.bundleSize ?? 0;
  const groups = bundle > 0
    ? Array.from({ length: Math.ceil(pay.cards.length / bundle) },
                 (_, i) => pay.cards.slice(i * bundle, (i + 1) * bundle))
    : [pay.cards];

  // One cell holding every bundle, not one cell each: the row is a two column grid, so a second
  // .offer appended to it lands back under the label and is drawn 64px wide.
  const stack = el('div', 'offers');

  groups.forEach((group, i) => {
    const offer = el('div', 'offer');

    // "or" separates the bundles, so it belongs BETWEEN them. The first row still gets the
    // spacer, empty, so both rows of cards start at the same x.
    if (groups.length > 1) offer.appendChild(el('span', 'offer-or', i > 0 ? 'or' : ''));

    for (const slug of group) {
      const cardName = cardNames.get(slug) ?? slug;
      const p = el('span', 'pill is-card' + (wanted.has(slug) ? ' is-match' : ''));
      p.appendChild(iconFor(slug, cardName, 20, 'card'));
      p.appendChild(el('span', null, cardName));
      offer.appendChild(withTip(p, slug, cardName, 'card'));
    }
    stack.appendChild(offer);
  });

  row.appendChild(stack);
  return row;
}

/**
 * "Large Capsule gives -> Vajra, Lantern", under the offer it belongs to, and Neow's Bones' two
 * relics with its curse. The curse is marked when it is not certain: it comes off a stream the
 * whole table shares, so a partner's Kaleidoscope or New Leaf taken first would move it.
 */
function relicPayloadRow(pay) {
  const row = el('div', 'slot is-payload');
  const name = relicNames.get(pay.relic) ?? pay.relic;
  const label = el('div', 'slot-label');
  label.appendChild(iconFor(pay.relic, name, 16));
  label.appendChild(el('span', null, 'gives'));
  row.appendChild(label);

  const rows = state.neow.filter(n => n.relic === pay.relic);
  const wanted = new Set(rows.flatMap(n => n.relics ?? []));
  const wantedCurse = new Set(rows.map(n => n.curse).filter(Boolean));

  const offer = el('div', 'offer');
  for (const slug of pay.relics) {
    const relicName = relicNames.get(slug) ?? slug;
    const p = el('span', 'pill' + (wanted.has(slug) ? ' is-match' : ''));
    p.appendChild(iconFor(slug, relicName, 20, 'relic'));
    p.appendChild(el('span', null, relicName));
    offer.appendChild(withTip(p, slug, relicName, 'relic'));
  }
  if (pay.curse) {
    const curseName = cardNames.get(pay.curse) ?? pay.curse;
    const p = el('span', 'pill is-card is-curse' + (wantedCurse.has(pay.curse) ? ' is-match' : ''));
    p.appendChild(iconFor(pay.curse, curseName, 20, 'card'));
    p.appendChild(el('span', null, curseName));
    offer.appendChild(withTip(p, pay.curse, curseName, 'card'));
  } else if (pay.relic === 'neows_bones') {
    const p = el('span', 'pill is-card is-curse', 'Curse depends on which relic is claimed first');
    p.title = 'A capsule here could pull War Paint or Whetstone, which draw from the same stream '
      + 'as the curse, and which one it pulls depends on the order the two relics are claimed.';
    offer.appendChild(p);
  }
  row.appendChild(offer);
  return row;
}

/** The three cards the first fight offers each player, and whether a potion comes with them. */
function firstFightBlock(rewards) {
  if (!rewards?.length) return null;

  const box = el('div', 'sub');
  box.appendChild(el('div', 'sub-head', 'Card rewards'));

  // Ordered by fight, then player, so each fight reads as one block. Fight 2 is labelled
  // because it is the one carrying the hallway assumption.
  for (const r of [...rewards].sort((a, b) => (a.fight || 1) - (b.fight || 1) || a.slot - b.slot)) {
    // Wider label column than the other rows: these name a fight as well as a player.
    const slot = el('div', 'slot is-fight');
    slot.appendChild(el('div', 'slot-label', `P${r.slot + 1} Fight ${r.fight || 1}`));

    const offer = el('div', 'offer');
    for (const slug of r.cards) {
      const name = cardNames.get(slug) ?? slug;
      // In exact order the pick's position IS the fight it was asked for, so a match is the
      // slug sitting at that fight's index and nowhere else. In any order the assignment is
      // free, so a pick counts wherever it landed: highlighting only the badge position would
      // leave a card you asked for looking unmatched purely because the seed swapped it with
      // another one you also asked for.
      const picks = state.cards[r.slot]?.picks ?? [];
      const hit = state.cardOrder === 'any'
        ? picks.includes(slug)
        : picks[(r.fight || 1) - 1] === slug;
      const p = el('span', 'pill is-card' + (hit ? ' is-match' : ''));
      p.appendChild(iconFor(slug, name, 20, 'card'));
      p.appendChild(el('span', null, name));
      offer.appendChild(withTip(p, slug, name, 'card'));
    }
    // Worth showing because it is the same roll: a potion costs two extra draws and so decides
    // which cards come out at all.
    if (r.potion) offer.appendChild(el('span', 'pill is-potion', '+ potion'));

    slot.appendChild(offer);
    box.appendChild(slot);
  }
  return box;
}

/**
 * The third relic each of a player's shops will stock, in the order they will see them.
 * Collapsed, because it spans the whole run rather than belonging to any one act, and most
 * searches are not about it.
 */
function shopBlock(shops) {
  if (!shops?.length || !shops.some(s => s.relics.length)) return null;

  const d = el('details', 'branches is-order');
  d.appendChild(el('summary', null, 'Shop relics, third slot'));

  for (const s of shops) {
    const slot = el('div', 'slot');
    slot.appendChild(el('div', 'slot-label', `P${s.slot + 1}`));

    const want = state.shops[s.slot];
    const offer = el('div', 'offer');
    s.relics.forEach((slug, i) => {
      const name = relicNames.get(slug) ?? slug;
      const hit = want?.relic === slug && (want.visit || 1) === i + 1;
      const p = el('span', 'pill' + (hit ? ' is-match' : ''));
      p.appendChild(el('span', 'ord', String(i + 1)));
      p.appendChild(iconFor(slug, name, 20, 'relic'));
      p.appendChild(el('span', null, name));
      offer.appendChild(withTip(p, slug, name, 'relic'));
    });

    slot.appendChild(offer);
    d.appendChild(slot);
  }
  return d;
}

/**
 * What an act's treasure chest puts on the table.
 *
 * Not per player, unlike everything above it: the chest rolls one relic per player and the whole
 * party votes on the set, so the seed fixes the contents and the table decides the owners.
 *
 * Each relic carries its rarity, which is the exact part. The alternates behind it are what
 * arrives instead once earlier picks have drained the shared bag, so they are shown folded away
 * rather than as a prediction in their own right.
 */
function chestBlock(chest) {
  if (!chest?.slots?.length) return null;

  const wanted = new Set(state.chests.filter(c => c.act === chest.act && c.relic).map(c => c.relic));

  const d = el('details', 'branches is-order');
  d.appendChild(el('summary', null, `Treasure chest, floor ${chest.floor}`));

  const offer = el('div', 'offer');
  for (const slot of chest.slots) {
    if (!slot.relic) continue;
    const name = relicNames.get(slot.relic) ?? slot.relic;
    const p = el('span', 'pill' + (wanted.has(slot.relic) ? ' is-match' : ''));
    p.appendChild(el('span', 'ord', slot.rarity[0]));
    p.appendChild(iconFor(slot.relic, name, 20, 'relic'));
    p.appendChild(el('span', null, name));
    offer.appendChild(withTip(p, slot.relic, name, 'relic'));
  }
  d.appendChild(offer);

  // The fallbacks, one line per slot. A tolerance the user set makes them part of the answer
  // rather than trivia, so highlight any that their search actually accepted.
  for (const slot of chest.slots) {
    if (!slot.alternates?.length) continue;
    const tol = state.chestTolerance[chest.act] || 0;

    const line = el('div', 'offer');
    line.appendChild(el('div', 'slot-label', `then (${slot.rarity})`));
    slot.alternates.forEach((slug, i) => {
      const name = relicNames.get(slug) ?? slug;
      const p = el('span', 'pill' + (wanted.has(slug) && i < tol ? ' is-match' : ''));
      p.appendChild(el('span', 'ord', String(i + 1)));
      p.appendChild(iconFor(slug, name, 20, 'relic'));
      p.appendChild(el('span', null, name));
      line.appendChild(withTip(p, slug, name, 'relic'));
    });
    d.appendChild(line);
  }
  return d;
}

/**
 * The head of an act's event queue. Collapsed by default: it is the order events are handed
 * out, not a list of what you will see, so it is context rather than a headline.
 */
function eventList(act) {
  if (!act?.events?.length) return null;

  const d = el('details', 'branches is-order');
  d.appendChild(el('summary', null, `Event order, first ${act.events.length}`));
  const wanted = new Set(state.events.filter(e => e.act === act.act).map(e => e.event));

  const list = el('div', 'offer');
  act.events.forEach((name, i) => {
    const p = el('span', 'pill is-event' + (wanted.has(slugOf(name)) ? ' is-match' : ''));
    p.appendChild(el('span', 'ord', String(i + 1)));
    p.appendChild(el('span', null, name));
    list.appendChild(p);
  });
  d.appendChild(list);
  return d;
}

/**
 * One result card. <paramref name="position"/> is the 1-based place in the result list, or null
 * for an inspected seed, where a "#1" would be noise rather than information.
 */
function renderHit(hit, position = null) {
  const card = el('div', 'hit');

  const head = el('div', 'hit-head');

  const ident = el('div', 'hit-id');
  if (position !== null) ident.appendChild(el('span', 'hit-num', `Seed #${position}`));
  ident.appendChild(el('span', 'seed', hit.seed));
  head.appendChild(ident);
  const copy = el('button', 'icon-btn copy', 'Copy');
  copy.type = 'button';
  copy.onclick = async () => {
    await navigator.clipboard.writeText(hit.seed);
    copy.textContent = 'Copied';
    setTimeout(() => (copy.textContent = 'Copy'), 1200);
  };
  // Map first, then Copy, matching the order the map view's own header uses.
  const mapBtn = el('button', 'icon-btn map-btn', 'Map Visual');
  mapBtn.type = 'button';
  mapBtn.title = 'Show this seed’s three act maps';
  // Captured now, not read on click: the card shows the run its query asked for, and the map has
  // to be of that same run even after the ascension or the party has been changed in the panel.
  // A new search or inspect clears the results first, so lastQuery here is always this card's.
  const lobby = lastQuery ? lobbyOf(lastQuery.text) : null;
  mapBtn.onclick = () => openMapView(hit.seed, lobby);
  head.appendChild(mapBtn);

  head.appendChild(copy);

  card.appendChild(head);

  // Act 1 — Neow
  const act1 = el('div', 'act');
  const act1Head = el('div', 'act-head');
  // Still Neow, even on a Custom run: the event happens, it is only the relic OFFER that the
  // game replaces with one forced option per modifier. So the header keeps its name and it is
  // the offer rows below that are absent.
  act1Head.appendChild(actHead(1, hit.acts[0], 'Neow'));
  act1.appendChild(act1Head);
  for (const o of hit.neow) {
    const slot = el('div', 'slot');
    slot.appendChild(el('div', 'slot-label', `P${o.slot + 1}`));
    const offer = el('div', 'offer');
    for (const p of o.positives) offer.appendChild(pill(p));
    offer.appendChild(pill(o.curse, 'curse'));
    slot.appendChild(offer);
    act1.appendChild(slot);

    // What Arcane Scroll or Hefty Tablet would hand this player. Shown for every seed that
    // offers one, not just when the search asked: it is the thing being decided at Neow, and
    // it costs one draw per card to answer.
    for (const pay of (hit.neowPayloads ?? []).filter(x => x.slot === o.slot))
      act1.appendChild(payloadRow(pay));
    // And what a capsule or Neow's Bones would hand them, for the same reason.
    for (const pay of (hit.neowRelicPayloads ?? []).filter(x => x.slot === o.slot))
      act1.appendChild(relicPayloadRow(pay));
  }
  for (const sp of hit.specialized ?? []) {
    const row = el('div', 'slot');
    // "P1 starts" rather than bare "P1", because on a Custom run there is no offer row above
    // this to say what the number refers to.
    row.appendChild(el('div', 'slot-label', `P${sp.slot + 1} starts`));
    const offer = el('div', 'offer');
    const wanted = state.specialized[sp.slot]?.card === sp.card;
    const p = el('span', 'pill is-card' + (wanted ? ' is-match' : ''));
    p.appendChild(el('span', 'fight-badge', '5x'));
    p.appendChild(iconFor(sp.card, sp.name, 20, 'card'));
    p.appendChild(el('span', null, sp.name));
    offer.appendChild(withTip(p, sp.card, sp.name, 'card'));
    row.appendChild(offer);
    act1.appendChild(row);
  }

  // Draft's ten rewards, numbered. Grouping is the whole point: one card comes from each, so
  // two wanted cards sharing a reward is the case a reader needs to be able to see.
  for (const dr of hit.draft ?? []) {
    const wanted = new Set(state.draft[dr.slot] ?? []);
    const head = el('div', 'slot');
    head.appendChild(el('div', 'slot-label', `P${dr.slot + 1} draft`));
    act1.appendChild(head);

    dr.rewards.forEach((reward, r) => {
      const line = el('div', 'offer');
      line.appendChild(el('div', 'slot-label', `${r + 1}.`));
      reward.forEach((slug, i) => {
        const name = dr.names[r][i];
        const p = el('span', 'pill is-card' + (wanted.has(slug) ? ' is-match' : ''));
        p.appendChild(iconFor(slug, name, 20, 'card'));
        p.appendChild(el('span', null, name));
        line.appendChild(withTip(p, slug, name, 'card'));
      });
      act1.appendChild(line);
    });
  }

  // All Star's five, in draw order. A repeat is a real outcome, so they are not de-duplicated,
  // and each wanted card lights up once rather than lighting every copy.
  for (const as of hit.allStar ?? []) {
    const row = el('div', 'slot');
    row.appendChild(el('div', 'slot-label', `P${as.slot + 1} is given`));
    const offer = el('div', 'offer');
    const outstanding = [...(state.allStar[as.slot] ?? [])];
    as.cards.forEach((slug, i) => {
      const at = outstanding.indexOf(slug);
      if (at >= 0) outstanding.splice(at, 1);
      const name = as.names[i];
      const p = el('span', 'pill is-card' + (at >= 0 ? ' is-match' : ''));
      p.appendChild(el('span', 'ord', String(i + 1)));
      p.appendChild(iconFor(slug, name, 20, 'card'));
      p.appendChild(el('span', null, name));
      offer.appendChild(withTip(p, slug, name, 'card'));
    });
    row.appendChild(offer);
    act1.appendChild(row);
  }

  // The first fight sits in Act 1 because that is where it happens, and after Neow because the
  // Neow pick is what can shift it.
  const first = firstFightBlock(hit.firstFight);
  if (first) act1.appendChild(first);

  // Act 1 is built here rather than in the loop below, because its Ancient is Neow and has its
  // own panel — so its chest needs attaching here too, or it would never be rendered at all.
  const act1Chest = chestBlock((hit.chests ?? []).find(c => c.act === 1));
  if (act1Chest) act1.appendChild(act1Chest);

  const act1Events = eventList(hit.acts[0]);
  if (act1Events) act1.appendChild(act1Events);
  card.appendChild(act1);

  // Acts 2 and 3
  for (const ao of hit.ancientOffers) {
    const act = hit.acts[ao.act - 1];
    const box = el('div', 'act');
    const head = el('div', 'act-head');
    head.appendChild(actHead(ao.act, act, ao.ancient));
    box.appendChild(head);

    for (const s of ao.slots) {
      const slot = el('div', 'slot');
      slot.appendChild(el('div', 'slot-label', `P${s.slot + 1}`));

      if (s.branches.length === 1) {
        const offer = el('div', 'offer');
        for (const r of s.branches[0].relics) offer.appendChild(pill(r));
        slot.appendChild(offer);
      } else {
        // More than one branch means the deck decides, not the seed. Never collapse this.
        const d = el('details', 'branches');
        d.appendChild(el('summary', null, `${s.branches.length} possibilities, depending on your deck`));
        for (const b of s.branches) {
          const wrap = el('div', 'branch');
          wrap.appendChild(el('div', 'cond', b.condition));
          const offer = el('div', 'offer');
          for (const r of b.relics) offer.appendChild(pill(r));
          wrap.appendChild(offer);
          d.appendChild(wrap);
        }
        slot.appendChild(d);
      }
      box.appendChild(slot);
    }
    const chest = chestBlock((hit.chests ?? []).find(c => c.act === ao.act));
    if (chest) box.appendChild(chest);
    const events = eventList(act);
    if (events) box.appendChild(events);
    card.appendChild(box);
  }

  // Shops last, and outside the acts: a player's shop order runs across the whole run, and
  // which act a given visit lands in depends on the route they take.
  const shops = shopBlock(hit.shops);
  if (shops) card.appendChild(shops);

  return card;
}

// ---- Search --------------------------------------------------------------------------------

function buildQuery() {
  const q = withBranch(new URLSearchParams());
  q.set('players', state.players);
  if (charactersReady()) q.set('characters', state.characters.join(','));
  if (state.act1 !== 'any') q.set('act1', state.act1);
  // `where` is deliberately not sent. The API still accepts it, for the CLI and for older
  // links, but a relic's branch is decided by the relic, so the server's default is always
  // the right answer.

  // One parameter per row, carrying that row's own slot rule. A row with no relic chosen is a
  // half-filled form rather than a wildcard, so it is skipped instead of being sent as one.
  // A row that names the cards its relic gives sends them as a third field, which the server
  // reads as one criterion about one player rather than two loose ones.
  for (const n of state.neow) {
    if (!n.relic) continue;
    // Cards for the card-granting relics; relics, and Bones' curse, for the relic-granting
    // ones. A row only ever carries one kind, so they share the third field.
    const named = [...(n.cards ?? []), ...(n.relics ?? []), ...(n.curse ? [n.curse] : [])].filter(Boolean);
    q.append('relic', `${n.relic}:${n.require || 'any'}` + (named.length ? `:${named.join(',')}` : ''));
  }

  // Assumed Neow picks, which shift a player's card rewards without asking anything of the
  // seed. A pick a criterion already implies is left out: the server derives that one itself,
  // and sending both would be two places saying the same thing.
  state.neowPicks.forEach((slug, i) => {
    if (slug && !pinnedPick(i)) q.append('pick', `${i + 1}:${slug}`);
  });

  // Imported partners. Only slots actually imported are sent: a slot saying "same as me" is the
  // server's default, and spelling it out would make it rebuild its bag plan for no change.
  state.epochs.forEach((e, i) => {
    if (e) q.append('epochs', `${i + 1}:${e.code}`);
  });
  if (state.cardOrder === 'any') q.set('cardOrder', 'any');
  // Clamped here as well as in the markup, because `max` on a number input only governs the
  // spinner and native validation: a typed or pasted 2500 sails straight through. Written back
  // into the field so the correction is visible rather than silent.
  const resultsField = $('#results');
  const capped = Math.min(Math.max(parseInt(resultsField.value, 10) || 25, 1), 100);
  resultsField.value = capped;
  q.set('results', capped);
  q.set('count', $('#count').value);
  // Only send a start index the user actually typed. Otherwise every search after the first
  // would silently rescan the same range, because the previous run's index is still on screen.
  const start = $('#start').value.trim();
  if (startIsUserSet && /^\d+$/.test(start)) q.set('start', start);

  for (const a of state.ancients) {
    if (!a.relic) { q.append('ancient', a.ancient); continue; }
    q.append('ancient', `${a.ancient}:${a.relic}:${a.require || 'any'}`);
  }

  // A row with nothing chosen yet is a half-filled form, not a wildcard — skip it rather
  // than sending something the server would reject.
  for (const b of state.bosses)
    if (b.boss) q.append('boss', `${b.act}:${b.exclude ? '!' : ''}${b.boss}`);
  for (const e of state.events) if (e.event) q.append('event', `${e.act}:${e.event}:${e.within}`);

  // Slots go out 1-based, matching the P1..P4 labels rather than the internal index. One
  // parameter per pick: position in the list IS the fight, which is what the badges show.
  state.cards.forEach((want, i) => {
    (want?.picks ?? []).forEach((slug, k) => {
      if (slug) q.append('card', `${i + 1}:${slug}:${k + 1}`);
    });
  });
  state.shops.forEach((want, i) => {
    if (want?.relic) q.append('shop', `${i + 1}:${want.relic}:${want.visit || 1}`);
  });

  // No player index: a chest is a shared pick, so the seed fixes what is on the table and the
  // party decides who takes it.
  for (const c of state.chests)
    if (c.relic) q.append('chest', `${c.act}:${c.relic}:${state.chestTolerance[c.act] || 0}`);
  if (state.extraChests > 0) q.set('extraChests', state.extraChests);

  // The modifier goes on the wire even with no card named, because it is what tells the server
  // this is a Custom run and so that there is no Neow offer to report.
  if (state.specializedOn) {
    q.append('modifier', 'specialized');
    state.specialized.forEach((want, i) => {
      if (want?.card) q.append('specialized', `${i + 1}:${want.card}`);
    });
  }
  appendAllStar(q);
  appendDraft(q);
  appendOtherModifiers(q);

  // Only A10 changes anything, but send whatever is set so the answer matches the lobby.
  if (state.ascension > 0) q.set('ascension', state.ascension);

  return q;
}

function setBusy(busy, text) {
  const bar = $('#status');
  bar.replaceChildren();
  if (busy) bar.appendChild(el('div', 'spinner'));
  if (text) bar.appendChild(el('span', null, text));
  $('#go').textContent = busy ? 'Cancel' : 'Search';
  $('#go').classList.toggle('danger', busy);
}

function startSearch() {
  const out = $('#out');
  out.replaceChildren();
  let found = 0;

  const q = buildQuery();
  lastQuery = { kind: 'search', text: q.toString() };
  stream = new EventSource('/api/search?' + q);
  setBusy(true, 'Searching…');

  let total = 0;

  stream.addEventListener('start', e => {
    const d = JSON.parse(e.data);
    lastStart = d.start;
    lastScanned = 0;
    total = Number(d.count);
    lastEngine = (d.engine && d.engine !== 'cpu') ? `GPU: ${d.device || d.engine}` : 'CPU';
    // Deliberately not written back into the field — see buildQuery.
    setBusy(true, `Scanning ${total.toLocaleString()} seeds from ` +
      `${Number(d.start).toLocaleString()}… · ${lastEngine}`);
  });

  // Timed here rather than taken from the server's own clock, so the rate keeps moving between
  // ticks instead of freezing at whatever the last event said.
  const startedAt = performance.now();
  const elapsed = () => (performance.now() - startedAt) / 1000;

  // Progress and hits both write the same line, so both build it the same way. A hit arriving
  // between ticks must not blank the rate, and a tick must not lose the count of what was found.
  const scanLine = () => [
    `${lastScanned.toLocaleString()} of ${total.toLocaleString()} scanned`,
    formatRate(lastScanned, elapsed()),
    lastEngine,
    found > 0 ? `${found} found` : null,
  ].filter(Boolean).join(' · ') + '…';

  stream.addEventListener('progress', e => {
    const d = JSON.parse(e.data);
    lastScanned = Number(d.scanned);
    setBusy(true, scanLine());
  });

  stream.addEventListener('hit', e => {
    found++;
    out.appendChild(renderHit(JSON.parse(e.data), found));
    setBusy(true, scanLine());
  });

  stream.addEventListener('done', e => {
    const d = JSON.parse(e.data);
    lastScanned = Number(d.scanned ?? 0);
    const rate = formatRate(lastScanned, d.seconds);
    stopSearch([
      `${d.found} seed${d.found === 1 ? '' : 's'} in ${d.seconds.toFixed(2)}s` +
        (d.found === 0 ? ', so try a larger scan or loosen a requirement' : ''),
      rate,
      lastScanned > 0 ? `${lastScanned.toLocaleString()} scanned` : null,
      lastStart != null ? `from ${Number(lastStart).toLocaleString()}` : null,
      lastEngine,
    ].filter(Boolean).join(' · '));
  });

  stream.addEventListener('error', e => {
    let msg = 'Connection lost.';
    try { msg = JSON.parse(e.data).error; } catch { /* transport error, not ours */ }
    out.prepend(el('div', 'err', msg));
    stopSearch('');
  });
}

function stopSearch(text) {
  stream?.close();
  stream = null;
  setBusy(false, text);
}

// ---- Loading the run you are currently playing ----------------------------------------------
//
// One job: put the seed of your in-progress run into the inspect box and show the breakdown.
// Useful after a random run — you are already playing it, and you want to know what is coming.
//
// It also copies the party and ascension, not as a feature but as plumbing: /api/explain needs
// characters in lobby order before it can say anything past Neow, since bosses, Ancients, card
// rewards and shop relics all come out of a generation that depends on who is playing.

async function loadCurrentRun() {
  const btn = $('#fromRun');
  btn.disabled = true;

  let p;
  try {
    p = await (await fetch('/api/profile?' + withBranch(new URLSearchParams()))).json();
  } catch {
    setBusy(false, 'Could not reach the local server.');
    btn.disabled = false;
    return;
  }
  btn.disabled = false;

  const lobby = p.lobby;
  if (!lobby?.seed) {
    setBusy(false, p.found
      ? 'No run in progress. Start one in game, then try again.'
      : 'No save file found, so there is no run to read.');
    return;
  }

  // Copy the lobby BEFORE the seed: changing the player count rebuilds every per-player
  // control, and doing it afterwards would discard what we just set.
  if (lobby.characters?.length >= 1) {
    const n = Math.min(lobby.characters.length, 4);
    state.players = n;
    renderPlayers();
    state.characters = lobby.characters.slice(0, n);
    state.ascension = lobby.ascension || 0;
    renderNeow();
    renderCharacters();
    renderAncients();
    renderAscension();
  }

  $('#inspectSeed').value = lobby.seed;
  await inspect();
}

$('#fromRun').onclick = loadCurrentRun;

// ---- Wiring --------------------------------------------------------------------------------

$('#players').onclick = e => {
  const b = e.target.closest('button[data-n]');
  if (!b) return;
  state.players = +b.dataset.n;
  // An import belongs to a lobby slot, so shrinking the lobby drops the ones past its end rather
  // than sending a partner the server has no slot for.
  state.epochs.length = state.players;
  renderEpochButton();
  renderPlayers();
  // Every per-player control has to be rebuilt, not just the character list — each Neow row
  // and each Ancient row also enumerate player slots.
  renderNeow();
  renderCharacters();
  renderAncients();
  // Solo can force Act 1's map, which narrows what the boss and event pickers may offer.
  renderAct1();
  pruneForMap();
  renderBosses();
  renderEvents();
};

/** Fills one of the fixed hosts in index.html with a dropdown. */
function mount(hostId, items, value, onChange) {
  const host = $(hostId);
  host.replaceChildren(dropdown(items, value, onChange));
}

/**
 * Says which of Neow's three options a chosen relic arrives as.
 *
 * This replaced a dropdown. Neow always offers exactly one curse relic and two positives, and
 * no relic appears in both pools, so naming a relic already decides its branch: the control
 * could only restate that or contradict it, and contradicting it failed the search. Stating it
 * is the useful half, because "this one costs you a curse" is a real thing to know before
 * searching for it.
 */
const BRANCH_NOTE = {
  curse: ['Curse branch', 'one curse relic is always offered, and taking it means taking the curse'],
  positive: ['Positive pool', 'offered as one of the two positive options'],
  coinflip: ['Coin-flip pair', 'a coin flip decides which of its pair joins the positive pool'],
};

/**
 * Whether a relic can exist in a lobby of this size. Silver Crucible and Winged Boots only appear
 * solo and Massive Scroll only in co-op. The catalog tags them instead of filtering, because the
 * lobby size is chosen after it loads.
 */
function allowedHere(item) {
  if (!item?.mode) return true;
  return item.mode === (state.players === 1 ? 'singleplayer' : 'multiplayer');
}

/** Every relic Neow can offer this lobby, across all three branches. */
function neowCatalog() {
  return [...catalog.neowCurses, ...catalog.neowPositives, ...catalog.neowCoinFlip].filter(allowedHere);
}

/**
 * What this Neow relic does to a player's card stream, from the catalog, or null.
 *
 * Both numbers come off Core: `payloadCards` is how many cards the tool can NAME, `draws` what
 * taking it costs the fight rewards that follow. They are not the same question — Massive
 * Scroll costs nine draws and names nothing.
 */
function neowCardRelic(slug) {
  return (catalog.neowCardRelics ?? []).find(r => r.slug === slug) ?? null;
}

/** Whether this Neow relic hands over relics this tool can name (a capsule or Neow's Bones). */
function neowRelicPayload(slug) {
  return (catalog.neowRelicPayloads ?? []).find(r => r.slug === slug) ?? null;
}

/**
 * What a capsule or Neow's Bones row can name.
 *
 * A capsule pulls from its own player's bag: the shared relics plus that character's, so a row
 * for P1 offers P1's, "any player" the union and "every player" the intersection, the same rule
 * the card payloads follow. Neow's Bones deals from Neow's own options, the same for everyone.
 */
function relicPayloadGroups(crit, kind) {
  if (kind === 'bones') {
    const usable = r => r.slug !== 'neows_bones';
    return [
      { title: 'Curse branch', items: catalog.neowCurses.filter(allowedHere).filter(usable) },
      { title: 'Positive pool', items: catalog.neowPositives.filter(allowedHere).filter(usable) },
      { title: 'Coin-flip relics', items: catalog.neowCoinFlip.filter(allowedHere).filter(usable) },
    ];
  }

  const slots = slotsOfRow(crit).filter(i => state.characters[i]);
  if (!slots.length) return [];
  const all = catalog.capsuleRelics ?? [];
  const holds = (i, r) => !r.character || r.character === state.characters[i];
  const pool = crit.require === 'all'
    ? all.filter(r => slots.every(i => holds(i, r)))
    : all.filter(r => slots.some(i => holds(i, r)));
  return ['Common', 'Uncommon', 'Rare']
    .map(rarity => ({ title: rarity, items: pool.filter(r => r.rarity === rarity) }))
    .filter(g => g.items.length);
}

/**
 * Which lobby slots a Neow row is aimed at. "For any player" is every slot, because the row
 * only has to be true of somebody and any of them could be that somebody.
 */
function slotsOfRow(crit) {
  if (crit.require === 'any' || crit.require === 'all' || !crit.require)
    return Array.from({ length: state.players }, (_, i) => i);
  const n = parseInt(crit.require.replace('p', ''), 10);
  return Number.isFinite(n) && n >= 1 && n <= state.players ? [n - 1] : [];
}

/**
 * The rares a payload row can name.
 *
 * A payload is drawn from ONE player's own pool, so the list depends on who the row is aimed
 * at: a row for P1 offers P1's rares, and a row that any player could satisfy offers the union.
 * Under "for every player" it is the intersection instead — a card only one character has could
 * never be handed to all of them, and offering it would build a search with no answers.
 */
/**
 * How the payload picker groups its cards, which follows the pool the relic actually draws from.
 *
 * Rares are one group because that is the whole pool. The other two span rarities, and grouping
 * by rarity there is worth the lines: Scroll Boxes draws two commons and one uncommon per
 * bundle, so which rarity a card is decides how many of it you can get.
 */
function payloadGroups(payload, pool) {
  if (payload.poolKind === 'rares')
    return [{ title: payload.payloadCards === 1 ? 'Rares' : `Rares (up to ${payload.payloadCards})`, items: pool }];

  // Massive Scroll and Lead Paperweight roll a rarity over pools with no Commons, so both are
  // Uncommons then Rares.
  const order = payload.poolKind === 'low_rarities'
    ? ['Common', 'Uncommon']
    : ['Uncommon', 'Rare'];

  return order
    .map(r => ({ title: r, items: pool.filter(c => c.rarity === r) }))
    .filter(g => g.items.length);
}

/**
 * Whether one more card can join what is already picked.
 *
 * Only Scroll Boxes constrains this, and it is the bundle that does it: you keep two commons and
 * one uncommon, so a third common or a second uncommon is something no seed can hand you. The
 * server refuses both, and refusing them here means never building the search that gets refused.
 */
function payloadAllows(payload, pool, card, chosen) {
  if (payload.bundleSize <= 0 || !card) return true;

  const rarityOf = slug => pool.find(c => c.slug === slug)?.rarity;
  const taken = r => (chosen ?? []).filter(s => rarityOf(s) === r).length;

  if (card.rarity === 'Common') return taken('Common') < payload.bundleSize - 1;
  if (card.rarity === 'Uncommon') return taken('Uncommon') < 1;
  return true;
}

/** What the picker says this relic does, which differs per shape rather than per card count. */
function payloadHint(payload) {
  if (payload.poolKind === 'mp_only')
    return `All ${payload.payloadCards} are shown at once and you keep one, so naming fewer is `
      + 'the looser search. It draws from the multiplayer-only cards of that player’s pool and '
      + 'the colourless pool together, which is why the list is short. Close this when you have '
      + 'the ones you want.';

  if (payload.poolKind === 'colorless')
    return 'Both cards are shown at once and you keep one, so naming one is '
      + 'the looser search. They come from the colourless pool, which is the same whoever the '
      + 'player is. Close this when you have the ones you want.';

  if (payload.poolKind === 'low_rarities')
    return `Two bundles of ${payload.bundleSize}, and you keep a whole bundle. So cards named `
      + 'here have to turn up in the SAME bundle, not just somewhere among the six. Close this '
      + 'when you have the ones you want.';

  return payload.payloadCards === 1
    ? 'One rare, drawn from that player’s own pool. Close this when you have it.'
    : `All ${payload.payloadCards} are shown at once and you keep one, so naming fewer is the `
      + 'looser search. Close this when you have the ones you want.';
}

/**
 * What a payload relic could hand a row's players, which is NOT one pool.
 *
 * The three shapes read three different pools, and getting this wrong would offer cards the
 * relic can never produce. The catalog carries the discriminator so the page does not have a
 * second copy of the rule:
 *
 *   rares         Arcane Scroll, Hefty Tablet. The player's own rares.
 *   mp_only       Massive Scroll. The character pool AND the colourless pool, both filtered to
 *                 cards that exist only in multiplayer.
 *   low_rarities  Scroll Boxes. The character's commons and uncommons.
 *   colorless     Lead Paperweight. The colourless pool alone, so every slot sees the same list.
 */
function payloadPool(crit) {
  const slots = slotsOfRow(crit).filter(i => state.characters[i]);
  if (!slots.length) return [];

  const kind = neowCardRelic(crit.relic)?.poolKind ?? 'rares';
  const poolOf = i => {
    if (kind === 'low_rarities')
      return cardPoolOwn(i).filter(c => c.rarity === 'Common' || c.rarity === 'Uncommon');
    if (kind === 'mp_only')
      return cardPoolOwn(i).concat(colorlessPool()).filter(c => c.multiplayerOnly);
    if (kind === 'colorless')
      return colorlessPool();
    return cardPoolOwn(i).filter(c => c.rarity === 'Rare');
  };
  const lists = slots.map(poolOf);

  if (crit.require === 'all')
    return lists[0].filter(c => lists.every(l => l.some(x => x.slug === c.slug)));

  const seen = new Set();
  return lists.flat().filter(c => !seen.has(c.slug) && seen.add(c.slug));
}

function renderNeow() {
  const box = $('#neow');
  // Rows are rebuilt wholesale, so a tooltip anchored to one would be orphaned on screen: the
  // node it is following goes away without ever firing mouseleave.
  hideTip();
  box.replaceChildren();

  state.neow.forEach((crit, idx) => {
    const row = el('div', 'ancient-row relic-first');

    // Changing the lobby size can strand a relic that only exists in the other kind of run.
    if (crit.relic && !neowCatalog().some(r => r.slug === crit.relic)) { crit.relic = ''; crit.cards = []; }

    const chosen = crit.relic ? neowCatalog().find(r => r.slug === crit.relic) ?? null : null;

    const what = fillRelicField(newRelicField(), chosen, 'Any relic');
    what.onclick = async e => {
      if (e.target.dataset.clear) { crit.relic = ''; renderNeow(); return; }
      const picked = await openPicker('Neow offers…', [
        { title: 'Curse branch: take a curse to get it', items: catalog.neowCurses.filter(allowedHere) },
        { title: 'Positive pool', items: catalog.neowPositives.filter(allowedHere) },
        { title: 'Coin-flip pairs: one of each pair joins the pool', items: catalog.neowCoinFlip.filter(allowedHere) },
      ]);
      if (picked) { crit.relic = picked.slug; crit.cards = []; crit.relics = []; crit.curse = ''; renderNeow(); renderCards(); }
    };

    const rm = el('button', 'icon-btn', '×');
    rm.type = 'button';
    rm.title = 'Remove';
    rm.onclick = () => { state.neow.splice(idx, 1); renderNeow(); renderCards(); };

    row.append(what, rm);

    // Only once a relic is chosen, matching the Ancients panel: a slot rule for nothing in
    // particular is a control with no subject.
    if (crit.relic) {
      const choices = [
        { label: 'for any player', value: 'any' },
        { label: 'for every player', value: 'all' },
        ...Array.from({ length: state.players }, (_, i) => ({ label: `for P${i + 1} only`, value: `p${i + 1}` })),
      ];
      // Shrinking the lobby can strand a selection on a player who no longer exists.
      if (!choices.some(o => o.value === crit.require)) crit.require = 'any';

      // Alone, "any", "every" and "P1" all mean the same player. Pinning it to P1 is the one that
      // also tells the card panel whose rewards a card-granting relic moves.
      if (state.players === 1) crit.require = 'p1';

      const req = dropdown(choices, crit.require, v => { crit.require = v; renderNeow(); renderCards(); });
      req.classList.add('span');
      if (state.players === 1) { req.disabled = true; req.dataset.locked = '1'; req.title = 'A solo run has only P1.'; }
      row.appendChild(req);
    }

    // Only the relics that hand cards over get a payload row, and only once a relic is
    // chosen. Everything else Neow offers gives you a relic and nothing to predict.
    const payload = chosen && neowCardRelic(chosen.slug);
    if (payload?.payloadCards > 0) {
      crit.cards = (crit.cards ?? []);
      const pool = payloadPool(crit);
      // Changing character, lobby size or who the row is for can strand a card that the new
      // pools do not hold.
      crit.cards = crit.cards.filter(slug => pool.some(c => c.slug === slug));

      const field = el('button', 'relic-field card-field span');
      field.type = 'button';
      field.disabled = pool.length === 0;

      if (!crit.cards.length) {
        // Three different empties, and they are not the same problem. No character yet is a
        // half-filled form; an empty pool with characters set means "for every player" left no
        // card all of them could be handed, which is worth saying rather than looking broken.
        //
        // The wording follows the relic's pool, not the rares one. Three of the five payload
        // relics are not rares-only, and "any rare card" over a list of commons reads as
        // a bug in the list rather than in the label.
        const ready = slotsOfRow(crit).every(i => state.characters[i]);
        const what = { mp_only: 'multiplayer-only card', low_rarities: 'card', colorless: 'colourless card' }[payload.poolKind]
          ?? 'rare card';
        field.appendChild(anyIcon(28));
        field.appendChild(el('span', 'name',
          pool.length ? `Any ${what}`
          : !ready ? 'Pick a character first'
          : `No ${what} every player could be given`));
      } else {
        const list = el('span', 'picks');
        for (const slug of crit.cards) {
          const card = pool.find(c => c.slug === slug);
          const chip = el('span', 'pick');
          chip.appendChild(iconFor(slug, card?.name ?? slug, 20, 'card'));
          chip.appendChild(el('span', null, card?.name ?? slug));
          list.appendChild(withTip(chip, slug, card?.name ?? slug, 'card'));
        }
        field.appendChild(list);
        const clear = el('span', 'clear', '×');
        clear.dataset.clear = '1';
        clear.title = 'Clear';
        field.appendChild(clear);
      }

      field.onclick = async e => {
        if (e.target.dataset.clear) { crit.cards = []; renderNeow(); renderCards(); return; }
        const picked = await openPicker(
          `${chosen.name} hands over…`,
          payloadGroups(payload, pool),
          'card',
          {
            // A bundle is what you keep, so Scroll Boxes caps at three of the six it shows.
            max: payload.bundleSize > 0 ? payload.bundleSize : payload.payloadCards,
            initial: crit.cards,
            ordered: false,
            // Every payload blacklists its picks from each other, so no relic here can hand
            // over two of the same card.
            unique: true,
            itemFor: slug => pool.find(c => c.slug === slug),
            disableAt: (c, at, chosen) => !payloadAllows(payload, pool, c, chosen),
            hint: payloadHint(payload),
          });
        if (picked) { crit.cards = picked; renderNeow(); renderCards(); }
      };

      row.appendChild(field);

      if (crit.cards.length) {
        const draws = `${payload.draws} draw${payload.draws === 1 ? '' : 's'}`;
        const cost = el('div', 'branch span');
        cost.append(
          el('span', 'branch-tag', 'Takes it'),
          el('span', null, `moves their fight card rewards ${draws} along, and is set for you `
            + 'under Fight card rewards'));
        row.appendChild(cost);
      }
    } else if (chosen) {
      crit.cards = [];
    }

    // The options that hand over relics rather than cards: a capsule pulls from that player's
    // own bag, Neow's Bones deals two of Neow's own options and adds a curse.
    const relicPayload = chosen && neowRelicPayload(chosen.slug);
    if (relicPayload) {
      const groups = relicPayloadGroups(crit, relicPayload.kind);
      const pool = groups.flatMap(g => g.items);
      crit.relics = (crit.relics ?? []).filter(slug => pool.some(r => r.slug === slug));
      crit.curse = crit.curse ?? '';

      const field = el('button', 'relic-field card-field span');
      field.type = 'button';
      field.disabled = pool.length === 0;

      if (!crit.relics.length) {
        const ready = slotsOfRow(crit).every(i => state.characters[i]);
        field.appendChild(anyIcon(28));
        field.appendChild(el('span', 'name',
          pool.length ? 'Any relic'
          : !ready ? 'Pick a character first'
          : 'No relic every player could be given'));
      } else {
        const list = el('span', 'picks');
        for (const slug of crit.relics) {
          const name = relicNames.get(slug) ?? slug;
          const chip = el('span', 'pick');
          chip.appendChild(iconFor(slug, name, 20, 'relic'));
          chip.appendChild(el('span', null, name));
          list.appendChild(withTip(chip, slug, name, 'relic'));
        }
        field.appendChild(list);
        const clear = el('span', 'clear', '×');
        clear.dataset.clear = '1';
        clear.title = 'Clear';
        field.appendChild(clear);
      }

      field.onclick = async e => {
        if (e.target.dataset.clear) { crit.relics = []; renderNeow(); renderCards(); return; }
        const picked = await openPicker(`${chosen.name} hands over…`, groups, 'relic', {
          max: relicPayload.relics,
          initial: crit.relics,
          ordered: false,
          unique: true,
          itemFor: slug => pool.find(r => r.slug === slug),
          hint: relicPayload.kind === 'bones'
            ? 'Neow’s Bones hands over two of Neow’s own options. Name one or both. Close this '
              + 'when you have the ones you want.'
            : relicPayload.relics === 1
              ? 'The relic it pulls from the front of that player’s own bag. Close this when you have it.'
              : 'Both relics it pulls from the front of that player’s own bag, in either order. '
                + 'Name one or both. Close this when you have the ones you want.',
        });
        if (picked) { crit.relics = picked; renderNeow(); renderCards(); }
      };
      row.appendChild(field);

      if (relicPayload.kind === 'bones') {
        // A field and a picker with the curses' own art, like every other choice here.
        const curses = catalog.bonesCurses ?? [];
        const curseField = el('button', 'relic-field card-field span');
        curseField.type = 'button';
        const current = curses.find(c => c.slug === crit.curse);
        if (!current) {
          curseField.appendChild(anyIcon(28));
          curseField.appendChild(el('span', 'name', 'Any curse'));
        } else {
          const icon = iconFor(current.slug, current.name, 28, 'card');
          curseField.appendChild(withTip(icon, current.slug, current.name, 'card'));
          curseField.appendChild(el('span', 'name', current.name));
          const clear = el('span', 'clear', '×');
          clear.dataset.clear = '1';
          clear.title = 'Clear';
          curseField.appendChild(clear);
        }
        curseField.onclick = async e => {
          if (e.target.dataset.clear) { crit.curse = ''; renderNeow(); return; }
          const picked = await openPicker('Neow’s Bones adds the curse…',
            [{ title: 'Curse', items: curses }], 'card');
          if (!picked) return;
          crit.curse = picked.slug;
          renderNeow();
        };
        row.appendChild(curseField);

      }
    } else if (chosen) {
      crit.relics = [];
      crit.curse = '';
    }

    const note = chosen && BRANCH_NOTE[chosen.group];
    if (note) {
      const branch = el('div', 'branch span' + (chosen.group === 'curse' ? ' is-curse' : ''));
      branch.append(el('span', 'branch-tag', note[0]), el('span', null, note[1]));
      row.appendChild(branch);
    }

    box.appendChild(row);
  });
}

function renderAct1() {
  const forced = soloForcedMap(1);
  const hint = $('#act1Hint');
  hint.hidden = !forced;
  if (forced) {
    // Nothing to choose: the game decides this one before it rolls, so the control states it.
    state.act1 = 'any';
    mount('#act1', [{ label: forced, value: 'any' }], 'any', () => {});
    const box = $('#act1').firstElementChild;
    box.disabled = true;
    box.title = `Solo runs on this profile always start on ${forced}.`;
    hint.textContent = `Solo runs on this profile always start on ${forced}. The game hands you an act `
      + 'you have never played before it rolls, so the other map is only possible once you have '
      + `played ${forced}.`;
    return;
  }
  mount('#act1',
    [{ label: 'Either', value: 'any' }, ...catalog.act1Maps.map(m => ({ label: m, value: m }))],
    state.act1,
    v => {
      state.act1 = v;
      renderAct1();
      // Act 1's two maps share neither bosses nor most events, so pinning one makes the
      // other's content unreachable. Drop what just became impossible and redraw both panels.
      pruneForMap();
      renderBosses();
      renderEvents();
    });
}

$('#addNeow').onclick = () => {
  state.neow.push({ relic: '', require: 'any', cards: [], relics: [], curse: '' });
  renderNeow();
};

$('#addAncient').onclick = () => {
  // The first Ancient that can still share a run with the existing rows.
  const fits = catalog.ancients.find(a => ancientsFit([...state.ancients.map(x => x.ancient), a.id]));
  if (!fits) return;
  state.ancients.push({ ancient: fits.id, relic: '', require: 'any' });
  renderAncients();
};

$('#addEvent').onclick = () => {
  state.events.push({ act: 1, event: '', within: 3 });
  renderEvents();
};

$('#addBoss').onclick = () => {
  state.bosses.push({ act: catalog.actContent.length, boss: '', exclude: false });
  renderBosses();
};

/**
 * Ascension only ever touches one draw, but that draw is a whole extra boss, so the control
 * lives with the lobby rather than beside the bosses: it describes the run you are setting up.
 */
function renderAscension() {
  mount('#ascension',
    Array.from({ length: MAX_ASCENSION + 1 }, (_, i) => ({ label: i === 0 ? 'None' : `A${i}`, value: i })),
    state.ascension,
    v => {
      state.ascension = v;
      renderAscension();
      // The number of boss slots on the final act just changed, so a row that was blocked
      // from excluding may now be free to, or the other way round.
      renderBosses();
      // Which fights can roll a rare depends on it too, so card picks are re-checked.
      renderCards();
      syncAscensionHint();
    });
  syncAscensionHint();
}

function syncAscensionHint() {
  // Two levels matter and they matter for different things, which is why this is not simply
  // "set 10 or ignore it". Saying so at every level is cheaper than a user working out which of
  // the two their search happens to depend on.
  const ADVICE = ' Simplest is to set the ascension you will actually play.';

  $('#ascensionHint').textContent = state.ascension >= DOUBLE_BOSS
    ? 'Double Boss: the final act has two. It is the last draw generation makes, so nothing else '
      + 'about the run changes. Being at 7 or above, the card rarity odds are tightened too.'
    : state.ascension >= SCARCITY
      ? 'Ascension 7 tightens the card rarity odds, which moves every card reward from the second '
        + 'fight on. Ascension 10 would also give the final act a second boss.' + ADVICE
      : 'Two levels change what a seed gives you: Ascension 7 tightens the card rarity odds from '
        + 'the second fight on, and Ascension 10 gives the final act a second boss. Any ascension '
        + 'at all also puts more elites on the act maps, so rooms on Map Visual move from A1.'
        + ADVICE;
}

$('#start').oninput = () => { startIsUserSet = $('#start').value.trim() !== ''; };

$('#form').onsubmit = e => {
  e.preventDefault();
  if (stream) { stopSearch('Cancelled.'); return; }
  startSearch();
};

async function inspect() {
  const seed = $('#inspectSeed').value.trim();
  if (!seed) return;
  stopSearch('');

  const q = withBranch(new URLSearchParams({ seed, players: state.players }));
  if (charactersReady()) q.set('characters', state.characters.join(','));
  if (state.ascension > 0) q.set('ascension', state.ascension);
  // Inspecting a seed reads the same lobby a search would have run against, imports included.
  state.epochs.forEach((e, i) => { if (e) q.append('epochs', `${i + 1}:${e.code}`); });

  // The other two INPUTS to generation, as opposed to the criteria around them. A criterion is
  // a filter and has nothing to do here, since the seed already exists and we are only reporting
  // what it produces. These two change what it produces, so leaving them out gives the wrong
  // card rewards and the wrong chests to somebody inspecting the run they are actually playing.
  // Unlike a search, nothing is derived server-side here, so every pick is sent including one a
  // Neow requirement settled.
  state.neowPicks.forEach((slug, i) => { if (slug) q.append('pick', `${i + 1}:${slug}`); });
  if (state.extraChests > 0) q.set('extraChests', state.extraChests);
  if (state.specializedOn) q.append('modifier', 'specialized');
  appendAllStar(q);
  appendDraft(q);
  appendOtherModifiers(q);

  const out = $('#out');
  out.replaceChildren();
  setBusy(true, 'Looking up…');

  lastQuery = { kind: 'inspect', text: q.toString() };

  const res = await fetch('/api/explain?' + q);
  const body = await res.json();
  setBusy(false, '');

  if (!res.ok) { out.appendChild(el('div', 'err', body.error)); return; }
  out.appendChild(renderHit(body));
  if (!charactersReady())
    out.appendChild(el('div', 'hint', 'Pick a character for every player to see Acts 2 and 3.'));
}

$('#inspectGo').onclick = inspect;
$('#clear').onclick = resetAll;
$('#inspectSeed').onkeydown = e => { if (e.key === 'Enter') { e.preventDefault(); inspect(); } };

// ---- Boot ----------------------------------------------------------------------------------

/**
 * Fetches one branch's catalog and files everything in it. The pickers all read `catalog`, so
 * after this a redraw shows that branch's characters, cards, relics, events and bosses.
 *
 * Nothing filed here is cleared first. The indexes hold art and names keyed by slug, which are
 * the install's rather than the branch's, so an entry only the other branch uses is harmless.
 */
async function loadCatalog(branch) {
  const q = new URLSearchParams();
  if (branch) q.set('branch', branch);
  catalog = await (await fetch('/api/catalog?' + q)).json();
  state.branch = catalog.branch;

  const note = (r, kind = 'relic') => {
    if (r.hasArt) artIndex.set(key(kind, r.slug), true);
    if (r.description || r.note)
      textIndex.set(key(kind, r.slug), { description: r.description, note: r.note });
  };
  // Not `list.forEach(note)`: forEach hands the callback the index as a second argument, which
  // would land in `kind` and file every relic under "0:", "1:", … where nothing looks for it.
  for (const list of [catalog.neowCurses, catalog.neowPositives, catalog.neowCoinFlip])
    for (const r of list) { note(r); relicNames.set(r.slug, r.name); }
  for (const a of catalog.ancients) for (const r of a.relics) note(r);

  // Card pools overlap heavily between characters, so these all write the same entries more
  // than once. Cheaper than de-duplicating, and the last write is identical to the first.
  for (const pool of catalog.cardPools)
    for (const c of pool.cards) { note(c, 'card'); cardNames.set(c.slug, c.name); }

  // The colourless pool is its own list rather than a sixth entry of cardPools, because it
  // belongs to no character, so it needs registering too or All Star's picker falls back to
  // monograms for every card while the server was serving art all along.
  for (const c of catalog.colorlessPool ?? []) { note(c, 'card'); cardNames.set(c.slug, c.name); }

  // What a capsule can pull and the curses Neow's Bones can add, which no list above covers:
  // most capsule relics are in the chest pool, but a character's own are not.
  for (const r of catalog.capsuleRelics ?? []) { note(r); relicNames.set(r.slug, r.name); }
  for (const c of catalog.bonesCurses ?? []) { note(c, 'card'); cardNames.set(c.slug, c.name); }

  for (const c of catalog.characters) note(c, 'character');

  // The Ancients themselves, as opposed to the relics they offer (filed above). Comes as its
  // own list rather than off catalog.ancients because it also covers Neow, which opens Act 1
  // but has no searchable offer and so is not in that list.
  for (const slug of catalog.ancientArtSlugs ?? []) artIndex.set(key('ancient', slug), true);

  // Events, likewise a flat list: an event that both Act 1 maps carry is one illustration.
  for (const slug of catalog.eventArtSlugs ?? []) artIndex.set(key('event', slug), true);
  for (const slug of catalog.bossArtSlugs ?? []) artIndex.set(key('boss', slug), true);

  // Their arrival text, which arrives on the events themselves rather than in a list of its own.
  // An event in two acts is filed twice with the same value, as the card pools are.
  for (const a of catalog.actContent)
    for (const e of a.events) note(e, 'event');

  // Shop and chest relics live in the same art and text tables as Neow's, so they file under
  // 'relic'. The two pools are disjoint by rarity, so neither overwrites the other.
  for (const r of [...catalog.shopRelics, ...catalog.chestRelics]) {
    note(r);
    relicNames.set(r.slug, r.name);
  }

  MAX_FIGHT = catalog.maxFight || MAX_FIGHT;

  // The tool's own version sits first because it is the one the user can act on: the update
  // button compares exactly this number against GitHub. It comes off the catalog rather than
  // that check, so it is on screen without anything having left the machine.
  $('#meta').textContent =
    `v${String(catalog.appVersion).replace(/^v/, '')} · game ${catalog.gameVersion} · art: ${catalog.assetStatus}`;

  // A patched or modded game produces output that still looks plausible and is no longer true.
  // It goes at the top of the results rather than in a tooltip, because it is the one failure
  // mode a user has no way of noticing on their own. Only sent for the installed branch, since
  // the other branch's build is not on this machine to drift.
  const box = $('#drift');
  box.replaceChildren();
  box.hidden = !catalog.driftWarning;
  for (const line of (catalog.driftWarning ?? '').split('\n').filter(Boolean))
    box.appendChild(el('div', null, line));

  renderBranch();
}

/** The two branch buttons, each with the build it predicts under its name. */
function renderBranch() {
  const box = $('#branch');
  box.replaceChildren();
  for (const b of catalog.branches ?? []) {
    const btn = el('button');
    btn.type = 'button';
    btn.setAttribute('aria-pressed', String(b.slug === state.branch));
    btn.title = b.installed
      ? `Predict for ${b.label} ${b.version}, the branch Steam has installed`
      : `Predict for ${b.label} ${b.version}. Steam has the other branch installed, so art and text come from that one`;
    btn.appendChild(el('span', null, b.label));
    btn.appendChild(el('span', 'branch-ver', b.version + (b.installed ? ' (installed)' : '')));
    btn.onclick = () => switchBranch(b.slug);
    box.appendChild(btn);
  }
}

/**
 * Points the whole page at another branch: its catalog, its forced solo acts, and every panel
 * redrawn. Whatever the new branch cannot offer (the Fool on main, a card only the beta has) is
 * dropped by the panels, as a preset load does, and the status line says how much went.
 */
async function switchBranch(slug) {
  if (slug === state.branch) return;
  stopSearch('');
  const asked = countCriteria(state);
  try {
    await loadCatalog(slug);
  } catch {
    setBusy(false, 'Could not reach the local server.');
    return;
  }
  dropUnknownCharacters();
  loadProfile();
  renderCriteria();
  const lost = asked - countCriteria(state);
  const b = catalog.branches.find(x => x.slug === state.branch);
  setBusy(false, `Predicting for ${b.label} (${b.version}).`
    + (lost > 0
      ? ` ${lost} ${lost === 1 ? 'criterion' : 'criteria'} did not exist on this branch and ${lost === 1 ? 'was' : 'were'} dropped.`
      : ''));
}

/**
 * Blanks any player slot or CharacterCards tickbox naming a character this branch lacks, so the
 * picker asks again rather than showing a choice it cannot make.
 */
function dropUnknownCharacters() {
  const known = new Set(catalog.characters.map(c => c.name));
  state.characters = state.characters.map(c => (known.has(c) ? c : ''));
  state.charCards = (state.charCards ?? []).filter(c => known.has(c));
}

/**
 * Reads the local profile for the selected branch. The server already generates against it, so
 * this is only to put it on screen, plus the act a solo run is handed, which is per branch.
 */
function loadProfile() {
  // A partial unlock is worth stating unprompted: it changes the answers, and a user who does
  // not know we read it has no reason to trust them.
  fetch('/api/profile?' + withBranch(new URLSearchParams())).then(r => r.json()).then(p => {
    myProfile = p;
    renderEpochSlots();
    // The forced solo map is only known once the profile has been read.
    renderAct1();
    pruneForMap();
    renderBosses();
    renderEvents();
    const meta = $('#meta');
    if (!p.found) { meta.textContent += ' · no save found, assuming all unlocked'; return; }
    meta.textContent += p.fullyUnlocked
      ? ' · save: all unlocked'
      : ` · save: ${p.revealedEpochs}/${p.totalEpochs} epochs`;
  }).catch(() => {});
}

(async function boot() {
  // No branch asked for: the server answers with the one Steam has installed.
  await loadCatalog(null);
  loadProfile();
  renderCriteria();
})();

/**
 * Syncs the player-count buttons to `state.players`.
 *
 * Its own function because the count lives in two places, `state` and the pressed button, and
 * three things set it: the buttons themselves, syncing from a run, and Clear. Clear used to be
 * the one that did not, since it only calls renderCriteria — leaving four players lit above a
 * lobby that had been reset to two.
 */
function renderPlayers() {
  for (const b of $('#players').children)
    b.setAttribute('aria-pressed', String(+b.dataset.n === state.players));
  // A solo run has nobody else's unlocks to bring in.
  $('#epochBtn').closest('.row').hidden = state.players === 1;
}

/**
 * Redraws every panel from `state`. Boot and Clear both go through here, so a criterion added
 * later cannot end up rendered on load but missed on reset.
 */
function renderCriteria() {
  renderPlayers();
  // Truncated rather than preserved: an import belongs to a lobby slot, and dropping from four
  // players to two does not leave P3's account attached to anybody.
  state.epochs.length = state.players;
  renderEpochButton();
  renderAct1();
  renderCharacters();
  renderAscension();
  renderBosses();
  renderEvents();
  renderAncients();
  renderShops();
  renderChests();
  // No relic is preselected, and the panel starts with no rows at all. Silken Tress used to be
  // preselected, as a leftover from when the Neow relic was the only criterion there was; it
  // now reads as a filter the user did not ask for.
  renderNeow();
}

/**
 * Back to a blank search. Also clears the scan settings and the results, because a Clear that
 * left a previous run's hits on screen next to empty criteria would read as the criteria having
 * produced them.
 */
function resetAll() {
  stopSearch('');
  state = { ...defaultState(), branch: state.branch };

  $('#results').value = '25';
  $('#count').value = '5000000';
  $('#start').value = '';
  startIsUserSet = false;
  $('#inspectSeed').value = '';

  renderCriteria();

  const out = $('#out');
  out.replaceChildren();
  const empty = el('div', 'empty');
  empty.appendChild(el('span', null, 'Set what you want, then hit '));
  empty.appendChild(el('b', null, 'Search'));
  empty.appendChild(el('span', null, '.'));
  out.appendChild(empty);
}

// ---- Saved searches --------------------------------------------------------------------------
//
// A preset is the whole criteria state written to a JSON file in the user's own data directory.
// Saving is `state` as it stands; loading is that object put back and every panel redrawn, which
// is the same path Clear already takes.
//
// Two dialogs, not one. Naming a new preset and picking an old one look like the same subject but
// are not the same act: one wants a text field and nothing else, the other a list. Together they
// made a box where Save was its third control and the name field sat above a list it had no
// relationship with.
//
// The thing that needs care is not saving or loading, it is loading a preset that no longer fits.
// Slugs can retire across a game patch, and a lobby saved with four players names slots a
// two-player lobby does not have. Every panel already drops what it cannot show, quietly, which
// is right while you are editing and wrong when a file was supposed to restore something. So the
// load counts what it had to drop and says so.

/** Where the server keeps presets, learned from the list call and shown in both dialogs. */
let presetDirectory = '';

/** Asks the server where presets live and what is in there, and paints both dialogs' footers. */
async function refreshPresets() {
  let data;
  try {
    data = await (await fetch('/api/presets')).json();
  } catch {
    return null;
  }

  presetDirectory = data.directory ?? '';
  for (const node of document.querySelectorAll('[data-preset-path]'))
    node.textContent = presetDirectory;

  const note = data.overridden
    ? `Set by ${data.overrideVariable}. Unset it to go back to the default location.`
    : 'Outside the app folder on purpose, so a new build of the seed finder leaves them alone. '
      + `Set ${data.overrideVariable} to keep them somewhere else.`;
  for (const node of document.querySelectorAll('[data-preset-path-hint]')) node.textContent = note;

  return data;
}

/** The Save dialog: a name, a button, and where it went. Nothing else. */
async function openSaveSheet() {
  setHint('#presetSaveHint', '');
  $('#presetName').value = '';
  $('#saveSheet').showModal();
  $('#presetName').focus();
  await refreshPresets();
}

/**
 * The Load dialog: what is saved, and the option to drop one.
 *
 * Filled BEFORE it is shown. A <dialog> centres itself on its own size, so opening it empty and
 * then dropping a list into it made the box appear small, jump to its real size and re-centre,
 * which reads as the window flashing. The list comes off a local file read, so waiting for it
 * costs nothing a user can perceive; a re-open after a delete repaints in place, where a resize
 * is the honest thing to show because a row really did go.
 */
async function openLoadSheet() {
  const list = $('#presetList');
  const data = await refreshPresets();

  if (!data) {
    list.replaceChildren(el('div', 'empty', 'Could not read your presets folder.'));
    if (!$('#loadSheet').open) $('#loadSheet').showModal();
    return;
  }

  const rows = data.presets ?? [];
  if (rows.length === 0) {
    list.replaceChildren(el('div', 'empty', 'Nothing saved yet. Set up a search, then use Save.'));
    if (!$('#loadSheet').open) $('#loadSheet').showModal();
    return;
  }

  list.replaceChildren();
  for (const row of rows) {
    const item = el('div', 'preset-row');

    const main = el('button', 'preset-load');
    main.type = 'button';
    main.appendChild(el('span', 'preset-name', row.name));

    // The game version is only worth mentioning when it differs from the one running now,
    // because that is the case where a criterion might no longer resolve.
    const when = new Date(row.savedAt);
    const meta = [when.toLocaleDateString(), when.toLocaleTimeString([], { timeStyle: 'short' })];
    if (row.gameVersion && row.gameVersion !== catalog.gameVersion)
      meta.push(`saved on game ${row.gameVersion}`);
    main.appendChild(el('span', 'preset-meta', meta.join(' · ')));
    main.onclick = () => loadPreset(row.name);

    const del = el('button', 'icon-btn preset-del', 'Delete');
    del.type = 'button';
    del.title = `Delete "${row.name}"`;
    del.onclick = async () => {
      await fetch(`/api/presets/${encodeURIComponent(row.name)}`, { method: 'DELETE' });
      await openLoadSheet();
    };

    item.appendChild(main);
    item.appendChild(del);
    list.appendChild(item);
  }

  if (!$('#loadSheet').open) $('#loadSheet').showModal();
}

async function savePreset() {
  const name = $('#presetName').value.trim();
  if (!name) {
    setHint('#presetSaveHint', 'Give it a name first.');
    $('#presetName').focus();
    return;
  }

  // Scan settings are left out on purpose. How far to scan and where to start are about running a
  // search, not about what you are looking for, and a saved start index would make every load
  // resume from the same place.
  const res = await fetch('/api/presets', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name, state }),
  });

  if (!res.ok) {
    let msg = 'Could not save that.';
    try { msg = (await res.json()).error ?? msg; } catch { /* not JSON, keep the default */ }
    setHint('#presetSaveHint', msg);
    return;
  }

  // Confirmed here rather than in the status bar behind the dialog, because the dialog stays
  // open: a confirmation you have to close the box to read is not a confirmation.
  setHint('#presetSaveHint', `Saved as "${name}". Bring it back from the Load button.`);
  $('#presetName').value = '';
  $('#presetName').focus();
}

/**
 * Puts a saved search back.
 *
 * Merged onto a fresh default rather than assigned, so a preset written before a criterion existed
 * still loads: the missing key keeps its default instead of becoming undefined and breaking the
 * panel that reads it.
 */
async function loadPreset(name) {
  let preset;
  try {
    const res = await fetch(`/api/presets/${encodeURIComponent(name)}`);
    if (!res.ok) throw new Error();
    preset = await res.json();
  } catch {
    $('#presetList').replaceChildren(el('div', 'empty', `Could not read "${name}".`));
    return;
  }

  stopSearch('');
  // A preset from before branches existed names none, and keeps whichever one is selected.
  state = { ...defaultState(), branch: state.branch, ...(preset.state ?? {}) };
  if (!catalog.branches.some(b => b.slug === state.branch)) state.branch = catalog.branch;

  // What the preset asked for, before the panels get a chance to drop anything.
  const asked = countCriteria(state);
  if (state.branch !== catalog.branch) {
    try {
      await loadCatalog(state.branch);
    } catch {
      state.branch = catalog.branch;
      setBusy(false, 'Could not reach the local server.');
      return;
    }
    loadProfile();
  }
  dropUnknownCharacters();
  renderCriteria();
  const kept = countCriteria(state);

  $('#loadSheet').close();

  const lost = asked - kept;
  const where = preset.gameVersion && preset.gameVersion !== catalog.gameVersion
    ? ` It was saved on game ${preset.gameVersion} and you are on ${catalog.gameVersion}.`
    : '';

  setBusy(false, lost > 0
    ? `Loaded "${name}", but ${lost} ${lost === 1 ? 'criterion' : 'criteria'} no longer fit this `
      + `lobby and ${lost === 1 ? 'was' : 'were'} dropped.${where}`
    : `Loaded "${name}".`);
}

/**
 * How many criteria a state holds, counting only rows that actually name something.
 *
 * Used either side of a redraw to notice what the panels dropped. Deliberately counts the same way
 * for both, so the difference means "this did not survive" and nothing else.
 */
function countCriteria(s) {
  const named = list => (list ?? []).filter(Boolean).length;
  return named(s.neow?.filter(n => n.relic))
    + named(s.ancients?.filter(a => a.ancient))
    + named(s.bosses?.filter(b => b.boss))
    + named(s.events?.filter(e => e.event))
    + named(s.shops?.filter(x => x.relic))
    + named(s.chests?.filter(c => c.relic))
    + (s.cards ?? []).reduce((n, c) => n + named(c?.picks), 0)
    + named(s.specialized?.map(x => x?.card).filter(Boolean))
    + (s.allStar ?? []).reduce((n, a) => n + named(a), 0)
    + (s.draft ?? []).reduce((n, d) => n + named(d), 0)
    + named(s.charCards);
}

$('#savePreset').onclick = openSaveSheet;
$('#loadPreset').onclick = openLoadSheet;
$('#presetSaveGo').onclick = savePreset;
$('#presetName').addEventListener('keydown', e => { if (e.key === 'Enter') savePreset(); });

for (const [btn, sheet] of [['#saveClose', '#saveSheet'], ['#loadClose', '#loadSheet']]) {
  $(btn).onclick = () => $(sheet).close();
  $(sheet).addEventListener('click', e => { if (e.target === $(sheet)) $(sheet).close(); });
}

// Both dialogs carry one, so this is delegated rather than bound to an id.
document.addEventListener('click', async e => {
  const btn = e.target.closest?.('[data-copy-path]');
  if (!btn) return;
  try {
    await navigator.clipboard.writeText(presetDirectory);
    btn.textContent = 'Copied';
    setTimeout(() => { btn.textContent = 'Copy path'; }, 1200);
  } catch {
    // Clipboard refused, which browsers do outside a user gesture or over plain http in some
    // configurations. The path is on screen either way, so there is nothing to recover.
  }
});
