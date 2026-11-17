import type {
  AcquisitionNode,
  AreaInfo,
  TagInfo,
  EnemyDetail,
  EnemySummary,
  EquipmentState,
  ItemDetail,
  ItemSummary,
  SaveList,
  SkillCalc,
  WoodcuttingRow,
  SyncStatus,
  TreeOptions,
} from "./types";

/** Error from the local host API (non-2xx). */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    message: string,
  ) {
    super(message);
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(path, {
    ...init,
    signal: init?.signal,
    headers: { Accept: "application/json", ...(init?.body ? { "Content-Type": "application/json" } : {}) },
  });
  if (!res.ok) throw new ApiError(res.status, `${init?.method ?? "GET"} ${path}: ${res.status}`);
  if (res.status === 204) return undefined as T;
  return (await res.json()) as T;
}

export const api = {
  status: () => request<SyncStatus>("/api/status", { signal: AbortSignal.timeout(2500) }),
  items: () => request<ItemSummary[]>("/api/items"),
  itemDetail: (id: string) => request<ItemDetail>(`/api/items/${encodeURIComponent(id)}`),
  tree: (id: string, o: TreeOptions) =>
    request<AcquisitionNode>(
      `/api/items/${encodeURIComponent(id)}/tree?qty=${o.quantity}&alternatives=${o.alternatives}&depth=${o.depth}` +
        `&quests=${o.quests}&automation=${o.automation}&group=${o.group}`,
    ),
  enemies: () => request<EnemySummary[]>("/api/enemies"),
  areas: () => request<AreaInfo[]>("/api/areas"),
  tags: () => request<TagInfo[]>("/api/tags"),
  enemy: (id: string) => request<EnemyDetail>(`/api/enemies/${encodeURIComponent(id)}`),
  equipment: () => request<EquipmentState>("/api/equipment"),
  woodcutting: () => request<SkillCalc<WoodcuttingRow>>("/api/calc/woodcutting"),
  saves: () => request<SaveList>("/api/saves"),
  selectSave: (id: string) =>
    request<void>("/api/saves/selected", { method: "PUT", body: JSON.stringify({ id }) }),
};
