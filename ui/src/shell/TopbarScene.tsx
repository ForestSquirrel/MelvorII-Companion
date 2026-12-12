import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import type { CSSProperties, ReactNode } from "react";
import type { SyncStatus } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { collarRects, hatRects, type Frame } from "./cat/bodies";
import { Z_AT, Z_GLYPH } from "./cat/glyphs";
import { ROAM, SIT, workForSkill, type Move } from "./cat/moves";
import { OUTLINE, type Px } from "./cat/palette";
import {
  WORK_BEFORE_BREAK,
  between,
  holdFor,
  pickBreak,
  pickIdle,
  type PickerMemory,
} from "./cat/picker";

/**
 * Top bar scene: the orange app-icon cat on a strip of terrain. With no active action it picks idle moves (roam,
 * sit, groom, stretch, yawn, look, pounce; sleep when idle long or the save isn't synced). With one it walks to the
 * action's game icon and loops that skill's work move, taking a short break every 20–40 s before the icon moves on.
 * Sprite data lives in ./cat (see TOPBAR_CAT_REVAMP.md): pixel rects on a 16-unit grid, 2 px per unit. Frames are
 * cycled by CSS steps(), so nothing re-renders per frame; the picker only swaps which strip is mounted.
 */

// ---------- Rendering ----------

/** Seasonal / theme touches drawn on every frame that has an anchor for them. */
interface Extras {
  hat: boolean;
  collar: boolean;
}

function rects(list: readonly Px[], keyPrefix: string, color?: string, grow = 0): ReactNode[] {
  return list.map(([x, y, w, h, c], i) => (
    <rect
      key={`${keyPrefix}${i}`}
      x={x - grow}
      y={y - grow}
      width={w + 2 * grow}
      height={h + 2 * grow}
      fill={color ?? c}
    />
  ));
}

function FrameArt({ frame, extras }: { frame: Frame; extras: Extras }) {
  const sil = extras.hat && frame.hat ? [...frame.sil, ...hatRects(frame.hat)] : frame.sil;
  const det = extras.collar && frame.collar ? [...frame.det, ...collarRects(frame.collar)] : frame.det;
  const body = (
    <>
      {rects(sil, "o", OUTLINE, 1)}
      {rects(sil, "s")}
      {rects(det, "d")}
      {frame.eyes.map(([x, y, w, h, c], i) => (
        <rect key={`e${i}`} className="cat-eye" x={x} y={y} width={w} height={h} fill={c} />
      ))}
    </>
  );
  const moved = frame.dx || frame.dy ? `translate(${frame.dx ?? 0} ${frame.dy ?? 0})` : undefined;
  return (
    <>
      {frame.fixed ? rects(frame.fixed, "x") : null}
      <g transform={moved}>
        {/* Mirrored around the cat's middle (x 0–16). */}
        {frame.mirror ? <g transform="translate(16 0) scale(-1 1)">{body}</g> : body}
      </g>
    </>
  );
}

/** A move's strip: its frames, and with `hitEvery` the plain cycle repeated with the hit cycle last. */
function stripOf(move: Move): { frames: Frame[]; ms: number } {
  if (!move.hitEvery || !move.hit) return { frames: move.frames, ms: move.ms };
  const frames: Frame[] = [];
  for (let i = 1; i < move.hitEvery; i += 1) frames.push(...move.frames);
  frames.push(...move.hit);
  return { frames, ms: move.ms * move.hitEvery };
}

/**
 * Cycles frames with CSS: the frames sit side by side, `stride` units apart, and the strip slides one stride per step
 * behind the sprite's viewBox, so exactly one frame is always on screen. A "once" move gets a copy of its last frame
 * appended, which the animation stops on (fill forwards).
 */
function Frames({
  move,
  stride,
  extras,
  flipped,
}: {
  move: Move;
  stride: number;
  extras: Extras;
  flipped: boolean;
}) {
  const { frames, ms } = stripOf(move);
  const n = frames.length;
  const once = move.play === "once";
  const shown = once ? [...frames, frames[n - 1]] : frames;
  const style = {
    "--strip": `${-n * stride}px`,
    animationDuration: `${ms}ms`,
    animationTimingFunction: `steps(${n})`,
    animationIterationCount: once ? (move.times ?? 1) : "infinite",
    animationFillMode: once ? "forwards" : undefined,
  } as CSSProperties;
  return (
    <>
      <g className={n > 1 ? "cat-strip" : undefined} style={style}>
        {shown.map((frame, i) => (
          <g key={i} transform={i ? `translate(${i * stride} 0)` : undefined}>
            <FrameArt frame={frame} extras={extras} />
          </g>
        ))}
      </g>
      {move.glyph === "z" ? (
        <g transform={`translate(${Z_AT[0]} ${Z_AT[1]})`}>
          {/* Un-mirror the z when the cat faces left. */}
          <g transform={flipped ? "translate(3 0) scale(-1 1)" : undefined}>
            <g className="cat-z">{rects(Z_GLYPH, "z")}</g>
          </g>
        </g>
      ) : null}
    </>
  );
}

/** Units: the cat is 16 wide; work poses reach to x≈21 with their tool. One box for every move. */
const UNIT = 2;
const BOX = { w: 23, h: 17 };
/** Width of the cat itself, px (for roaming bounds). Facing left mirrors around its middle (`.cat-flip`, 18px). */
const CAT_PX = 36;

function Sprite({ children }: { children: ReactNode }) {
  return (
    <svg
      className="cat-sprite"
      viewBox={`-1 -1 ${BOX.w} ${BOX.h}`}
      width={BOX.w * UNIT}
      height={BOX.h * UNIT}
      shapeRendering="crispEdges"
      aria-hidden="true"
    >
      {children}
    </svg>
  );
}

// ---------- Scene ----------

/** Walking speed, px per second. */
const WALK_PX_PER_S = 60;

/**
 * The scene deliberately ignores prefers-reduced-motion: Windows reports "reduce" whenever its
 * "Animation effects" setting is off, which would freeze the cat for many users. Clicking the
 * scene pauses it instead, remembered here.
 */
const PAUSE_KEY = "melvorCalc.topbarScenePaused";

function readPaused(): boolean {
  try {
    return localStorage.getItem(PAUSE_KEY) === "1";
  } catch {
    return false;
  }
}

/** Prop spots snap to this grid (px). */
const GRID = 16;
const PROP_SIZE = 28;
/** Cat's left edge relative to the prop when working it from the left / from the right (mirrored). */
const CAT_OFFSET = { left: -48, right: PROP_SIZE + 8 } as const;
type Side = keyof typeof CAT_OFFSET;

/** A random grid spot for the prop with room for the cat on either side, away from `current`. */
function pickProp(sceneWidth: number, current: number | null): number {
  const min = Math.ceil(-CAT_OFFSET.left / GRID) * GRID;
  const tiles = Math.floor((sceneWidth - min - CAT_OFFSET.right - CAT_PX - 4) / GRID);
  if (tiles <= 0) return min;
  const far = tiles > 8 ? GRID * 4 : GRID;
  for (let tries = 0; tries < 20; tries += 1) {
    const x = min + Math.floor(Math.random() * (tiles + 1)) * GRID;
    if (current === null || Math.abs(x - current) >= far) return x;
  }
  return min;
}

/** A roaming target at least a few steps away (or anywhere, on a narrow bar). */
function pickRoam(from: number, max: number): number {
  for (let tries = 0; tries < 10; tries += 1) {
    const x = Math.round(Math.random() * max);
    if (Math.abs(x - from) >= 48) return x;
  }
  return Math.round(Math.random() * max);
}

type Activity =
  | { kind: "walk"; from: number; to: number; then: "work" | "idle" }
  | { kind: "work" }
  | { kind: "break"; move: Move }
  | { kind: "idle"; move: Move };

const isIdle = (a: Activity) => a.kind === "idle" || (a.kind === "walk" && a.then === "idle");
const clamp = (x: number, max: number) => Math.min(Math.max(x, 0), Math.max(max, 0));

export function TopbarScene({ status }: { status: SyncStatus }) {
  const work = workForSkill(status.activeSkill, status.combatStyle);
  const syncLost = status.state !== "synced" && status.state !== "reading";
  const memory = useRef<PickerMemory>({ usedAt: {} });
  const idleSince = useRef(Date.now());
  const [act, setAct] = useState<Activity>({ kind: "idle", move: SIT });
  /** Bumped per activity so the strip remounts and its CSS animation starts over. */
  const [seq, setSeq] = useState(0);
  /** Cat's left (px) when not walking, and which way it faces. */
  const [pos, setPos] = useState(0);
  const [facing, setFacing] = useState<1 | -1>(1);
  /** The prop's left; which side the cat works it from. */
  const [prop, setProp] = useState(0);
  const [side, setSide] = useState<Side>("left");
  /** Bumped per spot so the prop remounts and pops in at its new place. */
  const [spotId, setSpotId] = useState(0);
  const [paused, setPaused] = useState(readPaused);
  const sceneRef = useRef<HTMLDivElement>(null);
  const moverRef = useRef<HTMLDivElement>(null);

  const go = useCallback((a: Activity) => {
    setAct(a);
    setSeq((s) => s + 1);
  }, []);

  /** Where the cat is right now, mid-walk included. */
  const currentLeft = useCallback(() => {
    const el = moverRef.current;
    const x = el ? parseFloat(getComputedStyle(el).left) : NaN;
    return Number.isFinite(x) ? x : pos;
  }, [pos]);

  /** Next idle move from `from`: roaming becomes a walk; a pounce turns round first if there's no room ahead. */
  const goIdle = useCallback(
    (from: number, dir: 1 | -1) => {
      const max = (sceneRef.current?.clientWidth ?? 0) - CAT_PX;
      const x = clamp(from, max);
      setPos(x);
      const move = pickIdle(memory.current, {
        now: Date.now(),
        idleSince: idleSince.current,
        syncLost,
      });
      if (move.id === ROAM.id) {
        const to = pickRoam(x, max);
        setFacing(to < x ? -1 : 1);
        go({ kind: "walk", from: x, to, then: "idle" });
        return;
      }
      if (move.advance) {
        const ahead = x + dir * move.advance * UNIT;
        if (ahead < 0 || ahead > max) dir = dir > 0 ? -1 : 1;
      }
      setFacing(dir);
      go({ kind: "idle", move });
    },
    [go, syncLost],
  );

  /** Move the prop to a new spot and send the cat there from `from`, to the near side. */
  const goWork = useCallback(
    (from: number, current: number | null) => {
      const next = pickProp(sceneRef.current?.clientWidth ?? 0, current);
      const nextSide: Side = from + CAT_PX / 2 > next + PROP_SIZE / 2 ? "right" : "left";
      const target = next + CAT_OFFSET[nextSide];
      setProp(next);
      setSide(nextSide);
      setSpotId((id) => id + 1);
      if (paused || Math.abs(from - target) < 2) {
        setPos(target);
        setFacing(nextSide === "right" ? -1 : 1);
        go({ kind: "work" });
        return;
      }
      setFacing(target < from ? -1 : 1);
      go({ kind: "walk", from, to: target, then: "work" });
    },
    [paused, go],
  );

  // An action appears → walk to it from wherever the cat is; it ends → back to idle moves where the cat stands.
  useLayoutEffect(() => {
    if (work && isIdle(act)) {
      goWork(act.kind === "walk" ? currentLeft() : pos, null);
    } else if (!work && !isIdle(act)) {
      idleSince.current = Date.now();
      goIdle(act.kind === "walk" ? currentLeft() : pos, facing);
    }
  }, [work, act, pos, facing, goWork, goIdle, currentLeft]);

  // The save stops syncing → fall asleep; it syncs again → wake up.
  const wasLost = useRef(syncLost);
  useEffect(() => {
    if (wasLost.current === syncLost) return;
    wasLost.current = syncLost;
    if (act.kind !== "idle") return;
    const asleep = act.move.glyph === "z";
    if (syncLost && !asleep) goIdle(pos, facing);
    if (!syncLost && asleep) {
      idleSince.current = Date.now();
      memory.current.justWoke = true;
      goIdle(pos, facing);
    }
  }, [syncLost, act, pos, facing, goIdle]);

  // Timers per activity (none while paused): walking, working until a break, the break, idle moves.
  useEffect(() => {
    if (paused) return;
    if (act.kind === "walk") {
      const el = moverRef.current;
      if (!el) return;
      const seconds = Math.abs(act.to - act.from) / WALK_PX_PER_S;
      const raf = requestAnimationFrame(() => {
        el.style.transition = `left ${seconds}s linear`;
        el.style.left = `${act.to}px`;
      });
      const done = window.setTimeout(() => {
        setPos(act.to);
        if (act.then === "work") {
          setFacing(side === "right" ? -1 : 1);
          go({ kind: "work" });
        } else {
          goIdle(act.to, act.to < act.from ? -1 : 1);
        }
      }, seconds * 1000 + 50);
      return () => {
        cancelAnimationFrame(raf);
        window.clearTimeout(done);
        el.style.transition = "";
      };
    }
    let ms: number;
    let next: () => void;
    if (act.kind === "work") {
      ms = between(WORK_BEFORE_BREAK);
      next = () => go({ kind: "break", move: pickBreak(memory.current) });
    } else if (act.kind === "break") {
      // After the break the prop moves on and the cat follows.
      ms = holdFor(act.move);
      next = () => goWork(pos, prop);
    } else {
      const move = act.move;
      ms = holdFor(move);
      next = () => {
        const x = move.advance ? pos + facing * move.advance * UNIT : pos;
        if (move.glyph === "z") {
          idleSince.current = Date.now();
          memory.current.justWoke = true;
        }
        goIdle(x, facing);
      };
    }
    const t = window.setTimeout(next, ms);
    return () => window.clearTimeout(t);
    // seq: a new activity restarts its timer even when it equals the last one.
  }, [act, seq, paused, pos, prop, side, facing, go, goIdle, goWork]);

  const togglePause = () => {
    const next = !paused;
    // Pausing mid-walk freezes the cat where it is; resuming walks on from there.
    if (next && act.kind === "walk") setAct({ ...act, from: currentLeft() });
    setPaused(next);
    try {
      localStorage.setItem(PAUSE_KEY, next ? "1" : "0");
    } catch {
      // Storage unavailable: pause just isn't remembered.
    }
  };

  const label = work
    ? [status.activeSkill, status.activeAction].filter(Boolean).join(" · ")
    : status.activeSkill
      ? status.activeSkill
      : "MelvorII Companion";

  const extras: Extras = { hat: new Date().getMonth() === 11, collar: true };
  let move: Move;
  let left = pos;
  if (act.kind === "walk") {
    move = ROAM;
    left = act.from;
  } else if (act.kind === "work") {
    move = work ?? ROAM;
  } else {
    move = act.move;
  }
  const flipped = facing < 0;
  const working = act.kind === "work";

  return (
    <div
      ref={sceneRef}
      className={paused ? "topbar-scene topbar-scene--paused" : "topbar-scene"}
      role="button"
      tabIndex={0}
      aria-pressed={paused}
      aria-label={`MelvorII Companion: ${label}. ${paused ? "Resume" : "Pause"} animation`}
      title={`${label} (click to ${paused ? "resume" : "pause"})`}
      onClick={togglePause}
      onKeyDown={(e) => {
        if (e.key === "Enter" || e.key === " ") {
          e.preventDefault();
          togglePause();
        }
      }}
    >
      <div className="topbar-terrain" aria-hidden="true" />
      {work && status.activeAction && !isIdle(act) ? (
        <div key={spotId} className="topbar-prop" style={{ left: prop }}>
          {/* --hit-dir flips the hit direction, so hits push the prop away from the cat. */}
          <div style={{ "--hit-dir": side === "right" ? -1 : 1 } as CSSProperties}>
            <div
              className={`topbar-prop-art${working ? " topbar-prop--active" : ""}${working && work.prop ? ` topbar-prop--${work.prop}` : ""}`}
              style={{ animationDuration: `${work.ms}ms` }}
            >
              <ItemIcon icon={status.activeActionIcon} name={status.activeAction} size={PROP_SIZE} />
            </div>
          </div>
        </div>
      ) : null}
      <div ref={moverRef} className="cat-mover" style={{ left }}>
        <div className={flipped ? "cat-flip cat-flip--left" : "cat-flip"}>
          <Sprite>
            <Frames key={seq} move={move} stride={BOX.w} extras={extras} flipped={flipped} />
          </Sprite>
        </div>
      </div>
      <span className="topbar-scene-label">{label}</span>
    </div>
  );
}
