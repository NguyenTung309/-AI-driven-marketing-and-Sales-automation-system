import type { CSSProperties, ReactNode } from "react";
import { Sidebar } from "./Sidebar";
import { Topbar } from "./Topbar";
import { useCollapsed } from "./useCollapsed";

export interface AppShellProps {
  readonly children: ReactNode;
  readonly title?: string;
  readonly noPadding?: boolean;
}

// Fixed sidebar + fluid content layout. Content is offset by --sidebar-w
// (260px expanded / 72px collapsed) + 64px topbar.
export function AppShell({ children, title, noPadding = false }: AppShellProps) {
  const [sidebarCollapsed, toggleSidebar] = useCollapsed("sidebar-collapsed");
  const shellStyle = { "--sidebar-w": sidebarCollapsed ? "72px" : "260px" } as CSSProperties;
  const sidebar = <Sidebar collapsed={sidebarCollapsed} onToggle={toggleSidebar} />;

  if (noPadding) {
    return (
      <div className="h-screen overflow-hidden bg-surface flex" style={shellStyle}>
        {sidebar}
        <div className="flex flex-col flex-1 md:ml-[var(--sidebar-w)] h-screen overflow-hidden transition-[margin] duration-200">
          <Topbar title={title} />
          <main className="pt-[80px] flex-1 flex flex-col min-h-0 overflow-hidden">
            {children}
          </main>
        </div>
      </div>
    );
  }

  return (
    <div className="min-h-screen bg-surface" style={shellStyle}>
      {sidebar}
      <div className="flex flex-col md:ml-[var(--sidebar-w)] min-h-screen transition-[margin] duration-200">
        <Topbar title={title} />
        <main className="pt-[80px] p-stack-lg">{children}</main>
      </div>
    </div>
  );
}
