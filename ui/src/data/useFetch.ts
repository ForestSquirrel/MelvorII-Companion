// SPDX-License-Identifier: MIT
import { useEffect, useRef, useState } from "react";

/** Fetch on mount / when `key` changes. Keeps the previous value while refetching. */
export function useFetch<T>(fetcher: (() => Promise<T>) | null, key: string) {
  const [state, setState] = useState<{ key?: string; value?: T; error?: string }>({});
  // Latest fetcher without making it an effect dependency: `key` decides when to refetch.
  const fetcherRef = useRef(fetcher);
  fetcherRef.current = fetcher;
  useEffect(() => {
    const run = fetcherRef.current;
    if (!run) return;
    let cancelled = false;
    run()
      .then((value) => !cancelled && setState({ key, value }))
      .catch((e: unknown) => !cancelled && setState((s) => ({ ...s, key, error: e instanceof Error ? e.message : "Request failed" })));
    return () => {
      cancelled = true;
    };
  }, [key]);
  return { value: state.value, error: state.error, loading: state.key !== key };
}
