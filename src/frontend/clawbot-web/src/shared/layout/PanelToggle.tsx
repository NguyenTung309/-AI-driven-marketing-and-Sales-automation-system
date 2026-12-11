export interface PanelToggleProps {
  readonly collapsed: boolean;
  readonly onToggle: () => void;
  /** Side the panel sits on; decides which way the chevron points. */
  readonly side?: "left" | "right";
  readonly label: string;
  readonly className?: string;
}

// Square "panel" icon button (vertical divider + chevron), like VS Code's sidebar toggle.
export function PanelToggle({ collapsed, onToggle, side = "left", label, className = "" }: PanelToggleProps) {
  // Left panel: collapsed -> chevron points right (open). Right panel mirrors it.
  const pointRight = side === "left" ? collapsed : !collapsed;
  const dividerX = side === "left" ? 9 : 15;
  return (
    <button
      type="button"
      onClick={onToggle}
      aria-label={label}
      aria-expanded={!collapsed}
      title={label}
      className={`inline-flex size-8 shrink-0 items-center justify-center rounded-lg transition-colors ${className}`}
    >
      <svg
        aria-hidden="true"
        viewBox="0 0 24 24"
        className="size-5"
        fill="none"
        stroke="currentColor"
        strokeWidth={1.8}
        strokeLinecap="round"
        strokeLinejoin="round"
      >
        <rect x="3" y="4" width="18" height="16" rx="2.5" />
        <path d={`M${dividerX} 4v16`} />
        {side === "left" ? (
          <path d={pointRight ? "M13.5 10l2 2-2 2" : "M15.5 10l-2 2 2 2"} />
        ) : (
          <path d={pointRight ? "M9 10l2 2-2 2" : "M11 10l-2 2 2 2"} />
        )}
      </svg>
    </button>
  );
}
