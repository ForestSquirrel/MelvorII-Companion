import { useState } from "react";
import type { ItemSummary } from "./api/types";
import { AcquisitionTreeScreen } from "./screens/AcquisitionTreeScreen";
import { ItemDetailScreen } from "./screens/ItemDetailScreen";
import { ItemsScreen } from "./screens/ItemsScreen";
import { LoadoutScreen } from "./screens/LoadoutScreen";
import { lookupItem, items } from "./mock/items";
import { mockSyncStatus } from "./mock/status";
import { AppShell } from "./shell/AppShell";
import type { ScreenId } from "./shell/AppShell";

const DEFAULT_ITEM = items[0];

export default function App() {
  const [screen, setScreen] = useState<ScreenId>("items");
  const [selectedId, setSelectedId] = useState<string>(DEFAULT_ITEM.id);

  const selectedItem = lookupItem(selectedId) ?? DEFAULT_ITEM;

  const handleSelect = (item: ItemSummary) => {
    setSelectedId(item.id);
    setScreen("detail");
  };

  return (
    <AppShell screen={screen} onNavigate={setScreen} status={mockSyncStatus}>
      {screen === "items" ? (
        <ItemsScreen selectedId={selectedId} onSelect={handleSelect} />
      ) : null}
      {screen === "detail" ? (
        <ItemDetailScreen
          item={selectedItem}
          onShowTree={() => setScreen("tree")}
          onBack={() => setScreen("items")}
        />
      ) : null}
      {screen === "tree" ? (
        <AcquisitionTreeScreen onBack={() => setScreen("detail")} />
      ) : null}
      {screen === "loadout" ? <LoadoutScreen /> : null}
    </AppShell>
  );
}
