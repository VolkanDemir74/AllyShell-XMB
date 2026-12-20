import { call } from "./api.js";

const store = "https://store.steampowered.com";
const minutes = 60_000;
const validId = id => /^[1-9]\d{0,9}$/.test(String(id));
const icons = { deals: "store.png", news: "tex_info.png", releases: "icon_game.png" };
const labels = { deals: "Steam Deals", news: "Game News", releases: "New Releases" };

function catalog(items, type) {
  return (items || []).filter(g => validId(g?.id) && Number(g.type ?? 0) === 0 && g.name).map(g => {
    const price = g.currency === "USD" && Number.isFinite(g.final_price)
      ? "$" + (g.final_price / 100).toFixed(2) : "";
    const discount = g.discount_percent > 0 ? "−" + g.discount_percent + "%" : "";
    return { type, id: g.id, title: g.name, detail: [discount, price].filter(Boolean).join("   "),
      expires: g.discount_expiration * 1000 || 0 };
  });
}

function link(row) {
  if (!validId(row?.id)) return store + "/news/";
  if (row.type === "news") return store + "/news/app/" + row.id +
    (/^\d+$/.test(row.gid) ? "/view/" + row.gid : "");
  return store + "/app/" + row.id + "/";
}

export class HomeFeed {
  constructor(xmb) {
    this.xmb = xmb;
    this.rows = [];
    this.index = 0;
  }

  items(ordered) {
    this.games = ordered.filter(g => validId(g.steamAppId) && g.id?.startsWith("steam-")).slice(0, 3);
    return [
      { kind: "action", act: "home_feature", title: "What's New", icon: { sys: "whatsnew.png" },
        panel: "featured", sub: "Steam" },
      ...["deals", "news"].map(type => ({ kind: "drill", title: labels[type], icon: { sys: icons[type] },
        feedType: type, childrenFn: () => { this.refresh(); return this.list(type); } }))
    ];
  }

  list(type) {
    const rows = this.available().filter(r => r.type === type);
    if (!rows.length) return [{ kind: "action", act: "home_link", title: labels[type],
      fallbackFor: type, sub: "Open in Steam", icon: { sys: icons[type] }, url: store + (type === "news" ? "/news/" : "/specials/") }];
    return rows.map(r => ({ kind: "action", act: "home_link", title: r.title, sub: r.detail,
      icon: { sys: icons[type] }, url: link(r) }));
  }

  available() {
    return this.rows.filter(r => validId(r.id) && (!r.expires || r.expires > Date.now()));
  }

  async refresh() {
    const games = this.games;
    const ids = games.map(g => String(g.steamAppId));
    const key = "ally-home-v1";
    const signature = ids.join(",");
    if (signature !== this.signature) {
      this.signature = signature;
      this.rows = [];
      this.next = 0;
      try {
        const saved = JSON.parse(localStorage.getItem(key));
        if (saved?.signature === signature && Array.isArray(saved.rows) && Date.now() - saved.time < 1440 * minutes) {
          this.rows = saved.rows;
          this.next = saved.time + 30 * minutes;
        }
      } catch { /* Storage may be disabled. */ }
    }
    if (Date.now() < this.next) return;
    this.next = Date.now() + 2 * minutes;
    try {
      const data = await call("steam_home", { apps: ids });
      if (this.signature !== signature) return;
      const deals = catalog(data.deals, "deals");
      const releases = catalog(data.releases, "releases");
      const news = (data.news || []).flatMap(({ id, items }) => {
        const item = items?.[0], game = games.find(g => String(g.steamAppId) === String(id));
        return game && item?.title ? [{ type: "news", id, gid: item.gid, title: item.title, detail: game.title }] : [];
      });
      if (!deals.length && !news.length && !releases.length) return;
      const previous = this.available();
      this.rows = [
        ...(data.deals ? deals : previous.filter(r => r.type === "deals")),
        ...news, ...previous.filter(r => r.type === "news" && data.news?.some(n => n.id === r.id && !n.items)),
        ...(data.releases ? releases : previous.filter(r => r.type === "releases"))
      ];
      this.next = Date.now() + 30 * minutes;
      this.redraw();
      localStorage.setItem(key, JSON.stringify({ signature, time: Date.now(), rows: this.rows }));
    } catch { /* Keep the last successful selection available offline. */ }
  }

  redraw() {
    const level = this.xmb._level();
    const item = level?.items[level.sel];
    if (item?.panel === "featured") this.xmb._refreshDetail();
    if (item?.fallbackFor && this.available().some(r => r.type === item.fallbackFor)) {
      level.items = this.list(item.fallbackFor);
      level.sel = 0;
      this.xmb._render();
      this.xmb._onSelect();
    }
  }

  stop() {
    clearInterval(this.timer);
    this.timer = null;
    this.current = null;
  }

  start() {
    this.index = 0;
    this.refresh();
    this.timer = setInterval(() => {
      if (document.hidden || this.xmb.overlay || this.xmb.inputSuspended || !document.hasFocus()) return;
      this.index++;
      this.refresh();
      this.redraw();
    }, 8000);
  }

  render(esc) {
    const rows = this.available();
    const slides = ["deals", "news", "releases"].flatMap(type => rows.filter(r => r.type === type).slice(0, 2));
    if (!slides.length) {
      this.current = null;
      return '<div class="dp-title">What’s New</div><div class="dp-body">Steam News</div>';
    }
    const index = this.index % slides.length;
    const row = this.current = slides[index];
    const art = "https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/" + row.id + "/header.jpg";
    return `<div class="dp-title">What's New</div>
      <div class="home-story"><div class="home-copy">
        <div class="home-source">${esc(labels[row.type])}</div>
        <div class="home-headline">${esc(row.title)}</div>
        <div class="home-price">${esc(row.detail)}</div>
      </div><div class="home-story-art" style="background-image:url('${art}')"></div></div>
      <div class="home-pages">${slides.map((_, i) => i === index ? "●" : "○").join("  ")}</div>`;
  }

  open() { return this.xmb._openWebApp(link(this.current)); }
}
