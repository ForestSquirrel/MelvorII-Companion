// SPDX-License-Identifier: MIT
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { HelpPanel, type PanelRow } from "./HelpPanel";
import { bundledHelp, loadHelp, type HelpEntry, type HelpText } from "./helpText";
import { overlaps, placeOne, type Placed, type Rect } from "./layout";

const PAD = 4; // spotlight around the target
const MARKER = 18; // marker size (px)
const PANEL_W = 360;
const PANEL_TAB_W = 40; // the collapsed panel's tab
const ADVANCED_KEY = "help.advanced";

/**
 * The part of an element you can see: inside the window (left of the help panel) and every scrolling ancestor;
 * undefined when hidden.
 */
function visibleRect(el: Element, right: number): Rect | undefined {
  if (el.closest(".help-overlay")) return undefined;
  if (typeof el.checkVisibility === "function" && !el.checkVisibility({ opacityProperty: true, visibilityProperty: true })) return undefined;
  const r = el.getBoundingClientRect();
  let l = r.left,
    t = r.top,
    rt = r.right,
    b = r.bottom;
  for (let p = el.parentElement; p && p !== document.body; p = p.parentElement) {
    const st = getComputedStyle(p);
    if (st.overflowX === "visible" && st.overflowY === "visible") continue;
    const pr = p.getBoundingClientRect();
    l = Math.max(l, pr.left);
    t = Math.max(t, pr.top);
    rt = Math.min(rt, pr.right);
    b = Math.min(b, pr.bottom);
  }
  l = Math.max(l, 0);
  t = Math.max(t, 0);
  rt = Math.min(rt, right);
  b = Math.min(b, window.innerHeight);
  return rt - l >= 4 && b - t >= 4 ? { x: l, y: t, w: rt - l, h: b - t } : undefined;
}

/** A tip and where its element is: the first visible match (rect), else the first match at all (el only). */
interface Spot {
  entry: HelpEntry;
  el?: Element;
  rect?: Rect;
}

function discover(entries: HelpEntry[], right: number, problems: string[]): Spot[] {
  const out: Spot[] = [];
  for (const entry of entries) {
    if (!entry.tip) continue; // hover-only: shown on hover, not in help mode
    let els: NodeListOf<Element>;
    try {
      els = document.querySelectorAll(entry.target);
    } catch {
      problems.push(`"${entry.key}": "${entry.target}" isn't a valid CSS selector.`);
      continue;
    }
    let spot: Spot = { entry, el: [...els].find((e) => !e.closest(".help-overlay")) };
    for (const el of els) {
      const rect = visibleRect(el, right);
      if (rect) {
        spot = { entry, el, rect };
        break;
      }
    }
    out.push(spot);
  }
  return out;
}

/** Visible tips in document order of their elements, then the rest (by element, then file order). */
function inDocumentOrder(spots: Spot[]): Spot[] {
  const byEl = (a: Spot, b: Spot) => {
    if (!a.el || !b.el) return a.el ? -1 : b.el ? 1 : 0;
    if (a.el === b.el) return 0;
    return a.el.compareDocumentPosition(b.el) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1;
  };
  return [...spots.filter((s) => s.rect).sort(byEl), ...spots.filter((s) => !s.rect).sort(byEl)];
}

/** Marker boxes: each on its target's top-right corner; one that would cover an earlier marker moves left (then down). */
function markerBoxes(rects: Rect[], right: number): Rect[] {
  const out: Rect[] = [];
  for (const r of rects) {
    let x = Math.min(Math.max(r.x + r.w - MARKER / 2, 2), right - MARKER - 2);
    let y = Math.min(Math.max(r.y - MARKER / 2, 2), window.innerHeight - MARKER - 2);
    for (let i = 0; i < 24 && out.some((o) => overlaps(o, { x, y, w: MARKER, h: MARKER })); i++) {
      x -= MARKER + 2;
      if (x < 2) {
        x = Math.min(Math.max(r.x + r.w - MARKER / 2, 2), right - MARKER - 2);
        y += MARKER + 2;
      }
    }
    out.push({ x, y, w: MARKER, h: MARKER });
  }
  return out;
}

function loadAdvanced(): boolean {
  try {
    return localStorage.getItem(ADVANCED_KEY) === "1";
  } catch {
    return false;
  }
}

export interface HelpOverlayProps {
  /** The active screen (the shell's route id) and its name, for the panel. */
  screen: string;
  screenLabel: string;
  /** Opened from a link (data-help-open="<screen>#<key>"): a tip to open, or "about". */
  initialFocus?: string;
  onClose: () => void;
}

/**
 * Help mode: the app dimmed and unresponsive; every element with a tip on screen outlined with a small numbered
 * marker. Hovering, focusing or clicking a marker opens its bubble (one at a time). A panel on the right explains the
 * screen and lists all its tips. Clicking the dimmed background or Esc (or F1, handled by the shell) closes it.
 */
export function HelpOverlay({ screen, screenLabel, initialFocus, onClose }: HelpOverlayProps) {
  // The built-in text at once; the user's override files replace it when they arrive (usually before the first paint).
  const [text, setText] = useState<HelpText>(bundledHelp);
  const [view, setView] = useState({ w: window.innerWidth, h: window.innerHeight });
  const [advanced, setAdvancedState] = useState(loadAdvanced);
  const [collapsed, setCollapsed] = useState(false);
  const [spots, setSpots] = useState<{ items: Spot[]; problems: string[] }>({ items: [], problems: [] });
  const [open, setOpen] = useState<string | undefined>(initialFocus && initialFocus !== "about" ? initialFocus : undefined);
  const [hot, setHot] = useState<string>(); // spotlighted from the panel
  const [focus, setFocus] = useState<{ key: string; seq: number }>();
  const [placed, setPlaced] = useState<Placed>();
  const bubble = useRef<HTMLDivElement>(null);
  const right = view.w - (collapsed ? PANEL_TAB_W : PANEL_W);

  const setAdvanced = (on: boolean) => {
    setAdvancedState(on);
    try {
      localStorage.setItem(ADVANCED_KEY, on ? "1" : "0");
    } catch {
      /* storage unavailable: still applies for this session */
    }
  };

  useEffect(() => {
    let live = true;
    void loadHelp().then((t) => {
      if (live && (t.problems.length > 0 || JSON.stringify(t) !== JSON.stringify(bundledHelp()))) setText(t);
    });
    return () => {
      live = false;
    };
  }, []);

  useEffect(() => {
    const onResize = () => setView({ w: window.innerWidth, h: window.innerHeight });
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        e.preventDefault();
        e.stopPropagation();
        onClose();
      }
    };
    window.addEventListener("resize", onResize);
    window.addEventListener("keydown", onKey, true);
    return () => {
      window.removeEventListener("resize", onResize);
      window.removeEventListener("keydown", onKey, true);
    };
  }, [onClose]);

  // Find the targets, before the first paint; again when the app changes or scrolls (nothing re-renders unless a
  // target moved).
  const signature = useRef("");
  const rescan = useCallback(
    (force: boolean) => {
      const problems = [...text.problems];
      const items = discover(text.entries, right, problems);
      const sig = items.map((s) => (s.rect ? `${s.entry.key}@${Math.round(s.rect.x)},${Math.round(s.rect.y)},${Math.round(s.rect.w)},${Math.round(s.rect.h)}` : s.entry.key)).join("|");
      if (!force && sig === signature.current) return;
      signature.current = sig;
      setSpots({ items, problems });
    },
    [text, right],
  );
  useLayoutEffect(() => rescan(true), [rescan, view]);

  useEffect(() => {
    const root = document.querySelector(".app-shell");
    let t: number | undefined;
    let frame: number | undefined;
    const later = () => {
      t ??= window.setTimeout(() => {
        t = undefined;
        rescan(false);
      }, 200);
    };
    const onScroll = (e: Event) => {
      if (e.target instanceof Element && e.target.closest(".help-overlay")) return;
      frame ??= requestAnimationFrame(() => {
        frame = undefined;
        rescan(false);
      });
    };
    const obs = new MutationObserver(later);
    if (root) obs.observe(root, { childList: true, subtree: true });
    document.addEventListener("scroll", onScroll, true);
    return () => {
      obs.disconnect();
      document.removeEventListener("scroll", onScroll, true);
      window.clearTimeout(t);
      if (frame) cancelAnimationFrame(frame);
    };
  }, [rescan]);

  // The tips this screen lists: its own, plus any other on screen (shared controls); advanced ones only when asked.
  const { rows, counts, shown } = useMemo(() => {
    const mine = inDocumentOrder(spots.items.filter((s) => s.entry.screen === screen || !!s.rect));
    const counts = { basic: mine.filter((s) => s.entry.level !== "advanced").length, advanced: mine.filter((s) => s.entry.level === "advanced").length };
    const listed = mine.filter((s) => advanced || s.entry.level !== "advanced");
    let n = 0;
    const rows: (PanelRow & { spot: Spot })[] = listed.map((s) => ({ entry: s.entry, visible: !!s.rect, n: s.rect ? ++n : 0, spot: s }));
    return { rows, counts, shown: rows.filter((r) => r.visible) };
  }, [spots, screen, advanced]);
  const markers = useMemo(() => markerBoxes(shown.map((r) => r.spot.rect!), right), [shown, right]);
  const openRow = shown.find((r) => r.entry.key === open);
  const openRect = openRow?.spot.rect;

  // Measure the open bubble, then place it beside its target (left of the panel), before the first paint.
  const openSig = openRow && openRect ? `${openRow.entry.key}@${openRect.x},${openRect.y},${openRect.w},${openRect.h},${right}` : "";
  useLayoutEffect(() => setPlaced(undefined), [openSig]);
  useLayoutEffect(() => {
    if (placed || !openRow || !openRect || !bubble.current) return;
    const size = { w: bubble.current.offsetWidth, h: bubble.current.offsetHeight };
    setPlaced(placeOne({ key: openRow.entry.key, rect: openRect, side: openRow.entry.side, size }, { w: right, h: view.h }));
  }, [placed, openRow, openRect, right, view.h]);

  // Opened from a link: bring its tip (or the guide) into view once the panel is there.
  useEffect(() => {
    if (initialFocus && initialFocus !== "about") setFocus({ key: initialFocus, seq: 0 });
  }, [initialFocus]);

  const showMore = (key: string) => {
    setCollapsed(false);
    setFocus((f) => ({ key, seq: (f?.seq ?? 0) + 1 }));
  };
  const goTo = (key: string) => {
    const row = rows.find((r) => r.entry.key === key);
    if (!row?.spot.el) return;
    if (!row.visible) row.spot.el.scrollIntoView({ block: "center", behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
    setOpen(key);
  };

  const holes = shown.map((r) => r.spot.rect!);
  const label = (e: HelpEntry) => `Help: ${e.title ?? (e.tip!.length > 60 ? `${e.tip!.slice(0, 57)}…` : e.tip)}`;

  return createPortal(
    <div
      className="help-overlay"
      role="presentation"
      onClick={(e) => {
        if (!(e.target as Element).closest(".help-marker, .help-bubble, .help-panel, .help-panel-tab")) onClose();
      }}
      onContextMenu={(e) => {
        if ((e.target as Element).closest(".help-panel")) return;
        e.preventDefault();
        onClose();
      }}
    >
      <svg className="help-dim" width={view.w} height={view.h} aria-hidden="true">
        <defs>
          <mask id="help-holes">
            <rect width="100%" height="100%" fill="white" />
            {holes.map((r, i) => (
              <rect key={i} x={r.x - PAD} y={r.y - PAD} width={r.w + 2 * PAD} height={r.h + 2 * PAD} rx={6} fill="black" />
            ))}
          </mask>
        </defs>
        <rect className="help-dim-fill" width="100%" height="100%" mask="url(#help-holes)" />
        {shown.map((r) => {
          const x = r.spot.rect!;
          const cls = r.entry.key === hot ? "help-ring help-ring--hot" : r.entry.key === open ? "help-ring help-ring--open" : "help-ring";
          return <rect key={r.entry.key} className={cls} x={x.x - PAD} y={x.y - PAD} width={x.w + 2 * PAD} height={x.h + 2 * PAD} rx={6} />;
        })}
      </svg>

      {shown.map((r, i) => (
        <button
          key={r.entry.key}
          type="button"
          className={r.entry.key === open ? "help-marker help-marker--open" : r.entry.level === "advanced" ? "help-marker help-marker--adv" : "help-marker"}
          style={{ left: markers[i].x, top: markers[i].y }}
          aria-label={label(r.entry)}
          aria-describedby={r.entry.key === open ? "help-bubble" : undefined}
          aria-expanded={r.entry.key === open}
          onPointerEnter={() => setOpen(r.entry.key)}
          onFocus={() => setOpen(r.entry.key)}
          onClick={() => setOpen(r.entry.key)}
        >
          {r.n}
        </button>
      ))}

      {openRow ? (
        <div
          ref={bubble}
          id="help-bubble"
          role="tooltip"
          className={placed ? `help-bubble help-bubble--${placed.side}` : "help-bubble help-bubble--measuring"}
          style={placed ? { left: placed.box.x, top: placed.box.y, ["--arrow" as string]: `${placed.arrow}px` } : undefined}
        >
          {openRow.entry.title ? <strong className="help-bubble-title">{openRow.entry.title}</strong> : null}
          <span className="help-bubble-text">{openRow.entry.tip}</span>
          {openRow.entry.more ? (
            <button type="button" className="help-bubble-more-link" onClick={() => showMore(openRow.entry.key)}>
              More ›
            </button>
          ) : null}
        </div>
      ) : null}

      <HelpPanel
        title={text.screens[screen]?.title ?? screenLabel}
        about={text.screens[screen]?.about}
        rows={rows}
        counts={counts}
        advanced={advanced}
        onAdvanced={setAdvanced}
        problems={spots.problems}
        focus={focus}
        collapsed={collapsed}
        onCollapsed={setCollapsed}
        onRowHover={setHot}
        onRowClick={goTo}
        onClose={onClose}
      />
    </div>,
    document.body,
  );
}
