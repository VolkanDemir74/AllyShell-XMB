// Narrow WebView2 transport used by the .NET AllyShell host. It deliberately
// exposes no direct process or filesystem API to frontend code.
const webview = window.chrome?.webview;
if (webview) {
  const pending = new Map();
  const listeners = new Map();
  let sequence = 0;

  webview.addEventListener("message", ({ data }) => {
    if (data?.kind === "response") {
      const request = pending.get(data.id);
      if (!request) return;
      pending.delete(data.id);
      clearTimeout(request.timer);
      data.ok ? request.resolve(data.result) : request.reject(new Error(data.error || "Backend request failed"));
      return;
    }
    if (data?.kind === "event") {
      for (const callback of listeners.get(data.name) || []) callback(data.payload);
    }
  });

  const invoke = (command, args = {}, timeoutMs = ["pick_file", "pick_folder"].includes(command) ? 0 : 10000) => new Promise((resolve, reject) => {
    const id = `${Date.now()}-${++sequence}`;
    const timer = timeoutMs > 0 ? setTimeout(() => {
      pending.delete(id);
      reject(new Error(`Backend request timed out: ${command}`));
    }, timeoutMs) : null;
    pending.set(id, { resolve, reject, timer });
    webview.postMessage({ kind: "request", id, command, args });
  });

  const listen = async (name, callback) => {
    const callbacks = listeners.get(name) || new Set();
    callbacks.add(callback);
    listeners.set(name, callbacks);
    return () => callbacks.delete(callback);
  };

  window.__ALLY_SHELL__ = { invoke, listen };
}
