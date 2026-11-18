import type { ReactNode } from "react";
import type { SyncStatus } from "../api/types";
import { SyncStatusBadge } from "./SyncStatusBadge";

export type ScreenId = "items" | "detail" | "tree" | "enemies" | "calc" | "sim" | "loadout" | "combatsim" | "quests" | "live" | "money";

interface NavItem {
  id: ScreenId;
  label: string;
  icon: string;
  hint: string;
}

const NAV_ITEMS: NavItem[] = [
  { id: "items", label: "Items", icon: "▦", hint: "Database" },
  { id: "detail", label: "Item detail", icon: "◎", hint: "Sources & uses" },
  { id: "tree", label: "Acquisition tree", icon: "⌁", hint: "How to get it" },
  { id: "enemies", label: "Enemies", icon: "☠", hint: "Drops & stats" },
  { id: "calc", label: "Calculators", icon: "∑", hint: "Rates per hour" },
  { id: "sim", label: "Simulators", icon: "⟳", hint: "Tick by tick, rare events" },
  { id: "loadout", label: "Combat", icon: "⚔", hint: "Gear, stats, fights" },
  { id: "combatsim", label: "Combat sim", icon: "🗡", hint: "Fight and dungeon runs, best loadout" },
  { id: "quests", label: "Quests", icon: "❖", hint: "Steps and requirements" },
  { id: "live", label: "Live & Stats", icon: "◉", hint: "What you're doing now" },
  { id: "money", label: "Money making", icon: "◈", hint: "Best GP per hour" },
];

export interface AppShellProps {
  screen: ScreenId;
  onNavigate: (screen: ScreenId) => void;
  status: SyncStatus;
  /** True when no host is connected and screens show mock data. */
  mock: boolean;
  onStatusClick?: () => void;
  children: ReactNode;
}

/** App chrome: top bar with sync badge, left navigation, screen slot. */
export function AppShell({ screen, onNavigate, status, mock, onStatusClick, children }: AppShellProps) {
  return (
    <div className="app-shell">
      <header className="topbar">
        <div className="brand">
          <span className="brand-mark" aria-hidden="true">
            MC
          </span>
          <span className="brand-text">
            <span className="brand-name">Melvor Calc</span>
            <span className="brand-sub">Desktop companion</span>
          </span>
        </div>
        {mock ? <span className="mock-pill">Mock data</span> : null}
        <div className="topbar-spacer" />
        <SyncStatusBadge status={status} onClick={onStatusClick} />
      </header>

      <div className="app-body">
        <nav className="sidebar" aria-label="Main navigation">
          <div className="sidebar-heading">Workspace</div>
          {NAV_ITEMS.map((item) => {
            const active = item.id === screen;
            return (
              <button
                key={item.id}
                type="button"
                className={active ? "nav-btn nav-btn--active" : "nav-btn"}
                aria-current={active ? "page" : undefined}
                onClick={() => onNavigate(item.id)}
              >
                <span className="nav-icon" aria-hidden="true">
                  {item.icon}
                </span>
                <span className="nav-text">
                  <span className="nav-label">{item.label}</span>
                  <span className="nav-hint">{item.hint}</span>
                </span>
              </button>
            );
          })}
          <div className="sidebar-footer">
            {mock ? (
              <>
                <div>Static screen templates</div>
                <div>No host connected · 2,500 mock items</div>
              </>
            ) : (
              <div>Connected to tool host</div>
            )}
          </div>
        </nav>

        <main className="main">{children}</main>
      </div>
    </div>
  );
}
