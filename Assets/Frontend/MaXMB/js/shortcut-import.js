import { call } from "./api.js";
import { Confirmation } from "./ui-confirm.js";

const example = JSON.stringify({
  name: "YouTube", target: "https://www.youtube.com", category: "tvvideo"
}, null, 2);
const kindLabels = {
  WebUrl: "Web sitesi", ChromeApp: "Web uygulaması", Uri: "Uygulama bağlantısı",
  Exe: "Program", Lnk: "Windows kısayolu"
};
const mediaLabels = {
  icon: "Simge", cover: "Kapak", verticalcover: "Dikey kapak", background: "Arka plan",
  logo: "Logo", preview: "Önizleme videosu", music: "Tema müziği"
};

export class ShortcutImportMenu {
  constructor(xmb) { this.xmb = xmb; }

  open() {
    if (this.xmb.overlay) return;
    this.xmb.overlay = this;
    document.body.classList.add("menu-open");
    this.el = document.createElement("section");
    this.el.className = "shortcut-import";
    this.el.setAttribute("role", "dialog");
    this.el.setAttribute("aria-modal", "true");
    this.el.setAttribute("aria-labelledby", "shortcut-title");
    this.el.innerHTML = `
      <header><span>JSON ile Kısayol Ekle</span><small></small></header>
      <div>
        <h2 id="shortcut-title"></h2>
        <p></p>
        <textarea aria-label="Kısayol JSON metni" autocorrect="off" autocomplete="off" spellcheck="false"></textarea>
        <ol hidden tabindex="-1" aria-label="Kısayol önizlemesi"></ol>
        <aside role="status"></aside>
      </div>
      <footer>
        <button data-action="square"><b>X</b> Panodan Yapıştır</button>
        <button data-action="enter"><b>A</b> <span></span></button>
        <button data-action="back"><b>B</b> <span></span></button>
      </footer>`;
    document.body.append(this.el);
    const find = s => this.el.querySelector(s);
    this.input = find("textarea");
    this.list = find("ol");
    this.notice = find("aside");
    this.input.placeholder = example;
    this.input.oninput = () => { this.notice.textContent = ""; };
    this.buttons = [...this.el.querySelectorAll("button")];
    for (const button of this.buttons) button.onclick = () => this.onInput(button.dataset.action);
    this.edit();
  }

  edit() {
    if (this.dialog) {
      this.el.prepend(this.dialog.el.querySelector("header"));
      this.el.querySelector("div").append(this.list, this.notice);
      this.dialog.close();
      this.dialog = null;
      this.el.hidden = false;
    }
    this.preview = null;
    this.el.querySelector("small").textContent = "1 / 2";
    this.el.querySelector("h2").textContent = "Kısayol JSON’unu yapıştır";
    this.el.querySelector("p").textContent = "En fazla 50 kısayol ekleyebilir, her biri için parametre ve medya belirtebilirsin.";
    this.list.hidden = true;
    this.input.hidden = false;
    this.buttons[1].querySelector("span").textContent = "Önizle";
    this.buttons[2].querySelector("span").textContent = "Geri";
    this.notice.textContent = "Ctrl+V ile yapıştır   ·   Ctrl+Enter ile önizle";
    this.input.focus();
  }

  review(preview) {
    this.preview = preview;
    this.el.querySelector("small").textContent = "2 / 2";
    const count = preview.rows.filter(r => !r.duplicate).length;
    const skipped = preview.rows.length - count;
    const text = count ? count + " kısayol eklenecek" : "Tüm kısayollar zaten mevcut";
    const hasArguments = preview.rows.some(r => r.arguments && !r.duplicate);
    const detail = (skipped ? skipped + " tekrar atlanacak. " : "") +
      (hasArguments ? "Program yolunu ve başlatma parametrelerini kontrol et." : "Yalnızca güvendiğin kısayolları ekle.");
    this.input.value = preview.json;
    this.el.hidden = true;
    const options = [{ label: "Düzenle", id: "back" }];
    if (count) options.unshift({ label: "Ekle", id: "save" });
    this.dialog = new Confirmation(this.xmb.audio).show(document.body, {
      text, detail, options,
      onChoose: choice => choice.id === "save" ? this.submit(false) : this.onInput("back"),
      onBack: () => this.onInput("back")
    });
    this.dialog.el.classList.add("shortcut-review");
    this.dialog.el.prepend(this.el.querySelector("header"));
    this.dialog.nav.before(this.list, this.notice);
    this.list.hidden = false;
    this.list.replaceChildren();
    const hidden = this.xmb._menuConfig()?.hiddenCategories || [];
    for (const row of preview.rows) {
      const li = document.createElement("li");
      const category = this.xmb._menuCategoryName(row.category);
      li.innerHTML = "<strong></strong><span></span><div></div><small></small>";
      li.querySelector("strong").textContent = row.name;
      li.querySelector("span").textContent = [row.duplicate ? "Atlanacak" : "", category,
        hidden.includes(row.category) ? "Gizli kategori" : "", kindLabels[row.kind]].filter(Boolean).join("  ·  ");
      li.querySelector("div").textContent = row.target;
      li.querySelector("small").textContent = row.description || "";
      const detail = (label, value) => {
        const line = document.createElement("div");
        line.className = "shortcut-detail";
        const title = document.createElement("b");
        title.textContent = label + "   ";
        line.append(title, value);
        li.append(line);
      };
      if (row.arguments) detail("Parametreler", row.arguments);
      for (const [key, url] of Object.entries(row.media)) detail(mediaLabels[key], url);
      li.classList.toggle("duplicate", row.duplicate);
      this.list.append(li);
    }
    this.list.scrollTop = 0;
    this.list.focus();
    this.notice.textContent = this.list.scrollHeight > this.list.clientHeight ? "▲  ▼   Listeyi kaydır" : "";
  }

  handleKeyDown(e) {
    if (e.isComposing) return true;
    const key = e.key;
    if (this.dialog && ["ArrowLeft", "ArrowRight"].includes(key)) {
      e.preventDefault();
      this.onInput(key === "ArrowLeft" ? "left" : "right");
    } else if (!this.dialog && key === "Enter" && e.target.tagName === "BUTTON") {
      e.preventDefault();
      if (!e.repeat) this.onInput(e.target.dataset.action);
    } else if (key === "Escape" || (key === "Enter" && (e.ctrlKey || this.preview))) {
      e.preventDefault();
      if (!e.repeat) this.onInput(key === "Escape" ? "back" : "enter");
    } else if (key === "Tab") {
      e.preventDefault();
      const fields = this.dialog ? this.dialog.buttons : [this.input, ...this.buttons];
      const index = fields.indexOf(document.activeElement);
      fields[(index + (e.shiftKey ? -1 : 1) + fields.length) % fields.length].focus();
    } else if (this.preview && ["ArrowUp", "ArrowDown"].includes(key)) {
      e.preventDefault();
      this.onInput(key === "ArrowUp" ? "up" : "down");
    }
    return true;
  }

  onWheel() { return true; } // keep native scrolling inside the text field and list

  async onInput(action) {
    if (this.busy) return;
    if (action === "back") {
      this.xmb.audio.play("cancel", .5);
      return this.preview ? this.edit() : this.close();
    }
    if (action === "up" || action === "down") {
      const field = this.preview ? this.list : this.input;
      field.scrollBy(0, field.clientHeight * .65 * (action === "up" ? -1 : 1));
      return;
    }
    if (this.dialog) return this.dialog.onInput(action);
    if (action === "square" || action === "enter") return this.submit(action === "square");
  }

  async submit(paste) {
    if (this.busy) return;
    this.busy = true;
    this.input.readOnly = true;
    this.notice.textContent = this.preview ? "Kaydediliyor…" : "Kontrol ediliyor…";
    try {
      if (!this.preview) {
        const result = await call("shortcut_preview", paste ? { fromClipboard: true } : { json: this.input.value });
        this.review(result);
        this.xmb.audio.play("enter", .5);
        return;
      }
      const added = await call("shortcut_import", { token: this.preview.token });
      this.xmb.audio.play("enter", .5);
      while (this.xmb.levels.length > 1) this.xmb.levels.pop();
      try {
        await this.xmb._menuItemsReload();
        this.xmb._shotFeedback(added ? added + " kısayol eklendi." : "Kısayollar zaten mevcut.");
      } catch {
        this.xmb._shotFeedback("Kayıt tamamlandı. Menüyü yenilemek için AllyShell’i yeniden aç.", "error");
      }
      this.close();
    } catch (err) {
      this.edit();
      this.xmb.audio.play("error", .5);
      this.notice.textContent = err.message || String(err);
    } finally {
      this.busy = false;
      this.input.readOnly = false;
    }
  }

  close() {
    this.dialog?.close();
    this.dialog = null;
    this.el.remove();
    this.xmb.overlay = null;
    document.body.classList.remove("menu-open");
  }
}
