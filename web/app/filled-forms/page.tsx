"use client";

import { useEffect, useState } from "react";
import { api } from "../../lib/api";

type Row = { id: string; createdAt: string; summary: string; formAddress: string; recordLabel: string; organizationName?: string };
type Session = { id: string; formId: string; instanceId: string; step: number; updatedAt: string };

export default function FilledFormsPage() {
  const [rows, setRows] = useState<Row[]>([]);
  const [sessions, setSessions] = useState<Session[]>([]);
  const [error, setError] = useState("");

  useEffect(() => {
    Promise.all([api<Row[]>("/filled-forms"), api<Session[]>("/fill-sessions")])
      .then(([nextRows, nextSessions]) => { setRows(nextRows); setSessions(nextSessions); })
      .catch((e: Error) => setError(e.message));
  }, []);

  return (
    <main className="wide">
      <h1>Filled forms</h1>
      <p className="note">Information only. These records cannot be changed or deleted here. The values that were entered stay on the website that was filled.</p>
      {error && <p className="failed">{error}</p>}
      {sessions.length > 0 && (
        <section>
          <h2>Fill progress</h2>
          <p className="note">The last step filled for each record. The values themselves are not stored.</p>
          <table>
            <thead><tr><th>When</th><th>Step</th></tr></thead>
            <tbody>
              {sessions.map((session) => (
                <tr key={session.id}>
                  <td>{new Date(session.updatedAt).toLocaleString()}</td>
                  <td>{session.step}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}
      <table>
        <thead><tr><th>When</th><th>Organization</th><th>Form</th><th>Record</th><th>Summary</th></tr></thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.id}>
              <td>{new Date(row.createdAt).toLocaleString()}</td>
              <td>{row.organizationName || "—"}</td>
              <td>{row.formAddress || "—"}</td>
              <td>{row.recordLabel || "—"}</td>
              <td>{row.summary}</td>
            </tr>
          ))}
          {rows.length === 0 && <tr><td colSpan={5}>Nothing has been filled yet. The extension adds a row each time it fills a page.</td></tr>}
        </tbody>
      </table>
    </main>
  );
}
