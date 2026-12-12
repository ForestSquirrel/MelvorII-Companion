import { useCallback, useState } from "react";
import type { ItemSummary } from "./api/types";
import { AcquisitionTreeScreen } from "./screens/AcquisitionTreeScreen";
import { ItemDetailScreen } from "./screens/ItemDetailScreen";
import { ItemsScreen } from "./screens/ItemsScreen";
import { CalculatorsScreen } from "./screens/CalculatorsScreen";
import { EnemiesScreen } from "./screens/EnemiesScreen";
import { SimulatorsScreen } from "./screens/SimulatorsScreen";
import { CombatSimScreen } from "./screens/CombatSimScreen";
import { QuestsScreen } from "./screens/QuestsScreen";
import { LiveScreen } from "./screens/LiveScreen";
import { MoneyScreen } from "./screens/MoneyScreen";
import { FoodScreen } from "./screens/FoodScreen";
import { PlannerScreen } from "./screens/PlannerScreen";
import { useHost } from "./api/useHost";
import { GameDataProvider, useGameData } from "./data/GameDataContext";
import { NavigationContext } from "./data/Navigation";
import { SaveSelectScreen } from "./screens/SaveSelectScreen";
import { AppShell } from "./shell/AppShell";
import type { ScreenId } from "./shell/AppShell";

export default function App() {
  const host = useHost();
  if (host.mode === "connecting") {
    return <div className="boot">Connecting to the tool…</div>;
  }
  return (
    <GameDataProvider mode={host.mode} status={host.status}>
      <Main host={host} />
    </GameDataProvider>
  );
}

function Main({ host }: { host: ReturnType<typeof useHost> }) {
  const { items, lookup } = useGameData();
  const [screen, setScreen] = useState<ScreenId>("items");
  const [selected, setSelected] = useState<{ id: string; type: "Item" | "Pet" } | undefined>();
  const [pickingSave, setPickingSave] = useState(false);
  const [enemyFocus, setEnemyFocus] = useState<{ kind: "enemy" | "area"; id: string; seq: number } | undefined>();
  const [calcTarget, setCalcTarget] = useState<{ skill: string; row: string; seq: number } | undefined>();
  // Stable: the tree re-lays out when its callbacks change.
  const openCalc = useCallback((skill: string, row: string) => {
    setCalcTarget({ skill, row, seq: Date.now() });
    setScreen("calc");
  }, []);

  const selectedItem = (selected ? lookup(selected.id, selected.type) : undefined) ?? items[0];

  const handleSelect = (item: ItemSummary) => {
    setSelected({ id: item.id, type: item.type });
    setScreen("detail");
  };

  const selectSave = async (id: string) => {
    await host.selectSave(id);
    setPickingSave(false);
  };

  // Startup: several saves and none chosen yet. A choice is required before anything else.
  if (host.status.state === "selectSave") {
    return <SaveSelectScreen loadSaves={host.loadSaves} onSelect={selectSave} />;
  }

  const openItem = (id: string) => {
    setSelected({ id, type: "Item" });
    setScreen("detail");
    setPickingSave(false);
  };
  const openEnemies = (kind: "enemy" | "area", id: string) => {
    setEnemyFocus({ kind, id, seq: Date.now() });
    setScreen("enemies");
    setPickingSave(false);
  };

  return (
    <NavigationContext.Provider
      value={{
        openItem,
        openEnemy: (id) => openEnemies("enemy", id),
        openArea: (id) => openEnemies("area", id),
        openPlanner: () => {
          setScreen("planner");
          setPickingSave(false);
        },
      }}
    >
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
        <ItemsScreen selectedId={selected?.id} onSelect={handleSelect} />
      ) : null}
      {!pickingSave && screen === "detail" && selectedItem ? (
        <ItemDetailScreen
          item={selectedItem}
          onShowTree={() => setScreen("tree")}
          onBack={() => setScreen("items")}
        />
      ) : null}
      {!pickingSave && screen === "tree" && selectedItem ? (
        <AcquisitionTreeScreen
          item={selectedItem}
          onBack={() => setScreen("detail")}
          onSelectItem={(id) => setSelected({ id, type: "Item" })}
          onOpenCalc={openCalc}
        />
      ) : null}
      {!pickingSave && screen === "enemies" ? (
        <EnemiesScreen
          hostConnected={host.mode === "host"}
          focus={enemyFocus}
          onOpenItem={(id) => {
            setSelected({ id, type: "Item" });
            setScreen("detail");
          }}
        />
      ) : null}
      {!pickingSave && screen === "calc" ? <CalculatorsScreen hostConnected={host.mode === "host"} target={calcTarget} /> : null}
      {!pickingSave && screen === "sim" ? <SimulatorsScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && screen === "combatsim" ? <CombatSimScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && screen === "quests" ? <QuestsScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && screen === "live" ? <LiveScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && screen === "money" ? <MoneyScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && screen === "food" ? <FoodScreen hostConnected={host.mode === "host"} /> : null}
      {!pickingSave && screen === "planner" ? <PlannerScreen hostConnected={host.mode === "host"} onOpenCalc={openCalc} /> : null}
    </AppShell>
    </NavigationContext.Provider>
  );
}
