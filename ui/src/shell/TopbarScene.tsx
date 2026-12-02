import {
  useCallback,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
} from "react";
import type { CSSProperties, ReactNode } from "react";
import type { SyncStatus } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";

/**
 * Top bar scene: the orange app-icon cat on a strip of terrain. With no active action it roams
 * back and forth; with one it walks to the left end, the action's game icon appears beside it and
 * it loops a generic pose for that skill. Sprites are pixel rects drawn in code (16-unit grid,
 * 2 px per unit); frames are cycled by CSS keyframes, so nothing re-renders per frame.
 */

type Pose = "swing" | "cast" | "attack" | "craft" | "gaze";

/** Active skill → pose. Skills not listed use "craft"; Agility just roams. */
const SKILL_POSE: Record<string, Pose | null> = {
  woodcutting: "swing",
  mining: "swing",
  farming: "swing",
  fishing: "cast",
  combat: "attack",
  slayer: "attack",
  astrology: "gaze",
  summoning: "gaze",
  magic: "gaze",
  agility: null,
};

function poseForSkill(skill: string | undefined): Pose | null {
  if (!skill) return null;
  const key = skill.trim().toLowerCase();
  return key in SKILL_POSE ? SKILL_POSE[key] : "craft";
}

// ---------- Pixel art ----------

/** x, y, w, h, colour. */
type Px = readonly [number, number, number, number, string];

interface Frame {
  /** Silhouette rects: drawn with a 1-unit outline that merges across rects. */
  sil: Px[];
  /** Detail rects drawn on top, no outline. */
  det: Px[];
  /** Eye rect (blinks). */
  eye: Px;
  /** Whole-frame horizontal nudge (lunge). */
  dx?: number;
}

const OUTLINE = "#24160f";
const FUR = "#f0902f";
const STRIPE = "#c4651d";
const CREAM = "#ffe3b5";
const PINK = "#f49aa6";
const EYE = "#14100c";
const WOOD = "#8b5a2b";
const STEEL = "#c3cad6";
const STEEL_DARK = "#7d8796";
const BLADE = "#e6ebf2";
const GOLD = "#e0b25a";
const LINE = "#8f9bb0";
const BOBBER = "#e36d6d";
const WATER = "#7aa2f7";
const SPARK = "#ffd76a";

const f = (x: number, y: number, w: number, h: number, c: string = FUR): Px => [
  x,
  y,
  w,
  h,
  c,
];
const dot = (x: number, y: number, c: string): Px => [x, y, 1, 1, c];

// Standing cat, facing right: body x3-10, head x9-14, feet on row 14.
const STAND_SIL: Px[] = [
  f(3, 8, 8, 4),
  f(9, 4, 6, 6),
  f(9, 2, 2, 2),
  f(13, 2, 2, 2),
  f(1, 4, 1, 5),
  f(2, 8, 1, 1),
];
const STAND_DET: Px[] = [
  f(5, 8, 1, 2, STRIPE),
  f(7, 8, 1, 2, STRIPE),
  f(11, 4, 2, 1, STRIPE),
  f(12, 8, 3, 1, CREAM),
  dot(14, 7, PINK),
  dot(10, 3, PINK),
  dot(13, 3, PINK),
  f(5, 11, 5, 1, CREAM),
  dot(1, 4, CREAM),
];
const STAND_EYE: Px = f(13, 6, 1, 2, EYE);

/** A leg on the ground (with cream paw) or lifted mid-stride. */
function legs(down: number[], up: number[] = []): { sil: Px[]; det: Px[] } {
  return {
    sil: [...down.map((x) => f(x, 12, 1, 3)), ...up.map((x) => f(x, 12, 1, 2))],
    det: [
      ...down.map((x) => dot(x, 14, CREAM)),
      ...up.map((x) => dot(x, 13, CREAM)),
    ],
  };
}

function stand(
  legSet: { sil: Px[]; det: Px[] },
  extraSil: Px[] = [],
  extraDet: Px[] = [],
  dx?: number,
): Frame {
  return {
    sil: [...STAND_SIL, ...legSet.sil, ...extraSil],
    det: [...STAND_DET, ...legSet.det, ...extraDet],
    eye: STAND_EYE,
    dx,
  };
}

const PLANTED = legs([3, 5, 8, 10]);
/** Front paw reaching forward to hold a tool at (14, 10). */
const ARM_SIL: Px[] = [f(11, 10, 4, 1)];
const ARM_DET: Px[] = [dot(14, 10, CREAM)];

const WALK: Frame[] = [
  stand(legs([3, 10], [5, 8])),
  stand(legs([4, 9])),
  stand(legs([5, 8], [3, 10])),
  stand(legs([4, 9])),
];

// Sitting cat, facing right: body x4-9, head x7-12.
const SIT_SIL: Px[] = [
  f(4, 7, 6, 7),
  f(3, 10, 2, 4),
  f(7, 2, 6, 6),
  f(7, 0, 2, 2),
  f(11, 0, 2, 2),
  f(0, 13, 4, 1),
  f(0, 11, 1, 2),
  f(8, 11, 1, 3),
];
const SIT_DET: Px[] = [
  dot(12, 5, PINK),
  f(10, 6, 3, 1, CREAM),
  f(8, 8, 2, 3, CREAM),
  f(5, 8, 1, 2, STRIPE),
  f(5, 11, 2, 1, STRIPE),
  f(9, 2, 2, 1, STRIPE),
  dot(8, 0, PINK),
  dot(11, 0, PINK),
  dot(8, 13, CREAM),
  dot(0, 11, CREAM),
];
const SIT_EYE: Px = f(11, 4, 1, 2, EYE);

function sit(extraSil: Px[], extraDet: Px[]): Frame {
  return {
    sil: [...SIT_SIL, ...extraSil],
    det: [...SIT_DET, ...extraDet],
    eye: SIT_EYE,
  };
}

const SIT_IDLE = sit([f(10, 11, 1, 3)], [dot(10, 13, CREAM)]);
/** Front paw raised to hold a tool at (11, 9). */
const SIT_ARM_SIL: Px[] = [f(10, 9, 2, 1)];
const SIT_ARM_DET: Px[] = [dot(11, 9, CREAM)];

const ROD: Px[] = [12, 13, 14, 15, 16, 17].map((x, i) => dot(x, 8 - i, WOOD));

const POSES: Record<Pose, { frames: Frame[]; ms: number }> = {
  swing: {
    ms: 900,
    frames: [
      stand(PLANTED, ARM_SIL, [
        ...ARM_DET,
        f(15, 4, 1, 6, WOOD),
        f(16, 3, 2, 3, STEEL),
        dot(18, 4, STEEL_DARK),
      ]),
      stand(PLANTED, ARM_SIL, [
        ...ARM_DET,
        dot(15, 9, WOOD),
        dot(16, 8, WOOD),
        dot(17, 7, WOOD),
        f(17, 5, 2, 2, STEEL),
        f(19, 5, 1, 2, STEEL_DARK),
      ]),
      stand(PLANTED, ARM_SIL, [
        ...ARM_DET,
        f(15, 10, 4, 1, WOOD),
        f(19, 9, 2, 3, STEEL),
        dot(21, 8, SPARK),
      ]),
    ],
  },
  attack: {
    ms: 1000,
    frames: [
      stand(PLANTED, ARM_SIL, [
        ...ARM_DET,
        f(14, 9, 3, 1, GOLD),
        f(15, 2, 1, 7, BLADE),
      ]),
      stand(
        PLANTED,
        ARM_SIL,
        [...ARM_DET, f(15, 9, 1, 3, GOLD), f(16, 10, 4, 1, BLADE)],
        1,
      ),
      stand(PLANTED, ARM_SIL, [
        ...ARM_DET,
        dot(15, 10, GOLD),
        dot(16, 11, BLADE),
        dot(17, 12, BLADE),
        dot(18, 13, BLADE),
      ]),
    ],
  },
  cast: {
    ms: 1800,
    frames: [
      sit(SIT_ARM_SIL, [
        ...SIT_ARM_DET,
        ...ROD,
        f(18, 4, 1, 8, LINE),
        dot(18, 12, BOBBER),
      ]),
      sit(SIT_ARM_SIL, [
        ...SIT_ARM_DET,
        ...ROD,
        f(18, 4, 1, 9, LINE),
        dot(18, 13, BOBBER),
        dot(17, 14, WATER),
        dot(19, 14, WATER),
      ]),
      sit(SIT_ARM_SIL, [
        ...SIT_ARM_DET,
        ...ROD,
        f(18, 4, 1, 8, LINE),
        dot(18, 12, BOBBER),
      ]),
    ],
  },
  craft: {
    ms: 700,
    frames: [
      sit(SIT_ARM_SIL, [
        ...SIT_ARM_DET,
        dot(12, 8, WOOD),
        dot(13, 7, WOOD),
        f(13, 5, 3, 2, STEEL_DARK),
      ]),
      sit(SIT_ARM_SIL, [
        ...SIT_ARM_DET,
        f(12, 9, 2, 1, WOOD),
        f(14, 8, 2, 3, STEEL_DARK),
        dot(17, 7, SPARK),
        dot(17, 10, SPARK),
      ]),
    ],
  },
  gaze: {
    ms: 1500,
    frames: [
      sit(
        [f(10, 11, 1, 3)],
        [dot(10, 13, CREAM), dot(15, 2, SPARK), dot(19, 6, SPARK)],
      ),
      sit(
        [f(10, 11, 1, 3)],
        [dot(10, 13, CREAM), dot(17, 0, SPARK), dot(15, 5, SPARK)],
      ),
      sit(
        [f(10, 11, 1, 3)],
        [dot(10, 13, CREAM), dot(19, 2, SPARK), dot(17, 4, SPARK)],
      ),
    ],
  },
};

function rects(
  list: Px[],
  keyPrefix: string,
  color?: string,
  grow = 0,
): ReactNode[] {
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

function FrameArt({ frame }: { frame: Frame }) {
  return (
    <g transform={frame.dx ? `translate(${frame.dx} 0)` : undefined}>
      {rects(frame.sil, "o", OUTLINE, 1)}
      {rects(frame.sil, "s")}
      {rects(frame.det, "d")}
      <rect
        className="cat-eye"
        x={frame.eye[0]}
        y={frame.eye[1]}
        width={frame.eye[2]}
        height={frame.eye[3]}
        fill={frame.eye[4]}
      />
    </g>
  );
}

/**
 * Cycles frames with CSS: the frames sit side by side, `stride` units apart, and the strip slides
 * one stride per step behind the sprite's viewBox, so exactly one frame is always on screen.
 */
function Frames({
  frames,
  ms,
  stride,
}: {
  frames: Frame[];
  ms: number;
  stride: number;
}) {
  const n = frames.length;
  const style = {
    "--strip": `${-n * stride}px`,
    animationDuration: `${ms}ms`,
    animationTimingFunction: `steps(${n})`,
  } as CSSProperties;
  return (
    <g className={n > 1 ? "cat-strip" : undefined} style={style}>
      {frames.map((frame, i) => (
        <g key={i} transform={i ? `translate(${i * stride} 0)` : undefined}>
          <FrameArt frame={frame} />
        </g>
      ))}
    </g>
  );
}

/** Units: the cat alone is 16 wide, action poses reach to x≈21 with their tool. */
const UNIT = 2;
const CAT_BOX = { w: 18, h: 17 };
const ACT_BOX = { w: 23, h: 17 };

function Sprite({
  box,
  children,
}: {
  box: { w: number; h: number };
  children: ReactNode;
}) {
  return (
    <svg
      className="cat-sprite"
      viewBox={`-1 -1 ${box.w} ${box.h}`}
      width={box.w * UNIT}
      height={box.h * UNIT}
      shapeRendering="crispEdges"
      aria-hidden="true"
    >
      {children}
    </svg>
  );
}

// ---------- Scene ----------

type Phase = "roam" | "approach" | "act";

/** Walking speed, px per second (matches the roam keyframes on a typical bar). */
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
const CAT_OFFSET = { left: -48, right: PROP_SIZE - 2 } as const;
type Side = keyof typeof CAT_OFFSET;
/** How long the cat works one spot before the prop moves elsewhere. */
const RELOCATE_MS = 20_000;

/** A random grid spot for the prop with room for the cat on either side, away from `current`. */
function pickProp(sceneWidth: number, current: number | null): number {
  const min = Math.ceil(-CAT_OFFSET.left / GRID) * GRID;
  const tiles = Math.floor(
    (sceneWidth - min - CAT_OFFSET.right - ACT_BOX.w * UNIT - 4) / GRID,
  );
  if (tiles <= 0) return min;
  const far = tiles > 8 ? GRID * 4 : GRID;
  for (let tries = 0; tries < 20; tries += 1) {
    const x = min + Math.floor(Math.random() * (tiles + 1)) * GRID;
    if (current === null || Math.abs(x - current) >= far) return x;
  }
  return min;
}

export function TopbarScene({ status }: { status: SyncStatus }) {
  const pose = poseForSkill(status.activeSkill);
  const [phase, setPhase] = useState<Phase>("roam");
  /** Where the current walk starts (cat's left, px); the prop's left; which side the cat works from. */
  const [fromX, setFromX] = useState(0);
  const [prop, setProp] = useState(0);
  const [side, setSide] = useState<Side>("left");
  const spot = prop + CAT_OFFSET[side];
  /** Bumped per spot so the prop remounts and pops in at its new place. */
  const [spotId, setSpotId] = useState(0);
  const [paused, setPaused] = useState(readPaused);
  const sceneRef = useRef<HTMLDivElement>(null);
  const moverRef = useRef<HTMLDivElement>(null);

  /** Move the prop to a new spot and send the cat walking there from `from`, to the near side. */
  const walkTo = useCallback(
    (from: number, current: number | null) => {
      const next = pickProp(sceneRef.current?.clientWidth ?? 0, current);
      const nextSide: Side =
        from + CAT_BOX.w > next + PROP_SIZE / 2 ? "right" : "left";
      const target = next + CAT_OFFSET[nextSide];
      setProp(next);
      setSide(nextSide);
      setSpotId((id) => id + 1);
      if (paused || Math.abs(from - target) < 2) {
        setPhase("act");
        return;
      }
      setFromX(from);
      setPhase("approach");
    },
    [paused],
  );

  // Pose appears → pick a spot and walk there from wherever the roaming cat is; pose gone → roam.
  useLayoutEffect(() => {
    if (pose === null) {
      setPhase("roam");
      return;
    }
    if (phase !== "roam") return;
    walkTo(moverRef.current?.offsetLeft ?? 0, null);
  }, [pose, phase, walkTo]);

  // Walking: slide from fromX to the spot at walking speed, then start the pose.
  useEffect(() => {
    if (phase !== "approach") return;
    const el = moverRef.current;
    if (!el) return;
    const seconds = Math.abs(spot - fromX) / WALK_PX_PER_S;
    const raf = requestAnimationFrame(() => {
      el.style.transition = `left ${seconds}s linear`;
      el.style.left = `${spot}px`;
    });
    const done = window.setTimeout(() => setPhase("act"), seconds * 1000 + 50);
    return () => {
      cancelAnimationFrame(raf);
      window.clearTimeout(done);
      el.style.transition = "";
    };
  }, [phase, fromX, spot]);

  // Working: after a while the prop moves to another spot and the cat follows.
  useEffect(() => {
    if (phase !== "act" || paused) return;
    const t = window.setTimeout(() => walkTo(spot, prop), RELOCATE_MS);
    return () => window.clearTimeout(t);
  }, [phase, paused, spot, prop, walkTo]);

  const togglePause = () => {
    const next = !paused;
    setPaused(next);
    try {
      localStorage.setItem(PAUSE_KEY, next ? "1" : "0");
    } catch {
      // Storage unavailable: pause just isn't remembered.
    }
  };

  const label = pose
    ? [status.activeSkill, status.activeAction].filter(Boolean).join(" · ")
    : status.activeSkill
      ? status.activeSkill
      : "MelvorII Companion";

  let mover: ReactNode;
  if (phase === "act" && pose) {
    const p = POSES[pose];
    mover = (
      <div ref={moverRef} className="cat-mover" style={{ left: spot }}>
        <div
          className={side === "right" ? "cat-flip cat-flip--left" : "cat-flip"}
        >
          <Sprite box={ACT_BOX}>
            <Frames frames={p.frames} ms={p.ms} stride={ACT_BOX.w} />
          </Sprite>
        </div>
      </div>
    );
  } else if (phase === "approach") {
    mover = (
      <div ref={moverRef} className="cat-mover" style={{ left: fromX }}>
        <div className={spot < fromX ? "cat-flip cat-flip--left" : "cat-flip"}>
          <Sprite box={CAT_BOX}>
            <Frames frames={WALK} ms={600} stride={CAT_BOX.w} />
          </Sprite>
        </div>
      </div>
    );
  } else {
    mover = (
      <div ref={moverRef} className="cat-mover cat-mover--roam">
        <div className="cat-flip cat-flip--roam">
          <Sprite box={CAT_BOX}>
            <g className="cat-roam-walk">
              <Frames frames={WALK} ms={600} stride={CAT_BOX.w} />
            </g>
            <g className="cat-roam-sit">
              <FrameArt frame={SIT_IDLE} />
            </g>
          </Sprite>
        </div>
      </div>
    );
  }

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
      {pose && status.activeAction && phase !== "roam" ? (
        <div key={spotId} className="topbar-prop" style={{ left: prop }}>
          {/* --hit-dir flips the hit direction, so hits push the prop away from the cat. */}
          <div style={{ "--hit-dir": side === "right" ? -1 : 1 } as CSSProperties}>
            <div
              className={`topbar-prop-art topbar-prop--${pose}${phase === "act" ? " topbar-prop--active" : ""}`}
              style={{ animationDuration: `${POSES[pose].ms}ms` }}
            >
              <ItemIcon
                icon={status.activeActionIcon}
                name={status.activeAction}
                size={PROP_SIZE}
              />
            </div>
          </div>
        </div>
      ) : null}
      {mover}
      <span className="topbar-scene-label">{label}</span>
    </div>
  );
}
