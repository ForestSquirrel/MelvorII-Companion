// SPDX-License-Identifier: MIT
export interface HorizonNode {
  id: string;
  x: number;
  y: number;
  label: string;
}

export interface HorizonFrame {
  goal: string;
  revision: string;
  planning: boolean;
  nodes: HorizonNode[];
  edges: [string, string][];
  trail: string[];
  plan: string[];
  horizon: number;
  goalX: number;
  progress: number;
  /** Seconds for the current predicted step. Zero disables extrapolation. */
  interval: number;
  /** Maximum share of the whole plan covered by the current timed action. */
  stepShare?: number;
}

export class HorizonBar {
  constructor(canvas: HTMLCanvasElement, invalidate: () => void);
  still: boolean;
  sync(data: HorizonFrame): void;
  draw(seconds: number): void;
  destroy(): void;
}
