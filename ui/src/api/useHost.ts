// SPDX-License-Identifier: MIT
import { useCallback, useEffect, useRef, useState } from "react";
import { mockSaveList, mockSyncStatus } from "../mock/status";
import { api } from "./client";
import type { SaveList, SyncStatus } from "./types";

/** "host": talking to Melvor.Host. "mock": no host reachable (Vite alone), mock data instead. */
export type HostMode = "connecting" | "host" | "mock";

const POLL_MS = 3000;

/**
 * Host connection + sync status. Polls /api/status; falls back to mock mode if the host is not
 * reachable on the first try, so the UI still runs under a bare `npm run dev`.
 */
export function useHost() {
  const [mode, setMode] = useState<HostMode>("connecting");
  const [status, setStatus] = useState<SyncStatus>({ ...mockSyncStatus, state: "reading" });
  const [mockSelected, setMockSelected] = useState<string | undefined>(mockSaveList.selectedId);
  const modeRef = useRef<HostMode>("connecting");

  const refresh = useCallback(async () => {
    try {
      const s = await api.status();
      modeRef.current = "host";
      setMode("host");
      setStatus(s);
    } catch {
      if (modeRef.current === "connecting") {
        modeRef.current = "mock";
        setMode("mock");
      } else if (modeRef.current === "host") {
        setStatus((prev) => ({ ...prev, state: "error", message: "Lost connection to the tool host" }));
      }
    }
  }, []);

  useEffect(() => {
    void refresh();
    const t = window.setInterval(() => {
      if (modeRef.current !== "mock") void refresh();
    }, POLL_MS);
    return () => window.clearInterval(t);
  }, [refresh]);

  const loadSaves = useCallback(async (): Promise<SaveList> => {
    if (modeRef.current === "mock") return { ...mockSaveList, selectedId: mockSelected };
    return api.saves();
  }, [mockSelected]);

  const selectSave = useCallback(
    async (id: string) => {
      if (modeRef.current === "mock") {
        setMockSelected(id);
        return;
      }
      await api.selectSave(id);
      await refresh();
    },
    [refresh],
  );

  const effectiveStatus: SyncStatus =
    mode === "mock"
      ? {
          ...mockSyncStatus,
          saveId: mockSelected,
          characterName: mockSaveList.saves.find((s) => s.id === mockSelected)?.characterName,
        }
      : status;

  return { mode, status: effectiveStatus, loadSaves, selectSave };
}
