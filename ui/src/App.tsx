import { useState } from "react";
import type { ItemSummary } from "./api/types";
import { AcquisitionTreeScreen } from "./screens/AcquisitionTreeScreen";
import { ItemDetailScreen } from "./screens/ItemDetailScreen";
import { ItemsScreen } from "./screens/ItemsScreen";
import { LoadoutScreen } from "./screens/LoadoutScreen";
import { useHost } from "./api/useHost";
import { lookupItem, items } from "./mock/items";
import { SaveSelectScreen } from "./screens/SaveSelectScreen";
import { AppShell } from "./shell/AppShell";
import type { ScreenId } from "./shell/AppShell";

const DEFAULT_ITEM = items[0];

export default function App() {
  const [screen, setScreen] = useState<ScreenId>("items");
  const [selectedId, setSelectedId] = useState<string>(DEFAULT_ITEM.id);
  const [pickingSave, setPickingSave] = useState(false);
  const host = useHost();

  const selectedItem = lookupItem(selectedId) ?? DEFAULT_ITEM;

  const handleSelect = (item: ItemSummary) => {
    setSelectedId(item.id);
    setScreen("detail");
  };

  const selectSave = async (id: string) => {
    await host.selectSave(id);
    setPickingSave(false);
  };

  if (host.mode === "connecting") {
    return <div className="boot">Connecting to the tool…</div>;
  }

  // Startup: several saves and none chosen yet. A choice is required before anything else.
  if (host.status.state === "selectSave") {
    return <SaveSelectScreen loadSaves={host.loadSaves} onSelect={selectSave} />;
  }

  return (
    <AppShell
      screen={screen}
      onNavigate={setScreen}
      status={host.status}
      mock={host.mode === "mock"}
      onStatusClick={() => setPickingSave(true)}
    >
      {pickingSave ? (
        <SaveSelectScreen
          loadSaves={host.loadSaves}
          onSelect={selectSave}
          onCancel={() => setPickingSave(false)}
        />
      ) : null}
      {!pickingSave && screen === "items" ? (
        <ItemsScreen selectedId={selectedId} onSelect={handleSelect} />
      ) : null}
      {!pickingSave && screen === "detail" ? (
        <ItemDetailScreen
          item={selectedItem}
          onShowTree={() => setScreen("tree")}
          onBack={() => setScreen("items")}
        />
      ) : null}
      {!pickingSave && screen === "tree" ? (
        <AcquisitionTreeScreen onBack={() => setScreen("detail")} />
      ) : null}
      {!pickingSave && screen === "loadout" ? <LoadoutScreen /> : null}
    </AppShell>
  );
}
