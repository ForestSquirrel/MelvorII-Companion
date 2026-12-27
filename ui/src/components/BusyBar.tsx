// SPDX-License-Identifier: MIT
import { useEffect, useState } from "react";

/**
 * An indeterminate progress bar for work that reports no share done (one request that is still running), e.g.
 * the first Money making list.
 * With several `messages` it cycles through them in random order; with one it just shows that.
 */
export function BusyBar({
  messages,
  className,
  intervalMs = 2600,
}: {
  messages: readonly string[];
  className?: string;
  intervalMs?: number;
}) {
  const [index, setIndex] = useState(() =>
    Math.floor(Math.random() * messages.length),
  );
  useEffect(() => {
    if (messages.length < 2) return;
    const t = setInterval(() => {
      // Random, but never the same line twice in a row.
      setIndex(
        (i) =>
          (i + 1 + Math.floor(Math.random() * (messages.length - 1))) %
          messages.length,
      );
    }, intervalMs);
    return () => clearInterval(t);
  }, [messages.length, intervalMs]);
  const text = messages[index % messages.length] ?? "";
  return (
    <div
      className={className ? `busy-bar ${className}` : "busy-bar"}
      role="progressbar"
      aria-busy="true"
      aria-valuetext={text}
    >
      <div className="busy-bar-track">
        <div className="busy-bar-fill" />
      </div>
      <span className="busy-bar-label" key={index} aria-live="polite">
        {text}
      </span>
    </div>
  );
}
