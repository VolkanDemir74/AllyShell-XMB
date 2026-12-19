import { call, listen } from "./api.js";

const megabytes = bytes => (bytes / 1_000_000).toLocaleString("tr-TR", { minimumFractionDigits: 1, maximumFractionDigits: 1 });

// The same overlay handles manual checks and the post-intro offer. Only a
// fresh confirmation can start the native installer.
export class UpdateMenu {
  constructor(xmb) {
    this.xmb = xmb;
    this.generation = 0;
    listen("update-progress", bytes => {
      if (this.state !== "download") return;
      this.progress(bytes);
      if (bytes === this.release.size)
        this.show("install", "Güncelleme paketi doğrulanıyor…", this.warning);
    });
  }

  progress(bytes) {
    const percent = Math.floor(bytes * 100 / this.release.size);
    this.bar.setAttribute("aria-valuenow", percent);
    this.bar.style.setProperty("--amount", percent + "%");
    this.bar.querySelector("span").textContent = `${megabytes(bytes)} / ${megabytes(this.release.size)} MB`;
    this.bar.querySelector("strong").textContent = `%${percent}`;
  }

  async check(automatic = false) {
    if (!automatic && this.xmb.overlay) return;
    const request = ++this.generation;
    if (!automatic) this.show("checking", "Güncellemeler kontrol ediliyor…", "GitHub Releases", ["Vazgeç"]);
    try {
      // A manual check can take over an automatic request already in flight.
      this.pending ??= call("update_check").finally(() => { this.pending = null; });
      const release = await this.pending;
      if (request !== this.generation) return;
      if (!release) {
        if (!automatic) this.show("done", "AllyShell güncel", `Yüklü sürüm: v${this.xmb.appInfo.version}`, ["Tamam"]);
        return;
      }
      this.offer(release, request, automatic);
    } catch {
      if (!automatic && request === this.generation)
        this.show("done", "Güncellemeler kontrol edilemedi", "Bağlantınızı kontrol edip daha sonra tekrar deneyin.", ["Tamam"]);
    }
  }

  offer(release, request, automatic) {
    const x = this.xmb;
    if (request !== this.generation) return;
    if (automatic && (document.hidden || !document.hasFocus() || x._inTray || x._youtubeActive ||
        x._busyWaitsForUser() || x._busy || x._actBusy ||
        document.body.matches(".in-game, .game-ambient, .video-open, .menu-open, .hud-off"))) {
      setTimeout(() => this.offer(release, request, true), 750);
      return;
    }
    this.release = release;
    const mb = megabytes(release.size);
    this.show("offer", "Yeni sürüm bulundu. Güncellemek ister misiniz?",
      `AllyShell v${x.appInfo.version}  →  v${release.version}   ·   ${mb} MB   ·   Kurulumdan sonra AllyShell yeniden başlayacak.`,
      ["Daha sonra", "Güncelle"]);
  }

  show(state, title, text, labels = []) {
    if (!this.el) {
      this.el = document.createElement("section");
      this.el.className = "ally-update";
      this.el.setAttribute("role", "dialog");
      this.el.setAttribute("aria-modal", "true");
      this.el.setAttribute("aria-labelledby", "update-title");
      this.el.innerHTML = `<header><img src="./assets/icons/theme/icon_update.png" alt="">Sistem Güncellemesi</header>
        <div><h2 id="update-title"></h2><p aria-live="polite"></p>
        <div class="update-meter" role="progressbar" aria-label="İndirme" aria-valuemin="0" aria-valuemax="100">
          <div class="update-track"><i></i></div><span></span><strong></strong>
        </div><nav></nav></div><footer></footer>`;
      this.notice = this.el.querySelector("p");
      this.bar = this.el.querySelector(".update-meter");
      document.body.append(this.el);
      this.xmb.overlay = this;
    }
    this.state = state;
    this.el.querySelector("h2").textContent = title;
    this.notice.textContent = text;
    this.bar.hidden = state !== "download" && state !== "install";
    this.el.classList.toggle("update-page", !this.bar.hidden);
    document.body.classList.toggle("updating-system", !this.bar.hidden);
    this.el.querySelector("footer").textContent = labels.length === 2
      ? "◀  ▶   Seç          A   Onayla          B   Geri" : labels.length && this.bar.hidden ? "A   Onayla          B   Geri" : "";
    this.buttons = labels.map((label, index) => {
      const button = document.createElement("button");
      button.textContent = label;
      button.onpointermove = () => this.select(index);
      button.onclick = () => { this.select(index); this.onInput("enter"); };
      return button;
    });
    const nav = this.el.querySelector("nav");
    nav.replaceChildren(...this.buttons);
    (this.bar.hidden ? this.bar.parentElement : this.el).append(nav);
    this.select(0);
  }

  select(index) {
    this.index = index;
    this.buttons.forEach((b, i) => b.classList.toggle("selected", i === index));
  }

  onInput(action) {
    if (!this.buttons.length) return;
    if (this.buttons.length === 2 && (action === "left" || action === "right")) {
      this.select(action === "right" ? 1 : 0);
      this.xmb.audio.play("cursor_down", 0.4);
      return;
    }
    if (action !== "back" && action !== "enter") return;
    if (this.state === "offer" && action === "enter" && this.index === 1) {
      this.xmb.audio.play("enter", 0.5);
      this.install();
    } else if (this.state === "download") {
      this.show("cancel", "İndirme iptal ediliyor…", "");
      call("update_cancel").catch(() => {});
    } else {
      this.xmb.audio.play("back", 0.5);
      this.close();
    }
  }

  close() {
    ++this.generation;
    document.body.classList.remove("updating-system");
    this.el.remove();
    this.el = this.state = null;
    if (this.xmb.overlay === this) this.xmb.overlay = null;
  }

  async install() {
    this.warning = "Cihazınızı kapatmayın.\nİşlem bitince AllyShell otomatik olarak yeniden başlayacak.";
    this.show("download", "Güncelleme verileri indiriliyor…", this.warning, ["İptal"]);
    this.progress(0);
    try {
      await call("update_install", { version: this.release.version });
    } catch {
      if (this.state === "cancel") this.close();
      else this.show("done", "Güncelleme yüklenemedi",
        "Bağlantınızı, boş alanı ve klasörün yazma iznini kontrol edin.", ["Tamam"]);
    }
  }
}
