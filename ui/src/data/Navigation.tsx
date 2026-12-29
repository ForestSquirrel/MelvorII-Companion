// SPDX-License-Identifier: MIT
import { createContext, useContext } from "react";
import type { OptimizeCandidate, TrainingSelection } from "../api/types";

export interface TrainingLink {
  skill: string;
  trainWith?: string[];
  targetLevel: number;
  trainAt: TrainingSelection;
  enemyName: string;
  gear: OptimizeCandidate;
}

export interface GuildLink {
  mode: "task" | "skilltask";
  id: string;
}

export type PlannerScreenId = "classic" | "planner";

export interface Navigation {
  openItem: (id: string) => void;
  /** Enemies screen, focused on an enemy. */
  openEnemy: (id: string) => void;
  /** Enemies screen, focused on a combat area or dungeon. */
  openArea: (id: string) => void;
  openPlanner: (screen: PlannerScreenId) => void;
  openGuildTask: (link: GuildLink) => void;
  openTraining: (link: TrainingLink) => void;
}

/** Lets any chip navigate (Ctrl/Cmd+click) without threading callbacks through every screen. */
export const NavigationContext = createContext<Navigation>({
  openItem: () => {}, openEnemy: () => {}, openArea: () => {}, openPlanner: () => {}, openGuildTask: () => {}, openTraining: () => {},
});

export function useNavigation() {
  return useContext(NavigationContext);
}
