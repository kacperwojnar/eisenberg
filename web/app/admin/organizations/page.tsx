"use client";

import { FormEvent, useEffect, useState } from "react";
import { api, attempt } from "../../../lib/api";

type Organization = { id: string; name: string; settingsText: string; requiredPropertiesJson?: string };

export default function OrganizationsPage() {
  const [rows, setRows] = useState<Organization[]>([]);
  const [name, setName] = useState("");
  const [selected, setSelected] = useState("");
  const [rename, setRename] = useState("");
  const [settings, setSettings] = useState("");
  const [required, setRequired] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  async function load() {
    const next = await api<Organization[]>("/organizations");
    setRows(next);
    setSelected((current) => (next.some((row) => row.id === current) ? current : next[0]?.id || ""));
  }

  useEffect(() => {
    load().catch((e: Error) => setError(e.message));
  }, []);

  useEffect(() => {
    const row = rows.find((item) => item.id === selected);
    setSettings(row?.settingsText ?? "");
    setRename(row?.name ?? "");
    try {
      const names = JSON.parse(row?.requiredPropertiesJson || "[]") as string[];
      setRequired(Array.isArray(names) ? names.join(", ") : "");
    } catch {
      setRequired("");
    }
  }, [selected, rows]);

  function run(work: () => Promise<unknown>, done: string) {
    setError("");
    setNotice("");
    return attempt(async () => {
      await work();
      setNotice(done);
      await load();
    }, setError);
  }

  async function create(event: FormEvent) {
    event.preventDefault();
    if (await run(() => api("/organizations", { method: "POST", body: JSON.stringify({ name }) }), "Organization created."))
      setName("");
  }

  function save(event: FormEvent) {
    event.preventDefault();
    return run(() => api(`/organizations/${selected}/settings`, { method: "PUT", body: JSON.stringify({ text: settings }) }), "Settings replaced. Open reports for this organization are marked handled.");
  }

  function saveName(event: FormEvent) {
    event.preventDefault();
    return run(() => api(`/organizations/${selected}`, { method: "PUT", body: JSON.stringify({ name: rename }) }), "Organization renamed.");
  }

  const current = rows.find((row) => row.id === selected);

  return (
    <main>
      <h1>Organizations</h1>
      <p className="note">An organization is a group of users. Its settings text is what users compare a form against; they report what does not match.</p>
      {error && <p className="failed">{error}</p>}
      {notice && <p className="note">{notice}</p>}
      <form onSubmit={create}>
        <input value={name} onChange={(e) => setName(e.target.value)} placeholder="Name" required maxLength={200} />
        <button type="submit">Create</button>
      </form>
      <table>
        <thead><tr><th>Name</th><th /></tr></thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.id}>
              <td>{row.name}</td>
              <td>{row.id === selected ? "Open below" : <button type="button" onClick={() => setSelected(row.id)}>Open</button>}</td>
            </tr>
          ))}
          {rows.length === 0 && <tr><td colSpan={2}>No organizations yet.</td></tr>}
        </tbody>
      </table>
      {current && (
        <>
          <form onSubmit={saveName}>
            <h2>{current.name}</h2>
            <input value={rename} onChange={(e) => setRename(e.target.value)} required maxLength={200} aria-label="New name" />
            <button type="submit" disabled={rename.trim() === current.name}>Rename</button>
          </form>
          <form className="stack" onSubmit={save}>
            <label>
              Settings
              <textarea value={settings} onChange={(e) => setSettings(e.target.value)} rows={6} />
            </label>
            <button type="submit">Replace settings</button>
          </form>
          <form className="stack" onSubmit={(event) => {
            event.preventDefault();
            const properties = required.split(",").map((name) => name.trim()).filter(Boolean);
            return run(() => api(`/organizations/${selected}/required-properties`, { method: "PUT", body: JSON.stringify({ properties }) }), "Required properties saved. A record missing one of them cannot be filled.");
          }}>
            <label>
              Required properties
              <input value={required} onChange={(e) => setRequired(e.target.value)} placeholder="email, phone" />
            </label>
            <button type="submit">Save required properties</button>
          </form>
        </>
      )}
    </main>
  );
}
