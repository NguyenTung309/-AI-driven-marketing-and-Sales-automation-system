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
