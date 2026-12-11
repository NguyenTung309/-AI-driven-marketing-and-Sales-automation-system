import { NavLink } from "react-router-dom";
import { useVisibleNav } from "@/shared/auth/access";
import { type NavItem } from "./nav";
import { PanelToggle } from "./PanelToggle";

export interface SidebarProps {
  readonly className?: string;
  readonly collapsed?: boolean;
  readonly onToggle?: () => void;
}

function itemClass(isActive: boolean, collapsed: boolean): string {
  return [
    "py-3 flex items-center gap-3 transition-colors",
    collapsed ? "justify-center px-0" : "px-6",
    isActive
      ? `bg-white/15 ${collapsed ? "" : "border-l-4 border-white"} text-white font-bold`
      : "text-white/80 hover:text-white hover:bg-white/10",
  ].join(" ");
}

// Học Bá-Red sidebar: 260px expanded, 72px icon rail when collapsed
// (width comes from --sidebar-w set by AppShell).
export function Sidebar({ className = "", collapsed = false, onToggle }: SidebarProps) {
  const { items, system } = useVisibleNav();
  return (
    <aside
      className={`bg-primary text-on-primary fixed left-0 top-0 hidden h-full w-[var(--sidebar-w,260px)] flex-col md:flex z-20 shadow-xl transition-[width] duration-200 ${className}`}
    >
      {collapsed ? (
        <div className="py-6 flex justify-center">
          <span className="flex size-9 items-center justify-center rounded-lg bg-white text-primary text-body-md font-bold">
            HB
          </span>
        </div>
      ) : (
        <div className="px-gutter py-6 flex flex-col items-start gap-2">
          <h1 className="text-headline-md font-bold text-white">Học Bá AI</h1>
          <span className="text-label-caps text-white/70">Trung tâm vận hành AI</span>
        </div>
      )}

      <nav className="flex-1 mt-stack-md flex flex-col overflow-y-auto overflow-x-hidden">
        {items.map((item: NavItem) => (
          <NavLink
            key={item.to}
            to={item.to}
            end
            title={collapsed ? item.label : undefined}
            aria-label={collapsed ? item.label : undefined}
            className={({ isActive }) => itemClass(isActive, collapsed)}
          >
            <span aria-hidden="true" className="material-symbols-outlined">{item.icon}</span>
            {collapsed ? null : <span className="font-medium">{item.label}</span>}
          </NavLink>
        ))}
        {system && (
          <NavLink
            to={system.to}
            title={collapsed ? system.label : undefined}
            aria-label={collapsed ? system.label : undefined}
            className={({ isActive }) => `mt-auto ${itemClass(isActive, collapsed)}`}
          >
            <span aria-hidden="true" className="material-symbols-outlined">{system.icon}</span>
            {collapsed ? null : <span>{system.label}</span>}
          </NavLink>
        )}
      </nav>

      <div
        className={`py-3 border-t border-white/10 flex items-center gap-2 ${
          collapsed ? "flex-col px-0" : "px-6 justify-between"
        }`}
      >
        <div className="flex min-w-0 items-center gap-3 text-white/80 text-sm" title="Hệ thống: Đang hoạt động">
          <span aria-hidden="true" className="material-symbols-outlined text-success text-[18px]">dns</span>
          {collapsed ? null : <span className="truncate">Hệ thống: Đang hoạt động</span>}
        </div>
        {onToggle ? (
          <PanelToggle
            collapsed={collapsed}
            onToggle={onToggle}
            label={collapsed ? "Mở rộng menu" : "Thu gọn menu"}
            className="text-white/80 hover:bg-white/10 hover:text-white"
          />
        ) : null}
      </div>
    </aside>
  );
}
