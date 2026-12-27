// SPDX-License-Identifier: MIT
/**
 * Messages from the UI to the app window around it: WebView2 on Windows (window.chrome.webview), Photino/WebKitGTK on
 * Linux (window.external.sendMessage, strings only). None in a plain browser or the dev server.
 */
export interface HostMessage {
  type: string;
  [key: string]: unknown;
}

interface WebView2Bridge {
  postMessage(message: unknown): void;
}

interface PhotinoBridge {
  sendMessage(message: string): void;
}

function webview2(): WebView2Bridge | undefined {
  return (window as unknown as { chrome?: { webview?: WebView2Bridge } }).chrome?.webview;
}

function photino(): PhotinoBridge | undefined {
  // Browsers keep a legacy window.external without sendMessage: check the method itself.
  const ext = (window as unknown as { external?: Partial<PhotinoBridge> }).external;
  return ext && typeof ext.sendMessage === "function" ? (ext as PhotinoBridge) : undefined;
}

/** Whether the UI runs inside the app's own window (not a plain browser). */
export function hasHost(): boolean {
  return webview2() !== undefined || photino() !== undefined;
}

/** Sends a message to the app window; false when there is none. */
export function postToHost(message: HostMessage): boolean {
  const w = webview2();
  if (w) {
    w.postMessage(message);
    return true;
  }
  const p = photino();
  if (p) {
    p.sendMessage(JSON.stringify(message));
    return true;
  }
  return false;
}

/**
 * Linux window: links that would open a new window (target="_blank") go to the default browser instead. WebView2
 * does this itself (NewWindowRequested); WebKitGTK under Photino would silently drop them.
 */
export function routeExternalLinks(): void {
  if (!photino()) return;
  document.addEventListener("click", (e) => {
    const a = (e.target as Element | null)?.closest?.("a[target=_blank]") as HTMLAnchorElement | null;
    if (!a || !/^https?:/i.test(a.href)) return;
    e.preventDefault();
    postToHost({ type: "openExternal", url: a.href });
  });
}
