// SPDX-License-Identifier: MIT
import { useEffect, useState } from "react";
import mitLicense from "../../../LICENSE?raw";
import agplLicense from "../../../src/Melvor.Calc/World/LICENSE?raw";
import { HelpProse } from "../help/HelpPanel";
import { RELEASE_NOTES, saveWhatsNewHidden, shouldShowWhatsNew } from "../whatsnew/notes";

const REPO = "https://github.com/ForestSquirrel/MelvorII-Companion";
const STEAM_GUIDE = "https://steamcommunity.com/sharedfiles/filedetails/?id=3849844049";

/** External link: the app window opens target=_blank links in the default browser. */
const Ext = ({ href, children }: { href: string; children: string }) => (
  <a href={href} target="_blank" rel="noreferrer">
    {children}
  </a>
);

/** The hand-written "What's new" popup (notes in whatsnew/notes.ts). */
export function WhatsNewDialog({ onClose }: { onClose: () => void }) {
  const [selected, setSelected] = useState(0);
  const [hide, setHide] = useState(() => !shouldShowWhatsNew());
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);
  const toggleHide = (on: boolean) => {
    setHide(on);
    saveWhatsNewHidden(on);
  };
  const n = RELEASE_NOTES[selected];
  const SectionHeading = n.title ? "h4" : "h3";
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div
        className="modal whatsnew-modal"
        role="dialog"
        aria-modal="true"
        aria-labelledby="whatsnew-title"
        onMouseDown={(e) => e.stopPropagation()}
      >
        <header className="modal-head">
          <h2 className="panel-title" id="whatsnew-title">What's new</h2>
          <div className="whatsnew-versions" role="tablist" aria-label="Release version" data-help="shell.whatsNewVersions">
            {RELEASE_NOTES.map(({ version }, i) => (
              <button type="button" key={version} id={`whatsnew-tab-${i}`} role="tab"
                aria-selected={selected === i} aria-controls="whatsnew-notes" tabIndex={selected === i ? 0 : -1}
                onClick={() => setSelected(i)}
                onKeyDown={e => {
                  const count = RELEASE_NOTES.length;
                  const next = e.key === "ArrowRight" ? (i + 1) % count
                    : e.key === "ArrowLeft" ? (i + count - 1) % count
                    : e.key === "Home" ? 0 : e.key === "End" ? count - 1 : undefined;
                  if (next === undefined) return;
                  e.preventDefault();
                  setSelected(next);
                  document.getElementById(`whatsnew-tab-${next}`)?.focus();
                }}>
                {version}{i === 0 && " · Latest"}
              </button>
            ))}
          </div>
          <button type="button" className="btn btn--ghost btn--small modal-close" aria-label="Close" onClick={onClose}>
            ✕
          </button>
        </header>
        <div key={n.version} className="modal-body" role="tabpanel" id="whatsnew-notes"
          aria-labelledby={`whatsnew-tab-${selected}`} tabIndex={0}>
          {n.title && <h3 className="panel-title">{n.title}</h3>}
          {n.intro ? <div className="whatsnew-intro"><HelpProse text={n.intro} /></div> : null}
          {n.sections.map((s, i) => (
            <section key={i} className={s.tone ? `whatsnew-section whatsnew-section--${s.tone}` : "whatsnew-section"}>
              {s.heading && <SectionHeading className="whatsnew-heading">{s.heading}</SectionHeading>}
              {s.intro && <p>{s.intro}</p>}
              {s.items && <ul>
                {s.items.map((it, j) => (
                  <li key={j}>{it}</li>
                ))}
              </ul>}
              {s.details && <details className="whatsnew-details" onToggle={e => {
                if (e.currentTarget.open) e.currentTarget.scrollIntoView({ block: "nearest" });
              }}>
                <summary data-help="shell.whatsNewDetails">{s.details.summary}</summary>
                <dl>
                  {s.details.paragraphs.map(([heading, text]) => (
                    <div key={heading}>
                      <dt>{heading}</dt>
                      <dd>{text}</dd>
                    </div>
                  ))}
                </dl>
              </details>}
            </section>
          ))}
          <details className="whatsnew-licenses">
            <summary data-help="shell.licenses">Licenses and source code</summary>
            <p>
              © 2026 ForestSquirrel. You may modify and share this app under GNU AGPLv3.
              It comes without warranty.
            </p>
            <p data-help="shell.releaseSource">
              Choose your version on <Ext href={`${REPO}/releases`}>GitHub Releases</Ext> to download
              the matching source code and build scripts.
            </p>
            <details>
              <summary data-help="shell.agpl">GNU AGPLv3 only · World model and combined app</summary>
              <pre>{agplLicense}</pre>
            </details>
            <details>
              <summary data-help="shell.mit">MIT · All other project source</summary>
              <pre>{mitLicense}</pre>
            </details>
          </details>
        </div>
        <div className="whatsnew-contribute">
          <p>
            Want to contribute? Open a <Ext href={`${REPO}/pulls`}>pull request on GitHub</Ext>.
          </p>
          <p>
            Have a suggestion or found a bug? Open an <Ext href={`${REPO}/issues`}>issue on GitHub</Ext> or leave a comment on the{" "}
            <Ext href={STEAM_GUIDE}>Steam guide</Ext>.
          </p>
        </div>
        <footer className="whatsnew-actions">
          <label className="whatsnew-hide" data-help="shell.whatsNewHide">
            <input type="checkbox" checked={hide} onChange={(e) => toggleHide(e.target.checked)} />
            Don't show again until there are new notes
          </label>
          <button type="button" className="btn btn--primary" onClick={onClose} autoFocus>
            Got it
          </button>
        </footer>
      </div>
    </div>
  );
}
