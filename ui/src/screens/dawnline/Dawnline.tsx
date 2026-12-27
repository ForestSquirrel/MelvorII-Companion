// SPDX-License-Identifier: MIT
import { useLayoutEffect, useRef } from "react";
import { HorizonBar, type HorizonFrame } from "./horizon-bar";
import "./dawnline.css";

export function Dawnline({ frame, label, measured, expanded }: {
  frame: HorizonFrame;
  label: string;
  measured: boolean;
  expanded?: boolean;
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const scene = useRef<HorizonBar | undefined>(undefined);
  useLayoutEffect(() => {
    const node = canvas.current!;
    const reduced = window.matchMedia("(prefers-reduced-motion: reduce)");
    let visible = false;
    let animation = 0;
    let last = -Infinity;
    function schedule() {
      if (visible && !document.hidden && !animation) animation = requestAnimationFrame(paint);
    }
    function paint(time: number) {
      animation = 0;
      if (!visible || document.hidden) return;
      if (bar.still || time - last >= 1000 / 30 - 1) {
        bar.draw(time / 1000);
        last = time;
      }
      if (!bar.still) schedule();
    }
    const bar = new HorizonBar(node, schedule);
    scene.current = bar;
    const motion = () => { bar.still = reduced.matches; schedule(); };
    const observer = new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      schedule();
    });
    observer.observe(node);
    reduced.addEventListener("change", motion);
    document.addEventListener("visibilitychange", schedule);
    return () => {
      observer.disconnect();
      reduced.removeEventListener("change", motion);
      document.removeEventListener("visibilitychange", schedule);
      cancelAnimationFrame(animation);
      bar.destroy();
      scene.current = undefined;
    };
  }, []);
  useLayoutEffect(() => {
    const bar = scene.current!;
    bar.sync(frame);
    if (bar.still) bar.draw(performance.now() / 1000);
  }, [frame]);
  return <canvas ref={canvas} className={"dawnline" + (expanded ? " is-expanded" : "")}
    role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={100}
    aria-valuenow={measured ? Math.floor(frame.progress * 100) : undefined} />;
}
