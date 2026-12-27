// SPDX-License-Identifier: MIT
import { useEffect, useState } from "react";
import mitLicense from "../../../LICENSE?raw";
import agplLicense from "../../../src/Melvor.Calc/World/LICENSE?raw";
import { WHATS_NEW, saveWhatsNewHidden, shouldShowWhatsNew } from "../whatsnew/notes";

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
  const n = WHATS_NEW;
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
          <div>
            <div className="whatsnew-kicker">What's new · {n.version}</div>
            <h2 className="panel-title" id="whatsnew-title">
              {n.title}
            </h2>
          </div>
          <button type="button" className="btn btn--ghost btn--small modal-close" aria-label="Close" onClick={onClose}>
            ✕
          </button>
        </header>
        <div className="modal-body">
          {n.intro ? <p className="whatsnew-intro">{n.intro}</p> : null}
          {n.sections.map((s, i) => (
            <section key={i} className={s.tone ? `whatsnew-section whatsnew-section--${s.tone}` : "whatsnew-section"}>
              {s.heading ? <h3>{s.heading}</h3> : null}
              <ul>
                {s.items.map((it, j) => (
                  <li key={j}>{it}</li>
                ))}
              </ul>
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
            Don't show again (until the next update)
          </label>
          <button type="button" className="btn btn--primary" onClick={onClose} autoFocus>
            Got it
          </button>
        </footer>
      </div>
    </div>
  );
}
