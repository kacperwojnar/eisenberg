"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { usePathname } from "next/navigation";
import { api, authConfiguration, devRole, setDevRole, signInToken, signOut, type AuthMode, type DevRole, type Me } from "../lib/api";

const adminLinks = [
  ["/admin", "Overview"],
  ["/admin/organizations", "Organizations"],
  ["/admin/users", "Users"],
  ["/admin/forms", "Forms"],
  ["/admin/mismatches", "Reports"],
  ["/admin/content-understanding", "Reading"],
  ["/admin/activity", "Activity"]
];

const userLinks = [
  ["/files", "Documents"],
  ["/instances", "Records"],
  ["/filled-forms", "Filled forms"],
  ["/settings", "Settings"]
];

const adminOnly = (path: string) => path === "/admin" || path.startsWith("/admin/");
const userOnly = (path: string) => userLinks.some(([href]) => path === href || path.startsWith(href + "/"));

export function Shell({ children }: { children: React.ReactNode }) {
  const pathname = usePathname();
  const [mode, setMode] = useState<AuthMode | null>(null);
  const [me, setMe] = useState<Me | null>(null);
  const [role, setRole] = useState<DevRole>("user");
  const [problem, setProblem] = useState("");

  useEffect(() => {
    let stopped = false;
    async function start() {
      const config = await authConfiguration();
      if (stopped) return;
      setMode(config.mode);
      if (pathname === "/login") return;
      if (config.mode === "entra" && !signInToken()) {
        window.location.href = "/login";
        return;
      }
      if (config.mode === "development") setRole(devRole());
      if (config.mode === "none") return;
      try {
        const current = await api<Me>("/me");
        if (stopped) return;
        setMe(current);
        setRole(current.role);
      } catch (error) {
        if (!stopped) setProblem((error as Error).message);
      }
    }
    start();
    return () => { stopped = true; };
  }, [pathname]);

  // An admin opening a user page, or the other way round, lands on their own start page.
  useEffect(() => {
    if (!me || pathname === "/login") return;
    if (me.role === "user" && adminOnly(pathname)) window.location.replace("/files");
    if (me.role === "admin" && userOnly(pathname)) window.location.replace("/admin");
  }, [me, pathname]);

  function choose(next: DevRole) {
    setDevRole(next);
    setRole(next);
    window.location.href = next === "admin" ? "/admin" : "/files";
  }

  if (pathname === "/login") return <div className="content">{children}</div>;

  const links = role === "admin" ? adminLinks : userLinks;

  return (
    <div className="app">
      <aside>
        <p className="brand">eisenberg</p>
        <p className="role">{role === "admin" ? "Admin" : "User"}</p>
        {me && <p className="role" title={me.email}>{me.email}</p>}
        <nav>
          {links.map(([href, label]) => (
            <Link key={href} href={href} aria-current={pathname === href ? "page" : undefined}>{label}</Link>
          ))}
        </nav>
        <div className="aside-foot">
          {mode === "entra" && <button type="button" onClick={() => signOut()}>Sign out</button>}
          {mode === "development" && (
            <>
              {/* Development switch. It disappears when Entra External ID is connected. */}
              <p className="note">Development login</p>
              <button type="button" onClick={() => choose(role === "admin" ? "user" : "admin")}>
                Switch to {role === "admin" ? "user" : "admin"}
              </button>
            </>
          )}
        </div>
      </aside>
      <div className="content">
        {mode === "none" && (
          <main>
            <h1>Sign-in is not configured</h1>
            <p>Set ENTRA_TENANT_ID and ENTRA_API_CLIENT_ID on the API, or turn on DEVELOPMENT_AUTH for a local setup.</p>
          </main>
        )}
        {problem && mode !== "none" && <p className="failed banner">{problem}</p>}
        {mode !== "none" && children}
      </div>
    </div>
  );
}
