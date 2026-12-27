// SPDX-License-Identifier: MIT
import type { SaveList, SyncStatus } from "../api/types";

/** Mock host/save status shown in the top bar. */
export const mockSyncStatus: SyncStatus = {
  gameVersion: "0.11.6-alpha.1",
  saveReadAt: "2026-11-17T09:42:13Z",
  characterName: "Aria the Unlucky",
  state: "synced",
  activeSkill: "Woodcutting",
  activeAction: "Oak Tree",
};

/** Badge states, useful when previewing the sync badge in isolation. */
export const mockSyncStates: SyncStatus[] = [
  { gameVersion: "0.11.6-alpha.1", state: "noSave", message: "No save file found" },
  { gameVersion: "0.11.6-alpha.1", state: "selectSave", message: "Choose which save to sync with" },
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

/** Mock save slots for previewing the save picker without a host. */
export const mockSaveList: SaveList = {
  selectedId: "00000000-0000-4000-8000-000000000001",
  saves: [
    {
      id: "00000000-0000-4000-8000-000000000001",
      characterName: "Aria the Unlucky",
      gamemode: "Standard",
      savedAt: "2026-11-17T09:42:13Z",
      fileModifiedAt: "2026-11-17T09:42:15Z",
      totalLevel: 412,
      gp: 1_284_550,
      version: 31,
      activeAction: "Oak Tree",
      activeSkill: "Woodcutting",
    },
    {
      id: "64c42588-87ee-4a0f-9a63-96fb06f9193a",
      characterName: "Bram Ironside",
      gamemode: "Hardcore",
      savedAt: "2026-11-12T20:03:51Z",
      fileModifiedAt: "2026-11-12T20:03:52Z",
      totalLevel: 96,
      gp: 18_220,
      version: 28,
      isDemo: true,
      activeAction: "Golbin",
      activeSkill: "Combat",
    },
    {
      id: "0d1e2f30-0000-4000-8000-000000000000",
      fileModifiedAt: "2026-11-01T10:00:00Z",
      error: "Unexpected end of stream",
    },
  ],
};
