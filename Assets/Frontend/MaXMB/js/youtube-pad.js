// Loaded only in the dedicated YouTube view. Focus follows the page's own
// controls and links, including cards inserted as the page scrolls.
(() => {
  if (window !== top || !["www.youtube.com", "youtube.com", "consent.youtube.com", "consent.google.com"].includes(location.hostname)) return;
  let endFade;
  window.__allyFadeIn = () => {
    endFade?.();
    const playing = [...document.querySelectorAll("video,audio")].filter(m => !m.paused && !m.muted);
    if (!playing.length) return;
    const targets = playing.map(m => ({ media: m, volume: m.volume, last: m.volume }));
    const start = performance.now();
    let frame;
    const step = (finish = false) => {
      const t = finish ? 1 : Math.min(1, (performance.now() - start) / 1100);
      for (const item of targets) {
        // Leave any volume adjustment made during the fade in the user's hands.
        if (item.media.volume !== item.last) continue;
        item.media.volume = item.last = item.volume * t * t * (3 - 2 * t);
      }
      if (t < 1) frame = requestAnimationFrame(() => step());
      else endFade = null;
    };
    endFade = () => { cancelAnimationFrame(frame); step(true); };
    step();
  };
  window.addEventListener("pagehide", () => endFade?.());
  const links = 'a[href*="/watch?"],a[href*="/shorts/"],a[href*="/playlist?"]';
  const search = 'input[name="search_query"],input[type="search"]';
  const signIn = 'a[href^="https://accounts.google.com/"],a[href^="/signin"],a[href^="https://www.youtube.com/signin"]';
  const header = 'ytd-masthead,#masthead';
  const navigation = 'ytd-guide-entry-renderer a,ytd-mini-guide-entry-renderer a,[role="tab"],yt-chip-cloud-chip-renderer';
  const card = `:is(${links}):not(${navigation})`;
  const modal = () => [...document.querySelectorAll('dialog[open],[role="dialog"],[aria-modal="true"],tp-yt-paper-dialog')]
    .find(el => visible(el.getBoundingClientRect()));
  const visible = r => r.width > 8 && r.height > 8 && r.bottom > 0 && r.right > 0 && r.top < innerHeight && r.left < innerWidth;
  const onVideo = () => location.pathname === "/watch" || location.pathname.startsWith("/shorts/");
  const player = () => onVideo() && [...document.querySelectorAll("video")].find(v => visible(v.getBoundingClientRect()));
  let selected = null, ring, lastPage, lastDialog, userMoved = false, pointing = false;

  function paint() {
    if (!ring) {
      ring = document.createElement("div");
      ring.setAttribute("aria-hidden", "true");
      ring.style.cssText = "position:fixed;pointer-events:none;z-index:2147483647;outline:4px solid white;box-shadow:0 0 0 6px #157df5,0 4px 20px #0009;border-radius:12px";
      document.documentElement.append(ring);
    }
    const r = selected?.isConnected && selected.getBoundingClientRect();
    ring.hidden = pointing || !r || !visible(r) || selected.tagName === "VIDEO" || !!document.fullscreenElement;
    if (!ring.hidden) Object.assign(ring.style, { left: r.left + "px", top: r.top + "px", width: r.width + "px", height: r.height + "px" });
  }
  function choose(el, scroll = true) {
    selected = el;
    if (scroll && el) {
      const r = el.getBoundingClientRect();
      if (r.bottom > innerHeight - 12 || r.top < 70 || r.left < 0 || r.right > innerWidth)
        el.scrollIntoView({ block: "center", inline: "nearest", behavior: "instant" });
    }
    paint();
  }

  function items(dialog) {
    const scope = dialog || document;
    const consent = location.hostname.startsWith("consent.");
    const selector = dialog || consent ? 'button,a[href],[role="button"],input[type="submit"]' :
      [links, search, signIn, navigation, 'a[href^="/@"]', 'a[href^="/channel/"]'].join(",");
    const cards = new Map(), other = [];
    for (const el of scope.querySelectorAll(selector)) {
      const r = el.getBoundingClientRect();
      if (r.width < 10 || r.height < 10 || r.bottom < -innerHeight || r.top > 2 * innerHeight ||
          r.right <= 0 || r.left >= innerWidth || el.matches(':disabled,[aria-disabled="true"]') ||
          el.closest('[hidden],[inert],[aria-hidden="true"]') || getComputedStyle(el).visibility === "hidden") continue;
      const item = { el, r, x: r.left + r.width / 2, y: r.top + r.height / 2 };
      if (el.matches(signIn)) {
        if (dialog || consent || el.closest(header + ",ytd-guide-renderer")) other.push(item);
      } else if (el.matches(card)) {
        // Thumbnail, title and metadata often link to the same video.
        const key = el.href;
        const old = cards.get(key);
        if (!old || r.width * r.height > old.r.width * old.r.height) cards.set(key, item);
      } else if (dialog || consent || el.matches(search + "," + navigation) || r.width >= 90) other.push(item);
    }
    return [...cards.values(), ...other];
  }

  function reset() {
    userMoved = false;
    lastPage = location.href;
    lastDialog = modal();
    const video = !lastDialog && player();
    const shown = video ? [] : items(lastDialog).filter(i => visible(i.r));
    const first = shown.find(i => i.el.matches('a[href*="/watch?"]')) ||
      shown.find(i => i.el.matches(card)) ||
      shown.find(i => i.el.matches(search)) || shown[0];
    choose(video || first?.el || null, false);
  }
  // Keep horizontal header moves on the same row even on ultrawide screens.
  // The guide has a second sign-in link, so only consider this masthead.
  function moveHeader(direction) {
    const bar = selected?.closest(header);
    if (!bar) return false;
    const target = direction === "right" && selected.matches(search) ? signIn :
      direction === "left" && selected.matches(signIn) ? search : null;
    const peer = target && [...bar.querySelectorAll(target)].find(el =>
      visible(el.getBoundingClientRect()) && !el.closest('[hidden],[inert],[aria-hidden="true"]') &&
      getComputedStyle(el).visibility !== "hidden");
    if (!peer) return false;
    userMoved = true;
    choose(peer, false);
    return true;
  }
  function move(direction, dialog) {
    const horizontal = direction === "left" || direction === "right";
    const sign = direction === "left" || direction === "up" ? -1 : 1;
    const origin = selected?.getBoundingClientRect();
    if (!origin || !visible(origin)) { reset(); return; }
    if (!dialog && horizontal && moveHeader(direction)) return;
    const x = origin.left + origin.width / 2, y = origin.top + origin.height / 2;
    let best, score = Infinity;
    for (const item of items(dialog)) {
      if (item.el === selected) continue;
      if (!horizontal && selected.matches(links) && item.el.matches(navigation)) continue;
      const advance = sign * (horizontal ? item.x - x : item.y - y);
      const offset = Math.abs(horizontal ? item.y - y : item.x - x);
      if (advance < 8 || offset > advance * 2) continue;
      const cost = advance + offset * 2.5 + (selected.matches(links) && !item.el.matches(links) ? 180 : 0);
      if (cost < score) { best = item.el; score = cost; }
    }
    if (best) { userMoved = true; choose(best); }
    else if (!horizontal) {
      if (sign < 0 && player()) choose(player());
      else {
        (dialog || window).scrollBy({ top: sign * innerHeight * .65, behavior: "instant" });
        if (!visible(selected.getBoundingClientRect())) reset();
      }
    }
  }

  // Hide only the cursor inside this view. Keep hit testing and trigger clicks
  // available even while idle. Never change the Windows cursor globally.
  let idleTimer;
  const cursorStyle = document.createElement("style");
  cursorStyle.textContent = `
    :root:not([data-ally-pointer]), :root:not([data-ally-pointer]) * { cursor: none !important; }
    :root[data-ally-pointer], :root[data-ally-pointer] * { cursor: default !important; }
  `;
  if (document.documentElement) document.documentElement.append(cursorStyle);
  else document.addEventListener("DOMContentLoaded", () => document.head.append(cursorStyle), { once: true });
  function hidePointer() {
    clearTimeout(idleTimer);
    document.documentElement?.removeAttribute("data-ally-pointer");
  }
  function showPointer() {
    if (!document.documentElement) return;
    pointing = true;
    if (ring) ring.hidden = true;
    if (!document.documentElement.hasAttribute("data-ally-pointer"))
      document.documentElement.setAttribute("data-ally-pointer", "");
    clearTimeout(idleTimer);
    idleTimer = setTimeout(hidePointer, 5000);
  }
  window.addEventListener("mousemove", e => {
    if (e.movementX || e.movementY) showPointer();
  }, true);
  document.addEventListener("visibilitychange", () => { if (document.hidden) hidePointer(); });
  window.__allyYouTubePad = action => {
    if (action === "pointer") { showPointer(); return; }
    if (pointing) { pointing = false; paint(); }
    const dialog = modal();
    if (lastPage !== location.href || lastDialog !== dialog || !selected?.isConnected) reset();
    const video = !dialog && player();
    if (video && action === "enter" && (selected === video || document.fullscreenElement)) {
      if (video.paused) video.play().catch(() => {}); else video.pause();
      return;
    }
    if (video && action === "square") {
      choose(video, false);
      video.closest(".html5-video-player")?.querySelector(".ytp-size-button")?.click();
      return;
    }
    if (video && (selected === video || document.fullscreenElement)) {
      if (action === "left" || action === "right") {
        if (Number.isFinite(video.duration) && !video.closest(".ad-showing"))
          video.currentTime = Math.max(0, Math.min(video.duration, video.currentTime + (action === "left" ? -10 : 10)));
        return;
      }
      if (action === "down" && !document.fullscreenElement) {
        const next = items(null).find(i => i.el.matches(links));
        if (next) { userMoved = true; choose(next.el); }
        return;
      }
    }
    if (action === "enter") {
      if (selected?.matches(search)) return "search";
      if (selected && visible(selected.getBoundingClientRect())) selected.click();
    } else if (["up", "down", "left", "right"].includes(action)) move(action, dialog);
  };
  window.addEventListener("keydown", e => {
    if (!selected?.isConnected || e.repeat || e.altKey || e.ctrlKey || e.metaKey || e.shiftKey ||
        e.target.isContentEditable || e.target.closest?.("input,textarea,select") || modal()) return;
    const direction = e.key === "ArrowRight" ? "right" : e.key === "ArrowLeft" ? "left" : null;
    if (direction) pointing = false;
    if (direction && moveHeader(direction)) {
      e.preventDefault();
      e.stopImmediatePropagation();
    } else if (e.key === "Enter" && selected.matches(signIn) && selected.closest(header)) {
      e.preventDefault();
      e.stopImmediatePropagation();
      selected.click();
    }
  }, true);
  document.addEventListener("yt-navigate-finish", () => requestAnimationFrame(reset));
  window.addEventListener("load", reset);
  window.addEventListener("resize", paint);
  document.addEventListener("scroll", paint, true);
  // Initial skeletons and consent screens can be replaced after load.
  setInterval(() => {
    if (document.hidden || !document.body) return;
    if (lastPage !== location.href || lastDialog !== modal() || !selected?.isConnected ||
        (!userMoved && !lastDialog && ((onVideo() && selected.tagName !== "VIDEO" && player()) ||
          (!onVideo() && !selected.matches(card) && document.querySelector(card))))) reset();
    else paint();
  }, 600);
})();
