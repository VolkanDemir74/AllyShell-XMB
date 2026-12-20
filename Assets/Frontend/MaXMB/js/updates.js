import { Confirmation } from "./ui-confirm.js";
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
    this.show("offer", "Yeni bir sürüm bulundu. Şimdi güncellemek ister misiniz?",
      `AllyShell v${x.appInfo.version}  →  v${release.version}   ·   ${mb} MB\nKurulumdan sonra AllyShell yeniden başlayacak.`,
      ["Daha sonra", "Güncelle"]);
  }

  show(state, title, text, labels = []) {
    if (!this.dialog) {
      this.dialog = new Confirmation(this.xmb.audio);
      this.el = this.dialog.el;
      this.el.classList.add("ally-update", "update-page");
      const header = document.createElement("header");
      header.innerHTML = '<img src="./assets/icons/theme/icon_update.png" alt="">Sistem Güncellemesi';
      this.el.prepend(header);
      this.bar = document.createElement("div");
      this.bar.className = "update-meter";
      this.bar.setAttribute("role", "progressbar");
      this.bar.setAttribute("aria-label", "İndirme");
      this.bar.setAttribute("aria-valuemin", "0");
      this.bar.setAttribute("aria-valuemax", "100");
      this.bar.innerHTML = '<div class="update-track"><i></i></div><span></span><strong></strong>';
      this.dialog.content.append(this.bar);
      document.body.classList.add("updating-system");
      this.xmb.overlay = this;
      this.xmb.audio.updating = true;
      this.xmb._cancelSelectionMedia(true);
      this.xmb.audio.bg?.pause();
    }
    this.state = state;
    this.bar.hidden = state !== "download" && state !== "install";
    this.el.classList.toggle("update-progress", !this.bar.hidden);
    const offer = state === "offer";
    this.dialog.show(document.body, {
      text: title, detail: text,
      options: offer ? labels.map((label, id) => ({ label, id })) : [],
      hints: offer ? undefined : state === "done" ? [labels[0]] : [null, labels[0]],
      onChoose: choice => this.respond(choice?.id === 1),
      onBack: () => this.respond(false)
    });
  }

  onInput(action) { this.dialog?.onInput(action); }

  respond(accept) {
    if (this.state === "install" || this.state === "cancel") return;
    if (this.state === "offer" && accept) {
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
    this.dialog.close();
    this.dialog = this.el = this.state = null;
    this.xmb.audio.updating = false;
    if (this.xmb.overlay === this) {
      this.xmb.overlay = null;
      this.xmb._onSelect();
    }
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
