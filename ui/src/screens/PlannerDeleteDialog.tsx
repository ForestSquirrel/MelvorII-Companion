// SPDX-License-Identifier: MIT
import { useLayoutEffect, useRef, type ReactNode } from "react";

/** The first focusable control is Cancel. The modal traps focus and restores it on close. */
export function PlannerDeleteDialog({ action, children, cancel, confirm }: {
  action: string;
  children: ReactNode;
  cancel: () => void;
  confirm: () => void;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  useLayoutEffect(() => {
    const dialog = ref.current!;
    dialog.showModal();
    return () => dialog.close();
  }, []);
  return (
    <dialog ref={ref} className="modal planner-confirm planner-delete"
      aria-labelledby="delete-title" aria-describedby="delete-description"
      onCancel={cancel} onClick={e => { if (e.target === e.currentTarget) cancel(); }}>
      <header className="modal-head">
        <h2 className="panel-title" id="delete-title">{action}?</h2>
      </header>
      <div className="modal-body" id="delete-description">{children}</div>
      <footer className="update-modal-actions" data-help="planner.confirmRemoval">
        <button type="button" className="btn btn--ghost" onClick={cancel}>Cancel</button>
        <button type="button" className="btn planner-delete-action" onClick={confirm}>{action}</button>
      </footer>
    </dialog>
  );
}
