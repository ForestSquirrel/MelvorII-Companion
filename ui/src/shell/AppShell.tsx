import { useCallback, useEffect, useState, type ReactNode } from "react";
import { HelpOverlay } from "../help/HelpOverlay";
import { HoverHint } from "../help/HoverHint";
import type { SyncStatus } from "../api/types";
import { SyncStatusBadge } from "./SyncStatusBadge";
import { UiScalePicker } from "./UiScalePicker";
import { ThemePicker } from "./ThemePicker";
import { TopbarScene } from "./TopbarScene";
import { loadCheckUpdates, saveCheckUpdates, useUpdateCheck } from "../data/updates";
import { UpdateBanner, UpdateSettings } from "./Updates";
import { WhatsNewDialog } from "./WhatsNew";
import { shouldShowWhatsNew } from "../whatsnew/notes";
import { planTabs, usePlan } from "../data/planStore";
import { jobPercent } from "../data/usePolledJob";

export type ScreenId = "items" | "detail" | "tree" | "enemies" | "calc" | "sim" | "combatsim" | "quests" | "live" | "money" | "food" | "planner";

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
  { id: "combatsim", label: "Combat sim", icon: "⚔", hint: "Gear, stats, fights, best loadout" },
  { id: "quests", label: "Quests", icon: "❖", hint: "Steps and requirements" },
  { id: "live", label: "Live & Stats", icon: "◉", hint: "What you're doing now" },
  { id: "money", label: "Money making", icon: "◈", hint: "Best GP per hour" },
  { id: "food", label: "Food", icon: "♨", hint: "Best HP per hour of cooking" },
  { id: "planner", label: "Planner", icon: "☰", hint: "Goals: time & resources" },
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

const COLLAPSED_KEY = "melvor-calc.sidebarCollapsed";

function loadCollapsed(): boolean {
  try {
    return localStorage.getItem(COLLAPSED_KEY) === "1";
  } catch {
    return false;
  }
}

/** App chrome: top bar with sync badge, left navigation (collapsible to icons, remembered), screen slot. */
export function AppShell({ screen, onNavigate, status, mock, onStatusClick, children }: AppShellProps) {
  const [collapsed, setCollapsed] = useState(loadCollapsed);
  const plan = usePlan();
  const planGoals = planTabs(plan.goals, plan.meta).filter((t) => !t.meta.done).length;
  const planBadge = plan.status && !plan.status.finished ? jobPercent(plan.status.fraction) : planGoals ? String(planGoals) : undefined;
  const toggle = () =>
    setCollapsed((c) => {
      try {
        localStorage.setItem(COLLAPSED_KEY, c ? "0" : "1");
      } catch {
        /* storage unavailable: still toggles for this session */
      }
      return !c;
    });
  const [checkUpdates, setCheckUpdates] = useState(loadCheckUpdates);
  const changeCheckUpdates = (on: boolean) => {
    saveCheckUpdates(on);
    setCheckUpdates(on);
  };
  // Mock mode (no host) and dev builds have nothing to check against.
  const version = mock ? undefined : status.appVersion;
  const releaseBuild = !!version && !version.endsWith("-dev") && !version.startsWith("0.0.0");
  const update = useUpdateCheck(checkUpdates && releaseBuild);
  // Help mode: the app goes inert under the overlay; F1 toggles it too.
  const [help, setHelp] = useState(false);
  // Hand-written release notes: at start until "Don't show again" for this version; the sidebar link reopens them.
  const [whatsNew, setWhatsNew] = useState(shouldShowWhatsNew);
  const closeWhatsNew = useCallback(() => setWhatsNew(false), []);
  const closeHelp = useCallback(() => setHelp(false), []);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "F1") return;
      e.preventDefault();
      setHelp((h) => !h);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
  return (
    <>
      <div className="app-shell" inert={help}>
        <header className="topbar">
          <TopbarScene status={status} />
          {mock ? <span className="mock-pill">Mock data</span> : null}
          <button type="button" className="help-btn" data-help="shell.help" aria-pressed={help} aria-keyshortcuts="F1" onClick={() => setHelp(true)}>
            <span className="help-btn-mark" aria-hidden="true">
              ?
            </span>
            Help
          </button>
          <span className="help-anchor" data-help="shell.sync">
            <SyncStatusBadge status={status} onClick={onStatusClick} />
          </span>
        </header>

        <div className="update-slot">{update ? <UpdateBanner info={update} /> : null}</div>

        <div className={collapsed ? "app-body app-body--collapsed" : "app-body"}>
          <nav className="sidebar" aria-label="Main navigation">
            <div className="sidebar-heading">
              <span className="sidebar-heading-text">Workspace</span>
              <button
                type="button"
                data-help="shell.collapse"
                className="sidebar-toggle"
                onClick={toggle}
                aria-expanded={!collapsed}
                aria-label={collapsed ? "Expand the sidebar" : "Collapse the sidebar to icons"}
              >
                {collapsed ? "»" : "«"}
              </button>
            </div>
            {NAV_ITEMS.map((item) => {
              const active = item.id === screen;
              return (
                <button
                  key={item.id}
                  type="button"
                  data-help={`nav.${item.id}`}
                  className={active ? "nav-btn nav-btn--active" : "nav-btn"}
                  aria-current={active ? "page" : undefined}
                  aria-label={collapsed ? item.label : undefined}
                  data-help-label={collapsed ? item.label : undefined}
                  onClick={() => onNavigate(item.id)}
                >
                  <span className="nav-icon" aria-hidden="true">
                    {item.icon}
                  </span>
                  <span className="nav-text">
                    <span className="nav-label">
                      {item.label}
                      {item.id === "planner" && planBadge ? <span className="nav-badge">{planBadge}</span> : null}
                    </span>
                    <span className="nav-hint">{item.hint}</span>
                  </span>
                </button>
              );
            })}
            <div className="sidebar-footer">
              {collapsed ? null : (
                <span className="help-anchor" data-help="shell.uiScale">
                  <UiScalePicker />
                </span>
              )}
              <span className="help-anchor" data-help="shell.theme">
                <ThemePicker compact={collapsed} />
              </span>
              {collapsed || mock ? null : (
                <UpdateSettings version={version} checkUpdates={checkUpdates} onChange={changeCheckUpdates} info={update} />
              )}
              {collapsed ? null : (
                <button type="button" className="whatsnew-link" data-help="shell.whatsNew" onClick={() => setWhatsNew(true)}>
                  What's new
                </button>
              )}
              {collapsed ? null : mock ? (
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
      {whatsNew && !help ? <WhatsNewDialog onClose={closeWhatsNew} /> : null}
      {help ? <HelpOverlay onClose={closeHelp} /> : null}
      <HoverHint paused={help} />
    </>
  );
}
