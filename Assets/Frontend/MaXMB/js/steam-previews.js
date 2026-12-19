import { call } from "./api.js";

// Preview choices belong to this XMB profile. Never turn an EXE or a third-party
// launcher URI into a Steam launch target by changing the library's SteamAppId.
const remembered = new Map();
const searches = new Map();
const announced = new Set();
const normalize = value => String(value || "").replace(/[™®©]/gu, "").normalize("NFKC")
  .toLowerCase().replace(/[^\p{L}\p{N}]+/gu, " ").trim();
const key = game => "ally.preview.v1." + game.libraryId;
export const isManualGame = game => !!game?.libraryId && game.id?.startsWith("manual-");

function saved(game) {
  let entry = remembered.get(key(game));
  if (!entry) {
    try { entry = JSON.parse(localStorage.getItem(key(game))); } catch {}
  }
  return entry?.title === game.title ? entry : null;
}

function remember(game, choice) {
  const entry = { title: game.title, ...choice };
  remembered.set(key(game), entry);
  try { localStorage.setItem(key(game), JSON.stringify(entry)); } catch {}
}

function lookup(term, refresh = false) {
  const cached = searches.get(term);
  if (!refresh && cached?.until > Date.now()) return cached.promise;
  const promise = call("steam_preview_search", { term });
  const entry = { promise, until: Date.now() + 3600000 };
  searches.set(term, entry);
  promise.catch(() => { entry.until = Date.now() + 60000; });
  return promise;
}

export async function manualPreviewId(game, active, notify) {
  const choice = saved(game);
  if (choice) return choice.appId;
  if (game.steamAppId) return game.steamAppId;
  const name = normalize(game.title);
  if (!name) return null;
  const rows = await lookup(game.title);
  if (!active()) return null;
  const exact = rows.filter(row => normalize(row.name) === name);
  if (exact.length === 1) {
    remember(game, exact[0]);
    return exact[0].appId;
  }
  if (rows.length && !announced.has(key(game))) {
    announced.add(key(game));
    notify("Choose a Steam preview in Game Options → Icon Preview.");
  }
  return null;
}

export async function choosePreview(xmb, game, term = game.title, refresh = false) {
  const level = xmb._level(), it = level.items[level.sel];
  const active = () => xmb._level() === level && level.items[level.sel] === it && !xmb._inGame && !xmb._launching;
  const close = () => { xmb.sideMenu.close(); xmb.overlay = null; };
  let cancelled = false;
  const cancel = () => { cancelled = true; close(); };
  xmb.overlay = xmb.sideMenu;
  xmb.sideMenu.open([{ id: "cancel", label: "Searching Steam…  Cancel" }], { title: "Searching Steam…" }, cancel, cancel);
  let rows = [], failed = false;
  try { rows = await lookup(term, refresh); } catch { failed = true; }
  if (cancelled || xmb.overlay !== xmb.sideMenu) return;
  close();
  if (!active()) return;
  const current = saved(game);
  const id = current ? current.appId : game.steamAppId;
  const options = rows.map(row => ({
    id: String(row.appId), label: (String(row.appId) === String(id) ? "✓ " : "") + row.name,
  }));
  options.push({ id: "search", label: "Search by Name…" }, { id: "off", label: "Use Static Cover" });
  const title = failed ? "Steam unavailable" : rows.length ? "Choose Icon Preview" : "No preview found";
  if (!rows.length) xmb._shotFeedback(title);
  xmb.overlay = xmb.sideMenu;
  xmb.sideMenu.open(options, { title }, option => {
    close();
    if (!option || !active()) return;
    if (option.id === "search") {
      xmb.overlay = xmb.textForm;
      const finish = () => { xmb.textForm.close(); xmb.overlay = null; };
      xmb.textForm.open({ title: "Find Steam Preview", fields: [{ key: "term", label: "Game name", value: term }], submit: "Search" },
        out => {
          finish();
          const query = String(out.term || "").trim();
          if (query && active()) choosePreview(xmb, game, query, true);
        }, finish);
      return;
    }
    const row = rows.find(r => String(r.appId) === option.id);
    remember(game, row || { appId: null });
    xmb._stopIconPreview();
    if (row && xmb._stillRevealed(it) && xmb.settings?.behavior?.steamIconPreviews !== false)
      xmb._steamIconPreview(it);
  }, close);
}
