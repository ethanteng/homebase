import type { ReactNode } from "react";
import { Moon, Sun } from "lucide-react";
import { useTheme } from "./theme";

/**
 * A page for somebody without an account: the logo, the theme switch, and whatever the page offers.
 * Nothing leads into the rest of Uncloud.
 */
export default function PublicFrame({
  actions,
  className = "",
  content = "main-content",
  footer,
  children,
}: {
  actions?: ReactNode;
  className?: string;
  content?: string;
  /** What's at the foot of the page, under whatever is on it. */
  footer?: ReactNode;
  children: ReactNode;
}) {
  const { theme, toggle } = useTheme();
  const label = theme === "dark" ? "Switch to light theme" : "Switch to dark theme";
  return (
    <div className={`app-shell shared-shell ${className}`.trim()}>
      <header className="app-header">
        <span className="brand">
          <img className="brand-mark" src="/uncloud.png" width="36" height="36" alt="" />
          <span className="brand-text">
            <span className="brand-name">uncloud</span>
          </span>
        </span>
        <div className="header-actions">
          {actions}
          <button className="round-button" onClick={toggle} aria-label={label} title={label}>
            {theme === "dark" ? <Sun size={20} /> : <Moon size={20} />}
          </button>
        </div>
      </header>
      <main>
        <div className={content}>{children}</div>
      </main>
      {footer}
    </div>
  );
}
