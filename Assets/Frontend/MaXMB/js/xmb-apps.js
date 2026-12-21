import { call, assetUrl, bumpAsset } from "./api.js";
import { sysUrl } from "./themes.js";

const LAN_LOGO = "./assets/icons/system/lantern-brand.png";
const LAN_REPO = "https://github.com/VolkanDemir74/LANtern";
const LAN_DESC = "Aynı ağdaki Windows bilgisayarının fiziksel veya sanal ekranını tarayıcıda izle.";
const APP_COLUMNS = ["home", "photo", "music", "video", "tvvideo", "network"];

// Accept the address printed by the host as well as the bare IP. Only the
// viewer root is opened, never the administration panel or a supplied path.
export function lanternViewer(value) {
  const match = /^(?:http:\/\/)?(\d{1,3}(?:\.\d{1,3}){3})(?::(\d{1,5}))?\/?$/i.exec(String(value || "").trim());
  if (!match) return null;
  const ip = match[1].split(".").map(Number), port = Number(match[2] || 5000);
  if (ip.some(n => n > 255) || port < 1 || port > 65535) return null;
  return "http://" + ip.join(".") + ":" + port + "/";
}

export const AppMethods = {
  _appendApps(col) {
    const id = col.id;
    if (!APP_COLUMNS.includes(id)) return;
    const menu = this.settings?.menu || {};
    const location = (app, fallback) => {
      const saved = menu.appCategories?.[app];
      const category = APP_COLUMNS.includes(saved) ? saved : fallback;
      return app === "lantern" && menu.hiddenCategories?.includes(category) ? "home" : category;
    };
    if (id === location("inet_browser", "network")) col.items.push({
      kind: "action", act: "inet_browser", builtinApp: "inet_browser", title: "Internet Browser", icon: { sys: "icon_browser.png" }
    });
    if (id === location("inet_search", "network")) col.items.push({
      kind: "action", act: "inet_search", builtinApp: "inet_search", title: "Internet Search", icon: { sys: "icon_inet_search.png" }
    });
    if (id === location("youtube", "tvvideo")) col.items.push({
      kind: "action", act: "youtube", builtinApp: "youtube", title: "YouTube", sub: "Browse with your controller.",
      icon: { art: "./assets/icons/system/youtube.png", gameArt: true, plainLabel: true, artCls: "yt-art" }
    });
    if (id === location("lantern", "home")) col.items.push({
      kind: "action", act: "lantern", builtinApp: "lantern", title: "LANtern",
      sub: lanternViewer(menu.lanternAddress) ? LAN_DESC : "İlk bağlantı için sunucu IP adresini gir.",
      icon: { art: LAN_LOGO, gameArt: true, artCls: "shortcut-art" }
    });
    for (const row of col.items) {
      if (!row.builtinApp) continue;
      row.appArtId = "builtin-" + row.builtinApp;
      row.defaultIcon = row.icon;
      this._setAppArtwork(row, this._customMenuItems?.find(x => x.id === row.appArtId));
    }
    for (const entry of this._customMenuItems || []) {
      const category = String(entry.category || "network").toLowerCase();
      if (entry.isHidden || (category === "applications" ? "network" : category) !== id) continue;
      const fallback = ["tvvideo", "video", "music", "photo"].includes(id) ? col.icon : "icon_setting_item.png";
      const webYouTube = /^youtube$/i.test(entry.name) && /^https?:\/\/(www\.)?youtube\.com\/?$/i.test(entry.target);
      const row = { kind: "action", act: "menu_launch::" + entry.id,
        title: webYouTube ? entry.name + " (Web)" : entry.name, sub: entry.description || "",
        appArtId: entry.id, defaultIcon: { sys: fallback } };
      this._setAppArtwork(row, entry);
      col.items.push(row);
    }
  },

  _setAppArtwork(row, entry) {
    if (!row.builtinApp) row.customItem = entry;
    row.icon = row.defaultIcon;
    if (entry?.icon || entry?.preview) {
      row.icon = { gameArt: true, artCls: "shortcut-art",
        art: entry.icon ? assetUrl(entry.icon) : row.defaultIcon.art || sysUrl(row.defaultIcon.sys),
        preview: assetUrl(entry.preview) };
    }
    row.extra = entry && (entry.background || entry.preview || entry.music || entry.musicMediaId) ? entry : null;
  },

  _appArtworkRow(id) {
    if (!id) return null;
    for (const col of this.columns || []) {
      const row = col.items.find(it => it.appArtId === id);
      if (row) return row;
    }
    return null;
  },

  async _refreshAppArtwork(row) {
    const entries = await call("menu_items_list", { includeBuiltinArt: true });
    const entry = entries.find(x => x.id === row.appArtId);
    if (!entry) return this._shotFeedback("Uygulama bulunamadı.", "error");
    this._customMenuItems = entries;
    for (const key of ["icon", "background", "preview", "music"]) bumpAsset(entry[key]);
    this._setAppArtwork(row, entry);
    this._render();
    this._onSelect();
  },

  _appOptions(it) {
    const rows = [{ id: "open", label: "Aç" }];
    if (it.builtinApp === "youtube") rows.push({ id: "browser", label: "Tarayıcıda Aç" });
    if (it.builtinApp === "lantern") rows.push({ id: "ip", label: "IP Ayarı" });
    if (it.customItem) rows.push({ id: "edit", label: "Kısayolu Düzenle" });
    rows.push({ id: "artwork", label: "Artwork Management" });
    rows.push({ id: "move", label: "Kategori Değiştir" });
    if (it.builtinApp === "lantern") rows.push({ id: "about", label: "LANtern Hakkında" });
    const close = () => { this.sideMenu.close(); this.overlay = null; };
    this.overlay = this.sideMenu;
    this.sideMenu.open(rows, { title: it.title }, ({ id }) => {
      close();
      if (id === "edit") return this._editShortcut(it.customItem.id);
      if (id === "artwork") return this._artworkManagement({ folder: it.appArtId });
      if (id === "move") return this._pickAppCategory(it);
      if (id === "ip") return this._lanternAddress();
      if (id === "about") return this._lanternAbout();
      this._trackBusy(this._runAction(id === "browser" ? "youtube_browser" : it.act, it));
    }, close);
  },

  _pickAppCategory(it) {
    const from = it.game ? "game" : this.columns[this.selCat].id;
    const destinations = this.columns.filter(c => c.id !== from && (APP_COLUMNS.includes(c.id) ||
      (c.id === "game" && ["Exe", "Lnk"].includes(it.customItem?.kind))));
    if (!destinations.length) return this._shotFeedback("Taşınabilecek başka bir kategori görünür değil.");
    const close = () => { this.sideMenu.close(); this.overlay = null; };
    this.overlay = this.sideMenu;
    this.sideMenu.open(destinations.map(c => ({ id: c.id, label: c.label })), { title: "Kategori Değiştir" },
      choice => { close(); this._trackBusy(this._moveApp(it, choice.id)); }, close);
  },

  async _moveApp(it, category) {
    const id = it.customItem?.id || it.game?.libraryId;
    try {
      if (it.builtinApp) {
        const appCategories = { ...this._menuConfig().appCategories, [it.builtinApp]: category };
        await this._saveAppSettings({ appCategories });
      } else await call("menu_item_move", { id, category });
      await this._buildColumns({ reuseGames: !it.game && category !== "game" });
      const dest = this.columns.findIndex(c => c.id === category);
      if (dest < 0) throw new Error("Hedef kategori görünür değil.");
      const items = this.columns[dest].items;
      const matches = row => it.builtinApp ? row.builtinApp === it.builtinApp :
        row.customItem?.id === id || row.game?.libraryId === id;
      const sel = Math.max(0, items.findIndex(row => matches(row) || row.children?.some(matches)));
      this.selCat = dest;
      (this._colSel ||= {})[category] = sel;
      this.levels = [{ items, sel }];
      this._render();
      this._onSelect();
      this._shotFeedback(it.title + " → " + this.columns[dest].label);
    } catch (e) { this._shotFeedback(e.message || String(e), "error"); }
  },

  async _saveAppSettings(patch) {
    const menu = this._menuConfig();
    await call("save_settings", { settings: { ...this.settings, menu: { ...menu, ...patch } } });
    Object.assign(menu, patch);
  },

  _openLantern() {
    const url = lanternViewer(this._menuConfig().lanternAddress);
    return url ? this._openWebApp(url) : this._lanternAddress();
  },

  _lanternAddress(value = this._menuConfig().lanternAddress, invalid = false) {
    const close = () => { this.textForm.close(); this.overlay = null; };
    this.overlay = this.textForm;
    this.textForm.open({
      title: "LANtern • IP Ayarı",
      prompt: invalid ? "Geçersiz adres. Örnek: 192.168.1.20 veya 192.168.1.20:5000" :
        "LANtern sunucusunun IPv4 adresini gir. Varsayılan port 5000.",
      fields: [{ key: "address", label: "IP / Port", value: value || "", required: true }]
    }, out => {
      const url = lanternViewer(out.address);
      close();
      if (!url) return this._lanternAddress(out.address, true);
      this._trackBusy(this._saveAppSettings({ lanternAddress: url.slice(7, -1) }).then(() => {
        const row = this._level()?.items.find(item => item.builtinApp === "lantern");
        if (row) { row.sub = LAN_DESC; this._refreshDetail(); }
        return this._openWebApp(url);
      }).catch(e => this._shotFeedback(e.message || String(e), "error")));
    }, close);
  },

  _lanternAbout() {
    this.overlay = this.confirm;
    const close = () => { this.confirm.close(); this.overlay = null; };
    this.confirm.open("LANtern\n" + LAN_DESC + "\n\n" + LAN_REPO,
      [{ id: "back", label: "Geri" }, { id: "github", label: "GitHub’ı Aç" }],
      choice => { close(); if (choice.id === "github") this._trackBusy(this._openWebApp(LAN_REPO)); }, close,
      { icon: LAN_LOGO });
  }
};
