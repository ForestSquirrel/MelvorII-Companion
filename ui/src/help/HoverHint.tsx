import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { bundledHelp, loadHelp } from "./helpText";
import { placeOne, type Placed, type Rect } from "./layout";

const DELAY = 400; // ms of hover before the hint shows

interface Shown {
  key: string;
  label?: string;
  text: string;
  rect: Rect;
  side?: Placed["side"];
}

/** The nearest element (from `el` up) with a data-help hook whose entry has a hover line. */
function hookOf(el: Element | null, hovers: Map<string, string>): HTMLElement | undefined {
  for (let p = el; p; p = p.parentElement) {
    if (p.closest(".help-overlay, .hover-hint")) return undefined;
    const key = p.getAttribute("data-help");
    if (key && hovers.has(key)) return p as HTMLElement;
  }
  return undefined;
}

/** Something between the pointer and the hook already has its own tooltip (a `title`): don't stack a second one. */
function hasOwnTitle(from: Element, hook: Element): boolean {
  for (let p: Element | null = from; p; p = p.parentElement) {
    if (p.getAttribute("title")) return true;
    if (p === hook) break;
  }
  return false;
}

/**
 * Layer 1 of help: a one-line hint card for any element with data-help="<key>" whose entry has a `hover` line, after a
 * short hover or on keyboard focus. One at a time; leaving, blur, a click or Esc hides it. Off while help mode is open
 * (`paused`); the text is reloaded when help mode closes, so edits to an override file show then.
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
    let current: HTMLElement | undefined;
    const hide = () => {
      window.clearTimeout(timer);
      timer = undefined;
      current = undefined;
      setShown(undefined);
    };
    const show = (hook: HTMLElement) => {
      const key = hook.getAttribute("data-help")!;
      const r = hook.getBoundingClientRect();
      setPlaced(undefined);
      setShown({ key, label: hook.getAttribute("data-help-label") ?? undefined, text: hovers.get(key)!, rect: { x: r.left, y: r.top, w: r.width, h: r.height } });
    };
    const onOver = (e: PointerEvent) => {
      if (e.pointerType === "touch") return;
      const from = e.target as Element;
      const hook = hookOf(from, hovers);
      if (hook === current) return;
      hide();
      if (!hook || hasOwnTitle(from, hook)) return;
      current = hook;
      timer = window.setTimeout(() => show(hook), DELAY);
    };
    const onFocus = (e: FocusEvent) => {
      const from = e.target as Element;
      const hook = hookOf(from, hovers);
      if (!hook || !from.matches(":focus-visible")) return;
      hide();
      current = hook;
      show(hook);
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
      window.clearTimeout(timer);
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
    setPlaced(placeOne({ key: shown.key, rect: shown.rect, side: "bottom", size }, { w: window.innerWidth, h: window.innerHeight }));
  }, [shown, placed]);

  if (!shown) return null;
  return createPortal(
    <div
      ref={card}
      className={placed ? `hover-hint hover-hint--${placed.side}` : "hover-hint hover-hint--measuring"}
      role="tooltip"
      style={placed ? { left: placed.box.x, top: placed.box.y } : undefined}
    >
      {shown.label ? <strong className="hover-hint-label">{shown.label}</strong> : null}
      {shown.text}
    </div>,
    document.body,
  );
}

function hoverMap(entries: { key: string; hover?: string }[]): Map<string, string> {
  return new Map(entries.filter((e) => e.hover).map((e) => [e.key, e.hover!]));
}
