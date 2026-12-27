// SPDX-License-Identifier: MIT
import { useCallback, useMemo, useState } from "react";
import { api } from "../api/client";
import type { MoneyRow, ObjectRef } from "../api/types";
import { BusyBar } from "../components/BusyBar";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";

type Mode = "raw" | "selling";

const OVERALL = "";
const TOP_CHOICES = [5, 10, 20, 0] as const; // 0 = all
const SELLS_SHOWN = 3;

/** Shown in turn while the money list is first computed. */
const MONEY_FLAVOUR = [
  "Consulting the ancient merchants' guild...",
  "Shaking the coin purse to see what falls out...",
  "Bribing the spreadsheet goblins for better numbers...",
  "Cross-referencing loot tables with your life choices...",
  "Teaching an AI to flip virtual furniture...",
  "Negotiating with the auction house bot mafia...",
  "Crunching numbers harder than a dragon crunches bones...",
  "Checking if 'just grind more' counts as a strategy...",
  "Polishing the gold coins for maximum shine-per-coin...",
  "Almost rich! Just need to dodge the nerf bat...",
  "Asking the economy to please cooperate for once...",
  "Simulating 10,000 futures where you don't go broke...",
  "Double-checking the math with a suspiciously smart parrot...",
  "Calculating profit margins at goblin-market speed...",
] as const;

export function MoneyScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version, lookup } = useGameData();
  const gpIcon = lookup("MelvorBase:GoldPieces", "Item")?.icon;
  const money = useFetch(hostConnected ? api.money : null, `money@${version}`);
  const [mode, setMode] = useState<Mode>("selling");
  const [count, setCount] = useState<number>(10);
  const [fullChain, setFullChain] = useState(true);
  const [skill, setSkill] = useState<string>(OVERALL);

  const chain = mode === "selling" && fullChain;
  const value = useCallback((r: MoneyRow) => income(r, mode, chain), [mode, chain]);
  const rows = useMemo(() => {
    const all = money.value?.rows ?? [];
    const byAction = new Map<string, MoneyRow>();
    for (const r of all) {
      if ((!chain && r.alternative) || (mode === "raw" && r.rawGp <= 0)) continue;
      const key = `${r.skill}:${r.id}`;
      const old = byAction.get(key);
      if (!old || value(r) > value(old)) byAction.set(key, r);
    }
    return [...byAction.values()].sort((a, b) => value(b) - value(a) || a.name.localeCompare(b.name));
  }, [money.value, mode, value, chain]);

  // One chip per skill, best earner first (rows are already sorted, so list[0] is each skill's best).
  const skills = useMemo(() => {
    const map = new Map<string, { name: string; icon: string; list: MoneyRow[] }>();
    for (const r of rows) {
      const s = map.get(r.skill) ?? { name: r.skill, icon: r.skillIcon, list: [] };
      s.list.push(r);
      map.set(r.skill, s);
    }
    return [...map.values()].sort((a, b) => value(b.list[0]) - value(a.list[0]));
  }, [rows, value]);

  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">Money making needs the tool running</div>
          <div className="empty-state-text">It uses your levels and unlock state.</div>
        </div>
      </div>
    );
  }
  if (!money.value)
    return (
      <div className="screen">
        {money.error ? (
          <p className="empty-inline">{money.error}</p>
        ) : (
          <div className="busy-state">
            <BusyBar messages={MONEY_FLAVOUR} />
          </div>
        )}
      </div>
    );

  // A skill that drops out (e.g. no raw money) falls back to the overall list.
  const picked = skills.find((s) => s.name === skill);
  const list = picked ? picked.list : rows;
  const shown = count > 0 ? list.slice(0, count) : list;

  return (
    <div className="screen money-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Money making</h1>
          <p className="screen-subtitle">
            {chain
              ? "Net GP per hour includes time and GP spent getting supplies from scratch. Only the final action’s drops are sold."
              : mode === "raw"
                ? "Direct GP drops per hour of the action, before expenses."
                : "Direct GP and sales per hour of the final action, before expenses."}
          </p>
        </div>
      </header>

      <div className="tabs calc-tabs" role="tablist" data-help="money.tabs">
        <button
          type="button"
          role="tab"
          aria-selected={!picked}
          className={!picked ? "tab tab--active" : "tab"}
          onClick={() => setSkill(OVERALL)}
        >
          <ItemIcon icon={gpIcon} name="Overall" size={16} />
          Overall
          <span className="tab-count">{rows.length}</span>
        </button>
        {skills.map((s) => (
          <button
            key={s.name}
            type="button"
            role="tab"
            aria-selected={picked?.name === s.name}
            className={picked?.name === s.name ? "tab tab--active" : "tab"}
            onClick={() => setSkill(s.name)}
          >
            <ItemIcon icon={s.icon} name={s.name} size={16} />
            {s.name}
            <span className="tab-count">{s.list.length}</span>
          </button>
        ))}
      </div>

      <div className="money-scroll">
        <div className="calc-controls money-controls">
          <div className="field field--inline" data-help="money.mode">
            <span className="field-label">Show</span>
            <Segmented
              value={mode}
              options={[
                { value: "raw", label: "Raw money" },
                { value: "selling", label: "Selling" },
              ]}
              onChange={setMode}
            />
          </div>
          <div className="field field--inline">
            <span className="field-label">Top</span>
            <Segmented value={count} options={TOP_CHOICES.map((n) => ({ value: n, label: n === 0 ? "All" : String(n) }))} onChange={setCount} />
          </div>
          {mode === "selling" ? (
            <label className="toggle" data-help="money.fullChain" title="Include supply time and GP costs">
              <input type="checkbox" checked={fullChain} onChange={(e) => setFullChain(e.target.checked)} />
              Full chain
            </label>
          ) : null}
          <span className="money-showing">
            {shown.length} of {list.length}
          </span>
        </div>

        <MoneyTable rows={shown} mode={mode} fullChain={fullChain} showSkill={!picked} />
      </div>
    </div>
  );
}

function Segmented<T extends string | number>(props: { value: T; options: { value: T; label: string }[]; onChange: (v: T) => void }) {
  return (
    <div className="segmented" role="radiogroup">
      {props.options.map((o) => (
        <button
          key={String(o.value)}
          type="button"
          role="radio"
          aria-checked={props.value === o.value}
          className={props.value === o.value ? "segmented-btn segmented-btn--active" : "segmented-btn"}
          onClick={() => props.onChange(o.value)}
        >
          {o.label}
        </button>
      ))}
    </div>
  );
}

function income(r: MoneyRow, mode: Mode, chain: boolean): number {
  return mode === "raw" ? r.rawGp : chain ? (r.chainGp ?? -Infinity) : r.sellGp + r.rawGp;
}

function gp(v: number): string {
  return Number.isFinite(v) ? formatNumber(Math.round(v)) : "—";
}

/** The action as a chip: combat rows jump to the enemy, skilling rows to the main item they sell. */
function actionRef(r: MoneyRow): { objectRef: ObjectRef; jump?: string } {
  if (r.target?.type === "Enemy") return { objectRef: { ...r.target, name: r.name, icon: r.icon ?? r.target.icon } };
  return { objectRef: { id: r.id, type: "Action", name: r.name, icon: r.icon }, jump: r.target?.id };
}

function MoneyTable({ rows, mode, fullChain, showSkill }: { rows: MoneyRow[]; mode: Mode; fullChain: boolean; showSkill: boolean }) {
  const selling = mode === "selling";
  const chain = selling && fullChain;
  const cols = selling ? 6 : 4;
  return (
    <table className="calc-table money-table">
      <colgroup>
        <col className="money-col-rank" />
        <col className="money-col-action" />
        <col />
        <col className="money-col-num" />
        {selling ? <col className="money-col-num" /> : null}
        {selling ? <col className="money-col-num" /> : null}
      </colgroup>
      <thead>
        <tr>
          <th className="num">#</th>
          <th>Action</th>
          <th>{selling ? "Sells / h" : "Where"}</th>
          <th className="num sorted">{chain ? "Net GP / h" : "GP / h"}</th>
          {selling ? <th className="num">Raw money / h</th> : null}
          {selling ? <th className="num">Loot sold / h</th> : null}
        </tr>
      </thead>
      <tbody>
        {rows.map((r, i) => {
          const a = actionRef(r);
          const missing = chain && r.chainGp == null;
          const time = chain ? 1 + (r.supplyHours ?? 0) : 1;
          const fees = chain ? (r.supplyGp ?? 0) / time : 0;
          const total = income(r, mode, chain);
          const where = showSkill ? [r.skill, r.detail].filter(Boolean).join(" · ") : r.detail;
          return (
            <tr key={`${r.skill}:${r.id}`} className={i === 0 && total > 0 ? "calc-row--best" : undefined}>
              <td className="num money-rank">{i + 1}</td>
              <td>
                <span className="money-action">
                  {showSkill ? <ItemIcon icon={r.skillIcon} name={r.skill} size={14} /> : null}
                  <ObjectRefChip objectRef={a.objectRef} jump={a.jump} />
                </span>
                {selling && where ? <span className="calc-group money-where">{where}</span> : null}
                {!missing && time > 1 ? <span className="calc-group money-where">{Math.round(600 * (1 - 1 / time)) / 10} min/h on supplies</span> : null}
              </td>
              <td className="money-sells">
                {missing ? (
                  <span className="money-where-inline">{r.missing ? `No supply route for ${r.missing.name}` : "Supply cost unknown"}</span>
                ) : selling ? (
                  <>
                    {r.sells.slice(0, SELLS_SHOWN).map((s) => (
                      <ObjectRefChip key={s.item.id} objectRef={s.item} quantity={Math.round(s.perHour / time)} />
                    ))}
                    {r.sells.length > SELLS_SHOWN ? <span className="calc-more">+{r.sells.length - SELLS_SHOWN}</span> : null}
                    {r.sells.length === 0 ? <span className="money-none">—</span> : null}
                  </>
                ) : (
                  <span className="money-where-inline">{where ?? "—"}</span>
                )}
              </td>
              <td className="num">
                <strong>{gp(total)}</strong>
                {fees > 0 ? <span className="calc-group money-where">{gp(fees)} spent/h</span> : null}
              </td>
              {selling ? <td className="num">{missing ? "—" : gp(r.rawGp / time)}</td> : null}
              {selling ? <td className="num">{missing ? "—" : gp(r.sellGp / time)}</td> : null}
            </tr>
          );
        })}
        {rows.length === 0 ? (
          <tr>
            <td colSpan={cols} className="empty-inline">
              Nothing here yet.
            </td>
          </tr>
        ) : null}
      </tbody>
    </table>
  );
}
