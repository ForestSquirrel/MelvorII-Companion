import {
  ACCENT,
  CREAM,
  HAT,
  EYE,
  PINK,
  STRIPE,
  dot,
  f,
  shift,
  type Px,
} from "./palette";

/** One drawn frame of the cat. */
export interface Frame {
  /** Silhouette rects: drawn with a 1-unit outline that merges across rects. */
  sil: Px[];
  /** Detail rects drawn on top, no outline. */
  det: Px[];
  /** Open eyes (they blink). Closed eyes are detail rects. */
  eyes: Px[];
  /** Whole-frame nudge, units (a lunge, a hop). */
  dx?: number;
  dy?: number;
  /** Mirror the frame around the cat's middle (chasing its tail). */
  mirror?: boolean;
  /** Top-left of the gap between the ears: where the December hat goes. */
  hat?: readonly [number, number];
  /** Left of the neck: where the theme collar (2 units) goes. */
  collar?: readonly [number, number];
  /** Drawn behind the cat and not moved by dx/dy (the agility hurdle). */
  fixed?: Px[];
}

/** Legs: x of each leg on the ground (with a cream paw), lifted mid-stride, or bent (2 tall, crouch/stretch). */
export interface LegSet {
  sil: Px[];
  det: Px[];
}

export function legs(down: number[], up: number[] = [], bent: number[] = []): LegSet {
  return {
    sil: [
      ...down.map((x) => f(x, 12, 1, 3)),
      ...up.map((x) => f(x, 12, 1, 2)),
      ...bent.map((x) => f(x, 13, 1, 2)),
    ],
    det: [
      ...down.map((x) => dot(x, 14, CREAM)),
      ...up.map((x) => dot(x, 13, CREAM)),
      ...bent.map((x) => dot(x, 14, CREAM)),
    ],
  };
}

// ---------- Standing, facing right: body x3-10, head x9-14, feet on row 14 ----------

const TAIL_SIL: Px[] = [f(1, 4, 1, 5), f(2, 8, 1, 1)];
const TAIL_DET: Px[] = [dot(1, 4, CREAM)];
const BACK_SIL: Px[] = [f(3, 8, 6, 4)];
const BACK_DET: Px[] = [f(5, 8, 1, 2, STRIPE), f(7, 8, 1, 2, STRIPE), f(5, 11, 4, 1, CREAM)];
const FRONT_SIL: Px[] = [f(9, 8, 2, 4)];
const FRONT_DET: Px[] = [dot(9, 11, CREAM)];
const HEAD_SIL: Px[] = [f(9, 4, 6, 6), f(9, 2, 2, 2), f(13, 2, 2, 2)];
const HEAD_DET: Px[] = [
  f(11, 4, 2, 1, STRIPE),
  f(12, 8, 3, 1, CREAM),
  dot(14, 7, PINK),
  dot(10, 3, PINK),
  dot(13, 3, PINK),
];
const HEAD_EYES: Px[] = [f(13, 6, 1, 2, EYE)];

export interface StandOpts {
  legs: LegSet;
  /** Vertical offsets of the parts (units, + is down). `body` moves everything but the legs (crouch). */
  body?: number;
  head?: number;
  front?: number;
  tail?: number;
  sil?: Px[];
  det?: Px[];
  /** Replaces the open eyes (pass [] with a closed eye in `det`). */
  eyes?: Px[];
  dx?: number;
  dy?: number;
  fixed?: Px[];
}

export function stand(o: StandOpts): Frame {
  const b = o.body ?? 0;
  const head = b + (o.head ?? 0);
  const front = b + (o.front ?? 0);
  const tail = b + (o.tail ?? 0);
  return {
    sil: [
      ...shift(TAIL_SIL, 0, tail),
      ...shift(BACK_SIL, 0, b),
      ...shift(FRONT_SIL, 0, front),
      ...shift(HEAD_SIL, 0, head),
      ...o.legs.sil,
      ...(o.sil ?? []),
    ],
    det: [
      ...shift(TAIL_DET, 0, tail),
      ...shift(BACK_DET, 0, b),
      ...shift(FRONT_DET, 0, front),
      ...shift(HEAD_DET, 0, head),
      ...o.legs.det,
      ...(o.det ?? []),
    ],
    eyes: o.eyes ?? shift(HEAD_EYES, 0, head),
    dx: o.dx,
    dy: o.dy,
    hat: [11, 2 + head],
    collar: [11, 9 + head],
    fixed: o.fixed,
  };
}

export const PLANTED = legs([3, 5, 8, 10]);
/** Crouched: body one unit lower on bent legs. */
export const CROUCHED = legs([], [], [3, 5, 8, 10]);
/** Front paw reaching forward to hold a tool at (14, 10). */
export const ARM_SIL: Px[] = [f(11, 10, 4, 1)];
export const ARM_DET: Px[] = [dot(14, 10, CREAM)];

export const WALK: Frame[] = [
  stand({ legs: legs([3, 10], [5, 8]) }),
  stand({ legs: legs([4, 9]) }),
  stand({ legs: legs([5, 8], [3, 10]) }),
  stand({ legs: legs([4, 9]) }),
];

// ---------- Sitting, facing right: body x4-9, head x7-12 ----------

const SIT_SIL: Px[] = [
  f(4, 7, 6, 7),
  f(3, 10, 2, 4),
  f(7, 2, 6, 6),
  f(7, 0, 2, 2),
  f(11, 0, 2, 2),
  f(0, 13, 4, 1),
  f(8, 11, 1, 3),
];
const SIT_DET: Px[] = [
  f(8, 8, 2, 3, CREAM),
  f(5, 8, 1, 2, STRIPE),
  f(5, 11, 2, 1, STRIPE),
  f(9, 2, 2, 1, STRIPE),
  dot(8, 0, PINK),
  dot(11, 0, PINK),
  dot(8, 13, CREAM),
];
/** Tail tip: up at the end of the tail (0) or flicked one unit in (1). */
const SIT_TAIL: Record<0 | 1, { sil: Px[]; det: Px[] }> = {
  0: { sil: [f(0, 11, 1, 2)], det: [dot(0, 11, CREAM)] },
  1: { sil: [f(1, 11, 1, 2)], det: [dot(1, 11, CREAM)] },
};

/** Face: in profile (side), turned to the viewer (front), or eyes shut with a yawn (yawn). */
export type Face = "side" | "front" | "shut" | "yawn";
const SIT_FACE: Record<Face, { det: Px[]; eyes: Px[] }> = {
  side: { det: [dot(12, 5, PINK), f(10, 6, 3, 1, CREAM)], eyes: [f(11, 4, 1, 2, EYE)] },
  front: {
    det: [f(9, 5, 2, 1, PINK), f(8, 6, 4, 1, CREAM)],
    eyes: [f(8, 4, 1, 2, EYE), f(11, 4, 1, 2, EYE)],
  },
  shut: { det: [dot(12, 5, PINK), f(10, 6, 3, 1, CREAM), dot(11, 5, EYE)], eyes: [] },
  yawn: {
    det: [dot(12, 4, PINK), f(10, 6, 3, 1, CREAM), f(11, 5, 2, 1, PINK), dot(11, 4, EYE)],
    eyes: [],
  },
};

export interface SitOpts {
  sil?: Px[];
  det?: Px[];
  face?: Face;
  tail?: 0 | 1;
  dx?: number;
  mirror?: boolean;
}

export function sit(o: SitOpts = {}): Frame {
  const tail = SIT_TAIL[o.tail ?? 0];
  const face = SIT_FACE[o.face ?? "side"];
  return {
    sil: [...SIT_SIL, ...tail.sil, ...(o.sil ?? [])],
    det: [...SIT_DET, ...tail.det, ...face.det, ...(o.det ?? [])],
    eyes: face.eyes,
    dx: o.dx,
    mirror: o.mirror,
    hat: [9, 0],
    collar: [8, 7],
  };
}

/** The second front paw down (sitting idle). */
export const SIT_PAW_SIL: Px[] = [f(10, 11, 1, 3)];
export const SIT_PAW_DET: Px[] = [dot(10, 13, CREAM)];
/** Front paw raised to hold a tool at (11, 9). */
export const SIT_ARM_SIL: Px[] = [f(10, 9, 2, 1)];
export const SIT_ARM_DET: Px[] = [dot(11, 9, CREAM)];

export function sitIdle(o: Omit<SitOpts, "sil" | "det"> & { det?: Px[] } = {}): Frame {
  return sit({ ...o, sil: SIT_PAW_SIL, det: [...SIT_PAW_DET, ...(o.det ?? [])] });
}

export function sitWorking(det: Px[], o: Omit<SitOpts, "sil" | "det"> = {}): Frame {
  return sit({ ...o, sil: SIT_ARM_SIL, det: [...SIT_ARM_DET, ...det] });
}

// ---------- Lying (asleep), facing right: flat body 4 units tall ----------

/** Asleep, curled up; `breath` raises the back one unit. */
export function lie(breath = false): Frame {
  return {
    sil: [
      f(2, 11, 10, 4),
      f(10, 10, 5, 5),
      f(10, 8, 2, 2),
      f(13, 8, 2, 2),
      f(0, 13, 2, 2),
      ...(breath ? [f(4, 10, 5, 1)] : []),
    ],
    det: [
      f(5, breath ? 10 : 11, 1, 2, STRIPE),
      f(8, breath ? 10 : 11, 1, 2, STRIPE),
      f(11, 10, 2, 1, STRIPE),
      dot(11, 9, PINK),
      dot(13, 9, PINK),
      f(12, 12, 2, 1, EYE),
      dot(14, 13, PINK),
      f(2, 14, 7, 1, CREAM),
      f(11, 14, 4, 1, CREAM),
      dot(0, 13, CREAM),
    ],
    eyes: [],
    hat: [12, 8],
    collar: [10, 13],
  };
}

/** December hat at a frame's `hat` anchor: a red 3×2 cap drooping back to a cream pom (silhouette rects). */
export function hatRects([x, y]: readonly [number, number]): Px[] {
  return [f(x, y, 2, 1, HAT), f(x - 1, y + 1, 3, 1, HAT), dot(x - 1, y, CREAM)];
}

/** Theme collar at a frame's `collar` anchor (2 units, the theme's accent). */
export function collarRects([x, y]: readonly [number, number]): Px[] {
  return [f(x, y, 2, 1, ACCENT)];
}
