/** Text size presets: the whole UI is scaled (WebView2 zoom in the app, CSS zoom in a plain browser). */
export interface UiScaleInfo {
  id: string;
  name: string;
  factor: number;
}

export const UI_SCALES: UiScaleInfo[] = [
  { id: "normal", name: "Normal", factor: 1 },
  { id: "big", name: "Big", factor: 1.15 },
  { id: "xl", name: "Extra large", factor: 1.3 },
];

const KEY = "melvor-calc.uiScale";
const BASE = "normal";

interface WebViewBridge {
  postMessage(message: unknown): void;
}

function webview(): WebViewBridge | undefined {
  return (window as unknown as { chrome?: { webview?: WebViewBridge } }).chrome?.webview;
}

/** The saved text size (normal when none or unknown). */
export function loadUiScale(): string {
  try {
    const id = localStorage.getItem(KEY);
    return id && UI_SCALES.some((s) => s.id === id) ? id : BASE;
  } catch {
    return BASE;
  }
}

/** Applies a text size and remembers it. */
export function applyUiScale(id: string): void {
  const factor = UI_SCALES.find((s) => s.id === id)?.factor ?? 1;
  const host = webview();
  if (host) host.postMessage({ type: "uiScale", factor });
  // Dev / plain browser: CSS zoom (pop-up placement can be slightly off there; the app uses real zoom).
  else document.documentElement.style.zoom = factor === 1 ? "" : String(factor);
  try {
    localStorage.setItem(KEY, id);
  } catch {
    /* storage unavailable: applies for this session only */
  }
}
