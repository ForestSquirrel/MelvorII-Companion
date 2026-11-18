import { api } from "../api/client";
import type { EquipmentState } from "../api/types";
import { GearEditor } from "../components/combat/GearEditor";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { CombatPanel } from "./CombatPanel";

export function LoadoutScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const state = useFetch<EquipmentState>(hostConnected ? api.equipment : null, `equipment@${version}`);
  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Loadouts need the tool running</div>
          <div className="empty-state-text">Start MelvorCalc.exe (or `melvor-cli serve`) to load your gear.</div>
        </div>
      </div>
    );
  }
  if (!state.value) return <div className="screen"><p className="empty-inline">{state.error ?? "Loading gear…"}</p></div>;
  return (
    <div className="screen loadout-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Combat</h1>
          <p className="screen-subtitle">
            Click a slot to pick its item (owned gear first). The stats, effects and the fight against every enemy update as you change
            gear. The Combat simulator uses the same loadout. Changes stay in the tool (equipping in game is Phase 4).
          </p>
        </div>
      </header>
      <CombatPanel version={version} gearPanel={<GearEditor state={state.value} />} />
    </div>
  );
}
