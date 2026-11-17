import type { SyncStatus } from "../api/types";

/** Mock host/save status shown in the top bar. */
export const mockSyncStatus: SyncStatus = {
  gameVersion: "0.11.6-alpha.1",
  saveReadAt: "2026-11-17T09:42:13Z",
  characterName: "Aria the Unlucky",
  state: "synced",
};

/** All four badge states, useful when previewing the sync badge in isolation. */
export const mockSyncStates: SyncStatus[] = [
  { gameVersion: "0.11.6-alpha.1", state: "noSave", message: "No save file found" },
  mockSyncStatus,
  {
    gameVersion: "0.11.6-alpha.1",
    characterName: "Aria the Unlucky",
    state: "reading",
    message: "Reading save file…",
  },
  {
    gameVersion: "0.11.6-alpha.1",
    characterName: "Aria the Unlucky",
    state: "error",
    message: "Save file is locked by the game",
  },
];
