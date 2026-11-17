import { createContext, useContext } from "react";

export interface Navigation {
  openItem: (id: string) => void;
  /** Enemies screen, focused on an enemy. */
  openEnemy: (id: string) => void;
  /** Enemies screen, focused on a combat area or dungeon. */
  openArea: (id: string) => void;
}

/** Lets any chip navigate (Ctrl/Cmd+click) without threading callbacks through every screen. */
export const NavigationContext = createContext<Navigation>({ openItem: () => {}, openEnemy: () => {}, openArea: () => {} });

export function useNavigation() {
  return useContext(NavigationContext);
}
