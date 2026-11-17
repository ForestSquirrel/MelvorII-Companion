// Draft API contract between Melvor.Host (C#) and the UI.
// Mirrors what the Core reverse index and save reader produce. Will be refined as Core lands,
// so UI code should import these types rather than redefine shapes.

/** Fully qualified game object id, e.g. "MelvorBase:CopperOre". */
export type ObjectId = string;

/**
 * Icon reference as it appears in game data: a res:// path without the scheme,
 * e.g. "Assets/Items/CopperOre.png" (also .svg/.jpg). The host serves it with the extension
 * replaced by .webp: `/icons/Assets/Items/CopperOre.webp`. Use `iconUrl()` from api/icons.ts.
 * Missing art falls back to "Assets/Icons/missing_artwork.png".
 */
export type IconPath = string;

export interface ObjectRef {
  id: ObjectId;
  /** Game object type, e.g. "Item", "ArtisanRecipe", "Enemy", "ShopPurchase". */
  type: string;
  name: string;
  icon?: IconPath;
}

export interface Price {
  currency: ObjectRef;
  amount: number;
}

export interface ItemSummary extends ObjectRef {
  type: "Item";
  /** Bank tab / category label shown in filters. */
  category: string;
  sellsFor?: Price;
  /** From the save: quantity in bank (0 if none). Undefined when no save is loaded. */
  owned?: number;
  /** From the save: item has ever been found (completion log). Undefined when no save is loaded. */
  found?: boolean;
}

export type EdgeRole =
  | "produces"
  | "rewards"
  | "consumes"
  | "requires"
  | "drops"
  | "sells"
  | "unlocks"
  | "equips"
  | "other";

/** One reverse-index edge: `source` relates to `target` with `role`. */
export interface IndexEdge {
  role: EdgeRole;
  source: ObjectRef;
  target: ObjectRef;
  /** Skill the action belongs to, if any (e.g. Mining). */
  skill?: ObjectRef;
  quantity?: number;
  /** Upper end when the quantity is a range (quantity is then the lower end). */
  quantityMax?: number;
  /** Drop/success chance in [0, 1], if the pattern has one. */
  chance?: number;
  /** Level or other requirement text, already formatted for display. */
  requirement?: string;
  /** For sources: what one action costs (items and currencies). */
  inputs?: InputRef[];
  /** Set when the game data has this source but the game can't use it (reason for display). */
  unavailable?: string;
}

export interface InputRef {
  ref: ObjectRef;
  quantity?: number;
}

export interface ItemDetail extends ItemSummary {
  description?: string;
  /** Edges where this item is the product/drop/reward ("how do I get it"). */
  sources: IndexEdge[];
  /** Edges where this item is consumed/required/equipped ("what is it used for"). */
  uses: IndexEdge[];
  /** Set when the item is part of a production cycle (strongly connected component). */
  cycleGroup?: number;
}

/** How a consumed input relates to its action: paid per action, once, or as ongoing upkeep. */
export type CostKind = "perAction" | "oneTime" | "upkeep";

/**
 * Acquisition tree for "how do I get X", built by the host (GET /api/items/{id}/tree).
 * Items list the ways to get them; actions list their inputs, already scaled to the need.
 */
export type AcquisitionNode =
  | {
      kind: "item";
      key: string;
      /** Item, or a Currency (leaf). */
      ref: ObjectRef;
      /** Amount needed at this point of the tree. */
      quantity: number;
      owned?: number;
      /** Owned covers the need: the host did not expand it. */
      satisfied?: boolean;
      /** Set when this input is paid once / as upkeep rather than per action. */
      cost?: CostKind;
      children?: AcquisitionNode[];
    }
  | {
      kind: "action";
      key: string;
      ref: ObjectRef;
      skill?: ObjectRef;
      requirement?: string;
      /** Times the action is needed; expected value when approximate. */
      times?: number;
      /** Chance or quantity range involved. */
      approximate?: boolean;
      /** Can only be done once (quests). */
      once?: boolean;
      children?: AcquisitionNode[];
    }
  /** Revisiting an item already on the current path: rendered as a link, never expanded. */
  | { kind: "cycle"; key: string; ref: ObjectRef; quantity?: number }
  /** Item already expanded elsewhere in this tree: rendered as a link to it. */
  | { kind: "seeAbove"; key: string; ref: ObjectRef; quantity?: number }
  /** Alternatives left out (hidden > 0) or a depth/size limit reached. */
  | { kind: "more"; key: string; hidden?: number; reason?: string };

export interface TreeOptions {
  quantity: number;
  alternatives: number;
  depth: number;
  /** Use the synced bank: stop where you already own enough. */
  bank: boolean;
}

export interface EquipmentSlot {
  id: ObjectId;
  name: string;
  /** Empty-slot silhouette icon. */
  icon?: IconPath;
}

export interface EquippedItem {
  slot: ObjectId;
  item: ItemSummary;
  quantity: number;
}

export interface Loadout {
  id: string;
  name: string;
  equipped: EquippedItem[];
}

export interface SyncStatus {
  gameVersion: string;
  /** ISO timestamp of the last save read, or undefined if no save is loaded. */
  saveReadAt?: string;
  characterName?: string;
  /**
   * noSave: no save files at all. selectSave: several saves and none chosen yet (show the picker).
   * reading: chosen save not loaded yet. synced / error: last read ok / failed.
   */
  state: "noSave" | "selectSave" | "synced" | "reading" | "error";
  message?: string;
  /** Id of the selected save (uuid from save_<uuid>.sav). */
  saveId?: string;
}

/** One save slot, from its header only. GET /api/saves. */
export interface SaveSummary {
  id: string;
  characterName?: string;
  gamemode?: string;
  /** In-game save timestamp (ISO). */
  savedAt?: string;
  /** File modification time (ISO); the game rewrites the active save every few seconds. */
  fileModifiedAt: string;
  totalLevel?: number;
  gp?: number;
  isDemo?: boolean;
  version?: number;
  /** What the character was doing, e.g. "Oak Tree" in "Woodcutting". */
  activeAction?: string;
  activeSkill?: string;
  /** Set when the header could not be read. */
  error?: string;
}

export interface SaveList {
  selectedId?: string;
  saves: SaveSummary[];
}
