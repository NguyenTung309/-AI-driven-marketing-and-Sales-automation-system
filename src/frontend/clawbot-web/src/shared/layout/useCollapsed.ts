import { useState } from "react";

// Persisted collapsed/expanded state for a panel (sidebar, list, context...).
export function useCollapsed(storageKey: string): readonly [boolean, () => void] {
  const [collapsed, setCollapsed] = useState(() => {
    try {
      return localStorage.getItem(storageKey) === "1";
    } catch {
      return false;
    }
  });
  function toggle() {
    setCollapsed((value) => {
      const next = !value;
      try {
        localStorage.setItem(storageKey, next ? "1" : "0");
      } catch {
        // storage unavailable: state stays in memory only
      }
      return next;
    });
  }
  return [collapsed, toggle] as const;
}

// Like useState but persisted in localStorage under `storageKey`, so a value (inbox filter,
// selected conversation, ...) survives a page reload. Falls back to `initial` when nothing is
// stored or storage is unavailable.
export function usePersistentState<T>(storageKey: string, initial: T): readonly [T, (value: T) => void] {
  const [value, setValue] = useState<T>(() => {
    try {
      const raw = localStorage.getItem(storageKey);
      return raw === null ? initial : (JSON.parse(raw) as T);
    } catch {
      return initial;
    }
  });
  function set(next: T) {
    setValue(next);
    try {
      localStorage.setItem(storageKey, JSON.stringify(next));
    } catch {
      // storage unavailable: state stays in memory only
    }
  }
  return [value, set] as const;
}
