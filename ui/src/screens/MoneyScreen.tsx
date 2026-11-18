import { Fragment, useCallback, useMemo, useState } from "react";
import { api } from "../api/client";
import type { MoneyRow } from "../api/types";
import { ItemIcon } from "../components/ItemIcon";
import { useGameData } from "../data/GameDataContext";
import { useFetch } from "../data/useFetch";
import { formatNumber } from "../lib/format";

type Mode = "raw" | "selling";

export function MoneyScreen({ hostConnected }: { hostConnected: boolean }) {
  const { version } = useGameData();
  const money = useFetch(hostConnected ? api.money : null, `money@${version}`);
  const [mode, setMode] = useState<Mode>("selling");
  const [count, setCount] = useState<number>(10);
  const [fullChain, setFullChain] = useState(false);

  const value = useCallback(
    (r: MoneyRow) => (mode === "raw" ? r.rawGp : fullChain ? r.chainGp + r.rawGp : r.sellGp + r.rawGp),
    [mode, fullChain],
  );
  const rows = useMemo(() => {
    const all = money.value?.rows ?? [];
    const list = mode === "raw" ? all.filter((r) => r.rawGp > 0) : all;
    return [...list].sort((a, b) => value(b) - value(a) || a.name.localeCompare(b.name));
  }, [money.value, mode, value]);

  const skills = useMemo(() => {
    const map = new Map<string, MoneyRow[]>();
    for (const r of rows) map.set(r.skill, [...(map.get(r.skill) ?? []), r]);
    return [...map.entries()].map(([name, list]) => ({ name, list })).sort((a, b) => value(b.list[0]) - value(a.list[0]));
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
  if (!money.value) return <p className="empty-inline">{money.error ?? "Crunching the numbers…"}</p>;

  const overall = rows.slice(0, count);

  return (
    <div className="screen money-screen">
      <header className="screen-header">
        <div>
          <h1 className="screen-title">Money making</h1>
          <p className="screen-subtitle">
            Best ways to make GP per hour. Total revenue only — nothing is subtracted for what you spend.
          </p>
        </div>
      </header>

      <div className="money-scroll">
        <div className="money-cols">
          <div className="field field--inline">
            <span className="field-label">Show</span>
            <div className="tabs calc-tabs" role="tablist">
              <button type="button" className={mode === "raw" ? "tab tab--active" : "tab"} onClick={() => setMode("raw")}>
                Raw money
              </button>
              <button type="button" className={mode === "selling" ? "tab tab--active" : "tab"} onClick={() => setMode("selling")}>
                Selling
              </button>
            </div>
          </div>
          <div className="field field--inline">
            <span className="field-label">Top</span>
            <div className="tabs calc-tabs" role="tablist">
              {[5, 10, 20].map((n) => (
                <button key={n} type="button" className={count === n ? "tab tab--active" : "tab"} onClick={() => setCount(n)}>
                  {n}
                </button>
              ))}
            </div>
          </div>
          {mode === "selling" ? (
            <label className="toggle" title="Count the whole production chain from raw materials, not just the final action">
              <input type="checkbox" checked={fullChain} onChange={(e) => setFullChain(e.target.checked)} />
              Full chain
            </label>
          ) : null}
        </div>

        <section className="money-section">
          <h2 className="section-heading">Overall best</h2>
          <MoneyTable rows={overall} mode={mode} fullChain={fullChain} />
        </section>

        {skills.map((s) => (
          <section className="money-section" key={s.name}>
            <h2 className="section-heading">{s.name}</h2>
            <MoneyTable rows={s.list.slice(0, count)} mode={mode} fullChain={fullChain} />
          </section>
        ))}
      </div>
    </div>
  );
}

function MoneyTable({ rows, mode, fullChain }: { rows: MoneyRow[]; mode: Mode; fullChain: boolean }) {
  const total = (r: MoneyRow) => (mode === "raw" ? r.rawGp : fullChain ? r.chainGp + r.rawGp : r.sellGp + r.rawGp);
  const loot = (r: MoneyRow) => (fullChain ? r.chainGp : r.sellGp);
  return (
    <table className="calc-table">
      <thead>
        <tr>
          <th>Action</th>
          <th className="sortable sorted">GP / h</th>
          {mode === "selling" ? <th>Raw money / h</th> : null}
          {mode === "selling" ? <th>{fullChain ? "Full chain / h" : "Loot sold / h"}</th> : null}
        </tr>
      </thead>
      <tbody>
        {rows.map((r) => (
          <Fragment key={`${r.skill}:${r.id}`}>
            <tr>
              <td>
                <span className="calc-name">
                  <ItemIcon icon={r.icon} name={r.name} size={22} />
                  <span>
                    {r.name}
                    {r.detail ? <span className="calc-group">{r.detail}</span> : null}
                  </span>
                </span>
              </td>
              <td>
                <strong>{formatNumber(Math.round(total(r)))}</strong>
              </td>
              {mode === "selling" ? <td>{r.rawGp > 0 ? formatNumber(Math.round(r.rawGp)) : "—"}</td> : null}
              {mode === "selling" ? <td>{loot(r) > 0 ? formatNumber(Math.round(loot(r))) : "—"}</td> : null}
            </tr>
          </Fragment>
        ))}
        {rows.length === 0 ? (
          <tr>
            <td colSpan={mode === "selling" ? 4 : 2} className="empty-inline">
              Nothing here yet.
            </td>
          </tr>
        ) : null}
      </tbody>
    </table>
  );
}
