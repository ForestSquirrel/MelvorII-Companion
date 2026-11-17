import { createContext, useContext } from "react";

/** Lets any item chip open an item (Ctrl/Cmd+click) without threading callbacks through every screen. */
export const NavigationContext = createContext<{ openItem: (id: string) => void }>({ openItem: () => {} });

export function useNavigation() {
  return useContext(NavigationContext);
}
