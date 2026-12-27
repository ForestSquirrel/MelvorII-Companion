// SPDX-License-Identifier: MIT
import { postToHost } from "./hostBridge";

/** UI scale presets: the whole UI is scaled (the app window's zoom, CSS zoom in a plain browser). */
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

/** The saved UI scale (normal when none or unknown). */
export function loadUiScale(): string {
  try {
    const id = localStorage.getItem(KEY);
    return id && UI_SCALES.some((s) => s.id === id) ? id : BASE;
  } catch {
    return BASE;
  }
}

/** Applies a UI scale and remembers it. */
export function applyUiScale(id: string): void {
  const factor = UI_SCALES.find((s) => s.id === id)?.factor ?? 1;
  if (postToHost({ type: "uiScale", factor })) document.documentElement.style.zoom = "";
  // Dev / plain browser: CSS zoom (pop-up placement can be slightly off there; the app uses real zoom).
  else document.documentElement.style.zoom = factor === 1 ? "" : String(factor);
  try {
    localStorage.setItem(KEY, id);
  } catch {
    /* storage unavailable: applies for this session only */
  }
}
