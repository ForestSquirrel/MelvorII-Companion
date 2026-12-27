// SPDX-License-Identifier: MIT
import { useEffect, useState } from "react";
import type { CSSProperties } from "react";
import { iconUrl } from "../api/icons";
import type { IconPath } from "../api/types";

export interface ItemIconProps {
  icon?: IconPath;
  name: string;
  size?: number;
}

/** Stable hue in [0, 360) derived from an item name. */
export function hueFromName(name: string): number {
  let hash = 0;
  for (let index = 0; index < name.length; index += 1) {
    hash = (hash * 31 + name.charCodeAt(index)) % 360;
  }
  return hash;
}

export function initialsFor(name: string): string {
  const trimmed = name.trim();
  return trimmed ? trimmed.slice(0, 2).toUpperCase() : "?";
}

/**
 * Item artwork from the host's /icons cache, with a deterministic placeholder
 * (initials) when the image is missing or fails to load.
 */
export function ItemIcon({ icon, name, size = 32 }: ItemIconProps) {
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    setFailed(false);
  }, [icon]);

  if (!icon || failed) {
    const hue = hueFromName(name);
    const style: CSSProperties = {
      width: size,
      height: size,
      fontSize: Math.max(9, Math.round(size * 0.36)),
      background: `hsl(${hue} 38% 30%)`,
      borderColor: `hsl(${hue} 40% 46%)`,
      color: `hsl(${hue} 70% 88%)`,
    };
    return (
      <span className="item-icon-placeholder" style={style} aria-hidden="true">
        {initialsFor(name)}
      </span>
    );
  }

  return (
    <img
      className="item-icon"
      src={iconUrl(icon)}
      alt=""
      width={size}
      height={size}
      style={{ width: size, height: size }}
      draggable={false}
      onError={() => setFailed(true)}
    />
  );
}
