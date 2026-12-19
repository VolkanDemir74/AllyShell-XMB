// Shared XMB confirmation surface. The owner controls its lifetime, including
// pausing/resuming media and what to do with an accepted choice.
export class Confirmation {
  constructor(audio) {
    this.audio = audio;
    this.el = document.createElement("section");
    this.el.className = "xmb-confirm";
    this.el.setAttribute("role", "dialog");
    this.el.setAttribute("aria-modal", "true");
    this.el.innerHTML = `<div class="confirm-content">
      <div class="confirm-message"><h2></h2><p aria-live="polite"></p>
        <nav class="confirm-opts"></nav></div></div><footer></footer>`;
    this.content = this.el.querySelector(".confirm-message");
    this.nav = this.el.querySelector("nav");
    this.footer = this.el.querySelector("footer");
  }

  show(host, { text, detail = "", options = [], sel = 0, onChoose, onBack,
               icon, meta = [], diamond, stock, user, hints = ["Onayla", "Geri"] }) {
    this.onChoose = onChoose;
    this.onBack = onBack;
    this.options = options;
    this.el.setAttribute("aria-label", text);
    const title = this.content.querySelector("h2");
    title.textContent = text;
    title.scrollTop = 0;
    this.content.querySelector("p").textContent = detail;
    this.el.querySelector("figure")?.remove();
    if (icon || meta.length) {
      const figure = document.createElement("figure");
      figure.classList.toggle("user-picture", !!user);
      if (icon) {
        const picture = document.createElement("span");
        picture.classList.toggle("current-user", !!diamond);
        const image = new Image();
        image.alt = "";
        image.src = icon;
        image.classList.toggle("stock-picture", !!stock);
        picture.append(image);
        figure.append(picture);
      }
      const caption = document.createElement("figcaption");
      caption.textContent = meta.join("\n");
      figure.append(caption);
      this.content.before(figure);
    }

    this.buttons = options.map(({ label }, i) => {
      const button = document.createElement("button");
      button.className = "confirm-opt";
      button.textContent = label;
      button.onpointermove = button.onfocus = () => this.select(i);
      button.onclick = () => { this.select(i); this.onInput("enter"); };
      return button;
    });
    this.nav.replaceChildren(...this.buttons);
    this.footer.replaceChildren();
    hints.forEach((label, i) => {
      if (!label) return;
      const button = document.createElement("button");
      button.dataset.key = i ? "B" : "A";
      button.tabIndex = -1;
      button.textContent = label;
      button.onclick = () => this.onInput(i ? "back" : "enter");
      this.footer.append(button);
    });
    this.select(sel);
    if (this.el.parentElement !== host) host.append(this.el);
    return this;
  }

  select(i) {
    this.index = i;
    this.buttons.forEach((button, n) => {
      button.classList.toggle("sel", n === i);
      button.setAttribute("aria-pressed", String(n === i));
    });
  }

  onInput(action) {
    if (action === "up" || action === "down") {
      const title = this.content.querySelector("h2");
      title.scrollBy(0, title.clientHeight * (action === "up" ? -.65 : .65));
    } else if (action === "left" || action === "right") {
      const i = this.index + (action === "left" ? -1 : 1);
      if (!this.buttons[i]) return;
      this.select(i);
      this.audio.play(action === "left" ? "cursor_up" : "cursor_down", .35);
    } else if (action === "enter") return this.onChoose?.(this.options[this.index]);
    else if (action === "back") return this.onBack?.();
  }

  yesNo(host, config, done) {
    const answer = yes => {
      this.audio.play(yes ? "enter" : "back", .5);
      done(yes);
    };
    return this.show(host, {
      ...config, options: [{ label: "Yes", id: "yes" }, { label: "No", id: "no" }],
      onChoose: choice => answer(choice.id === "yes"), onBack: () => answer(false)
    });
  }

  close() {
    this.el.remove();
    this.onChoose = this.onBack = null;
  }
}

// XMB overlays use the shared form host. Players supply their own layer instead.
export class Confirm extends Confirmation {
  constructor(audio) {
    super(audio);
    this.host = document.getElementById("form");
  }
  _openHost() {
    // A sign-in error can replace the form before its owner redraws it.
    this.host.replaceChildren(this.el);
    this.host.className = "form show confirmation-host";
    document.body.classList.add("menu-open");
  }
  open(text, options, onDone, onCancel, { icon } = {}) {
    this._openHost();
    this.show(this.host, { text, options, icon,
      onChoose: choice => { this.audio.play("ok", .6); onDone?.(choice); },
      onBack: () => { this.audio.play("back", .5); onCancel?.(); }
    });
  }
  openYesNo(config, done) {
    this._openHost();
    this.yesNo(this.host, { sel: 1, ...config }, done);
  }
  close() {
    super.close();
    this.host.className = "form";
    document.body.classList.remove("menu-open");
  }
}
