import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { bundledHelp, loadHelp, type HelpEntry, type HelpText } from "./helpText";
import { layoutBubbles, type Placed, type Rect } from "./layout";

const PAD = 4; // spotlight around the target

/** The part of an element you can see: inside the window and every scrolling ancestor; undefined when hidden. */
function visibleRect(el: Element): Rect | undefined {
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
  rt = Math.min(rt, window.innerWidth);
  b = Math.min(b, window.innerHeight);
  return rt - l >= 4 && b - t >= 4 ? { x: l, y: t, w: rt - l, h: b - t } : undefined;
}

interface Found {
  entry: HelpEntry;
  rect: Rect;
}

/** Entries whose target is on screen: the first visible match of each (a bad selector is reported). */
function discover(entries: HelpEntry[], problems: string[]): Found[] {
  const out: Found[] = [];
  for (const entry of entries) {
    if (!entry.tip) continue; // hover-only: shown on hover, not in help mode
    let els: NodeListOf<Element>;
    try {
      els = document.querySelectorAll(entry.target);
    } catch {
      problems.push(`"${entry.key}": "${entry.target}" isn't a valid CSS selector.`);
      continue;
    }
    for (const el of els) {
      const rect = visibleRect(el);
      if (rect) {
        out.push({ entry, rect });
        break;
      }
    }
  }
  return out;
}

/**
 * Help mode: the app dimmed and unresponsive, every element with help text that is on screen lit up with a bubble
 * pointing at it. Any click, Esc (or F1, handled by the shell) closes it.
 */
export function HelpOverlay({ onClose }: { onClose: () => void }) {
  // The built-in text at once; the user's override files replace it when they arrive (usually before the first paint).
  const [text, setText] = useState<HelpText>(bundledHelp);
  const [view, setView] = useState({ w: window.innerWidth, h: window.innerHeight });
  const [found, setFound] = useState<{ items: Found[]; problems: string[] }>();
  const [placed, setPlaced] = useState<Placed[]>();
  const bubbles = useRef(new Map<string, HTMLDivElement>());
  const footer = useRef<HTMLDivElement>(null);

  useEffect(() => {
    let live = true;
    void loadHelp().then((t) => {
      // Only re-lay out when the overrides changed something.
      if (live && (t.problems.length > 0 || JSON.stringify(t.entries) !== JSON.stringify(bundledHelp().entries))) setText(t);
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

  // Find the targets on screen, then measure the bubbles and lay them out, before the first paint.
  const signature = useRef("");
  const rescan = useCallback(
    (force: boolean) => {
      const problems = [...text.problems];
      const items = discover(text.entries, problems);
      const sig = items.map((f) => `${f.entry.key}@${Math.round(f.rect.x)},${Math.round(f.rect.y)},${Math.round(f.rect.w)},${Math.round(f.rect.h)}`).join("|");
      if (!force && sig === signature.current) return;
      signature.current = sig;
      setFound({ items, problems });
      setPlaced(undefined);
    },
    [text],
  );
  useLayoutEffect(() => rescan(true), [rescan, view]);

  // A screen still loading when Help opened: look again (at most every 200 ms; nothing moves unless the targets
  // did) when the app's content changes.
  useEffect(() => {
    const root = document.querySelector(".app-shell");
    if (!root) return;
    let t: number | undefined;
    const obs = new MutationObserver(() => {
      t ??= window.setTimeout(() => {
        t = undefined;
        rescan(false);
      }, 200);
    });
    obs.observe(root, { childList: true, subtree: true });
    return () => {
      obs.disconnect();
      window.clearTimeout(t);
    };
  }, [rescan]);

  useLayoutEffect(() => {
    if (!found || placed) return;
    const targets = found.items.map((f) => {
      const el = bubbles.current.get(f.entry.key);
      return { key: f.entry.key, rect: f.rect, side: f.entry.side, size: { w: el?.offsetWidth ?? 240, h: el?.offsetHeight ?? 60 } };
    });
    const f = footer.current?.getBoundingClientRect();
    setPlaced(layoutBubbles(targets, view, f ? [{ x: f.x - 6, y: f.y - 6, w: f.width + 12, h: f.height + 12 }] : []));
  }, [found, placed, view]);

  const at = new Map(placed?.map((p) => [p.key, p]));
  const items = found?.items ?? [];

  return createPortal(
    <div
      className="help-overlay"
      role="dialog"
      aria-modal="true"
      aria-label="Help: click anywhere to close"
      onClick={onClose}
      onContextMenu={(e) => {
        e.preventDefault();
        onClose();
      }}
    >
      <svg className="help-dim" width={view.w} height={view.h} aria-hidden="true">
        <defs>
          <mask id="help-holes">
            <rect width="100%" height="100%" fill="white" />
            {items.map((f) => (
              <rect key={f.entry.key} x={f.rect.x - PAD} y={f.rect.y - PAD} width={f.rect.w + 2 * PAD} height={f.rect.h + 2 * PAD} rx={6} fill="black" />
            ))}
          </mask>
        </defs>
        <rect className="help-dim-fill" width="100%" height="100%" mask="url(#help-holes)" />
        {items.map((f) => (
          <rect key={f.entry.key} className="help-ring" x={f.rect.x - PAD} y={f.rect.y - PAD} width={f.rect.w + 2 * PAD} height={f.rect.h + 2 * PAD} rx={6} />
        ))}
      </svg>

      {items.map((f, i) => {
        const p = at.get(f.entry.key);
        return (
          <div
            key={f.entry.key}
            ref={(el) => {
              if (el) bubbles.current.set(f.entry.key, el);
              else bubbles.current.delete(f.entry.key);
            }}
            className={p ? `help-bubble help-bubble--${p.side}` : "help-bubble help-bubble--measuring"}
            style={p ? { left: p.box.x, top: p.box.y, animationDelay: `${Math.min(i * 30, 450)}ms`, ["--arrow" as string]: `${p.arrow}px` } : undefined}
          >
            {f.entry.title ? <strong className="help-bubble-title">{f.entry.title}</strong> : null}
            <span className="help-bubble-text">{f.entry.tip}</span>
            {f.entry.more ? <span className="help-bubble-more">{f.entry.more}</span> : null}
          </div>
        );
      })}

      <div className="help-footer" ref={footer}>
        {items.length === 0 ? (
          "No help for what's on screen here yet."
        ) : (
          <>
            {items.length} {items.length === 1 ? "tip" : "tips"} on this screen
          </>
        )}{" "}
        · click anywhere or press Esc to close
        {found?.problems.length ? (
          <ul className="help-problems" title="Problems in the help files">
            {found.problems.map((p) => (
              <li key={p}>{p}</li>
            ))}
          </ul>
        ) : null}
      </div>
    </div>,
    document.body,
  );
}
