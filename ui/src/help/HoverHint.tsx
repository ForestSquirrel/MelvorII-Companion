// SPDX-License-Identifier: MIT
import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { bundledHelp, loadHelp, type HelpEntry, type HelpSide } from "./helpText";
import { placeOne, type Placed, type Rect } from "./layout";

const DELAY = 400; // ms of hover before the hint shows

interface Shown {
  key: string;
  label?: string;
  /** The element's own title="…" (data: a status, a full name, a breakdown). */
  data?: string;
  /** The help file's hover line. */
  help?: string;
  side?: HelpSide;
  rect: Rect;
}

/** What hovering `from` explains: the nearest data-help hook with a hover line, and the nearest title="…". */
interface Target {
  anchor: HTMLElement;
  hook?: HTMLElement;
  titled?: HTMLElement;
}

function targetOf(from: Element | null, hovers: Map<string, unknown>): Target | undefined {
  if (!from || from.closest(".help-overlay, .hover-hint")) return undefined;
  let hook: HTMLElement | undefined;
  let titled: HTMLElement | undefined;
  let anchor: HTMLElement | undefined;
  for (let p: Element | null = from; p && p !== document.body; p = p.parentElement) {
    if (!(p instanceof HTMLElement)) continue; // SVG keeps its own <title> handling
    if (!titled && (p.getAttribute("title") || p.hasAttribute("data-hint-title"))) {
      titled = p;
      anchor ??= p;
    }
    const key = p.getAttribute("data-help");
    if (!hook && key && hovers.has(key)) {
      hook = p;
      anchor ??= p;
    }
    if (hook && titled) break;
  }
  return anchor ? { anchor, hook, titled } : undefined;
}

/**
 * Hover hints: one card for anything with a hint, after a short hover or on keyboard focus. Sources: the help files'
 * `hover` line for data-help="<key>" elements (layer 1 of help), and every title="…" in the app, whose native browser
 * tooltip is replaced (the title is lifted off while hovered and put back after). One at a time; leaving, blur, a
 * click, scrolling or Esc hides it. Off while help mode is open (`paused`); the help text is reloaded when help mode
 * closes, so edits to an override file show then.
 */
export function HoverHint({ paused }: { paused: boolean }) {
  const [hovers, setHovers] = useState(() => hoverMap(bundledHelp().entries));
  const [shown, setShown] = useState<Shown>();
  const [placed, setPlaced] = useState<Placed>();
  const card = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (paused) return;
    let live = true;
    void loadHelp().then((t) => {
      if (live) setHovers(hoverMap(t.entries));
    });
    return () => {
      live = false;
    };
  }, [paused]);

  useEffect(() => {
    if (paused) {
      setShown(undefined);
      return;
    }
    let timer: number | undefined;
    let current: Target | undefined;
    // The title lifted off the hovered element (so the browser doesn't show its own tooltip too).
    let lifted: { el: HTMLElement; title: string } | undefined;
    const lift = (el: HTMLElement) => {
      const title = el.getAttribute("title");
      if (!title) return;
      el.removeAttribute("title");
      el.setAttribute("data-hint-title", title);
      // An icon-only control named only by its title keeps that name while hovered.
      if (!el.hasAttribute("aria-label") && !el.textContent?.trim()) el.setAttribute("aria-label", title);
      lifted = { el, title };
    };
    const putBack = () => {
      if (!lifted) return;
      const { el, title } = lifted;
      // React may have set a new title meanwhile: that one wins.
      if (!el.hasAttribute("title") && el.getAttribute("data-hint-title") === title) el.setAttribute("title", title);
      el.removeAttribute("data-hint-title");
      if (el.getAttribute("aria-label") === title) el.removeAttribute("aria-label");
      lifted = undefined;
    };
    const hide = () => {
      window.clearTimeout(timer);
      timer = undefined;
      current = undefined;
      putBack();
      setShown(undefined);
    };
    const show = (t: Target) => {
      const key = t.hook?.getAttribute("data-help") ?? undefined;
      const data = t.titled ? (t.titled.getAttribute("title") ?? t.titled.getAttribute("data-hint-title") ?? undefined) : undefined;
      const help = key ? hovers.get(key)?.text : undefined;
      if (!data && !help) return;
      const r = t.anchor.getBoundingClientRect();
      setPlaced(undefined);
      setShown({
        key: key ?? "title",
        label: t.hook?.getAttribute("data-help-label") ?? undefined,
        data,
        help,
        side: key ? hovers.get(key)?.side : undefined,
        rect: { x: r.left, y: r.top, w: r.width, h: r.height },
      });
    };
    const begin = (t: Target, wait: number) => {
      hide();
      current = t;
      if (t.titled) lift(t.titled);
      if (wait) timer = window.setTimeout(() => show(t), wait);
      else show(t);
    };
    const same = (a: Target | undefined, b: Target | undefined) => a?.anchor === b?.anchor && a?.hook === b?.hook && a?.titled === b?.titled;
    const onOver = (e: PointerEvent) => {
      if (e.pointerType === "touch") return;
      const t = targetOf(e.target as Element, hovers);
      if (same(t, current)) return;
      if (t) begin(t, DELAY);
      else hide();
    };
    const onFocus = (e: FocusEvent) => {
      const from = e.target as Element;
      if (!(from instanceof HTMLElement) || !from.matches(":focus-visible")) return;
      const t = targetOf(from, hovers);
      if (t) begin(t, 0);
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape" && current) hide();
    };
    document.addEventListener("pointerover", onOver);
    document.addEventListener("pointerdown", hide, true);
    document.addEventListener("focusin", onFocus);
    document.addEventListener("focusout", hide);
    document.addEventListener("scroll", hide, true);
    window.addEventListener("keydown", onKey);
    window.addEventListener("blur", hide);
    return () => {
      hide();
      document.removeEventListener("pointerover", onOver);
      document.removeEventListener("pointerdown", hide, true);
      document.removeEventListener("focusin", onFocus);
      document.removeEventListener("focusout", hide);
      document.removeEventListener("scroll", hide, true);
      window.removeEventListener("keydown", onKey);
      window.removeEventListener("blur", hide);
    };
  }, [hovers, paused]);

  // Measure the card, then put it beside its element (preferring below), before the first paint.
  useLayoutEffect(() => {
    if (!shown || placed || !card.current) return;
    const size = { w: card.current.offsetWidth, h: card.current.offsetHeight };
    setPlaced(placeOne({ key: shown.key, rect: shown.rect, side: shown.side ?? "bottom", size }, { w: window.innerWidth, h: window.innerHeight }));
  }, [shown, placed]);

  if (!shown) return null;
  return createPortal(
    <div
      ref={card}
      className={placed ? "tooltip-card hover-hint" : "tooltip-card hover-hint hover-hint--measuring"}
      role="tooltip"
      style={placed ? { left: placed.box.x, top: placed.box.y } : undefined}
    >
      {shown.label ? <strong className="hover-hint-label">{shown.label}</strong> : null}
      {shown.data ? <span className="hover-hint-data">{shown.data}</span> : null}
      {shown.help ? <span className="hover-hint-help">{shown.help}</span> : null}
    </div>,
    document.body,
  );
}

function hoverMap(entries: HelpEntry[]): Map<string, { text: string; side?: HelpSide }> {
  return new Map(entries.filter((e) => e.hover).map((e) => [e.key, { text: e.hover!, side: e.side }]));
}
