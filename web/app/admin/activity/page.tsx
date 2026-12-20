"use client";

import Link from "next/link";
import { useCallback, useEffect, useState } from "react";
import { api } from "../../../lib/api";

type Rebuild = {
  requestId: string;
  organizationId: string;
  organizationName: string;
  formId: string;
  modelId: string;
  status: string;
  attempts: number;
  error: string | null;
  updatedAt: string;
};
type AuditEntry = { id: string; at: string; kind: string; text: string; organizationName: string; formId: string | null; address: string };
type FormRow = { id: string; address: string };
type UsageRow = { organizationId: string | null; organizationName: string; kind: string; units: number };

const rebuildStatus: Record<string, string> = {
  done: "Rebuilt",
  skipped: "Skipped: the publication changed before it ran",
  failed: "Failed after every retry"
};

/** What happened to records in the background: every rebuild request and the audit log of finished rebuilds. */
export default function ActivityPage() {
  const [forms, setForms] = useState<FormRow[]>([]);
  const [formId, setFormId] = useState("");
  const [rebuilds, setRebuilds] = useState<Rebuild[]>([]);
  const [audit, setAudit] = useState<AuditEntry[]>([]);
  const [usage, setUsage] = useState<UsageRow[]>([]);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = useCallback(async () => {
    const query = formId ? `?formId=${formId}` : "";
    const [nextRebuilds, nextAudit, nextUsage] = await Promise.all([
      api<Rebuild[]>(`/admin/rebuilds${query}`),
      api<AuditEntry[]>("/admin/audit?take=300"),
      api<UsageRow[]>("/admin/usage")
    ]);
    setRebuilds(nextRebuilds);
    setAudit(formId ? nextAudit.filter((entry) => entry.formId === formId) : nextAudit);
    setUsage(nextUsage);
  }, [formId]);

  useEffect(() => {
    const requested = new URLSearchParams(window.location.search).get("form") || "";
    if (requested) setFormId(requested);
    api<FormRow[]>("/admin/forms").then(setForms).catch((e: Error) => setError(e.message));
  }, []);

  useEffect(() => {
    load().catch((e: Error) => setError(e.message));
    const timer = setInterval(() => load().catch(() => undefined), 20000);
    return () => clearInterval(timer);
  }, [load]);

  const address = (id: string) => forms.find((form) => form.id === id)?.address || id;

  return (
    <main className="wide">
      <h1>Activity</h1>
      <p className="note">Records are rebuilt in the background when a model is published, when a document is imported or deleted, and when a reinterpretation skips the migration for an organization. A failed rebuild is tried again after 1, 2, 4 and 8 minutes before it is marked failed here and on the overview.</p>
      {error && <p className="failed">{error}</p>}
      {notice && <p className="note">{notice}</p>}
      <p>
        <button type="button" onClick={() => {
          setError("");
          api<{ removed: number }>("/admin/records/retire", { method: "POST" })
            .then((body) => { setNotice(`Removed ${body.removed} record(s) of models that are no longer published.`); return load(); })
            .catch((e: Error) => setError(e.message));
        }}>Remove records of unpublished models</button>
        {" "}
        <button type="button" onClick={() => {
          const token = sessionStorage.getItem("eisenberg-token") || "";
          fetch("/backend/admin/audit.csv", { headers: token ? { Authorization: `Bearer ${token}` } : {} })
            .then(async (response) => {
              if (!response.ok) throw new Error("The audit log could not be downloaded.");
              const blob = await response.blob();
              const url = URL.createObjectURL(blob);
              const link = document.createElement("a");
              link.href = url;
              link.download = "audit.csv";
              link.click();
              URL.revokeObjectURL(url);
            })
            .catch((e: Error) => setError(e.message));
        }}>Download the audit log</button>
      </p>
      <label className="row">
        Form
        <select value={formId} onChange={(e) => setFormId(e.target.value)}>
          <option value="">Every form</option>
          {forms.map((form) => <option key={form.id} value={form.id}>{form.address}</option>)}
        </select>
      </label>

      <section>
        <h2>Record rebuilds</h2>
        <table>
          <thead><tr><th>When</th><th>Organization</th><th>Form</th><th>Status</th><th>Attempts</th></tr></thead>
          <tbody>
            {rebuilds.map((row) => (
              <tr key={row.requestId}>
                <td>{new Date(row.updatedAt).toLocaleString()}</td>
                <td>{row.organizationName}</td>
                <td><Link href={`/admin/forms/${row.formId}`}>{address(row.formId)}</Link></td>
                <td className={row.status === "failed" ? "failed" : undefined}>
                  {rebuildStatus[row.status] ?? row.status}
                  {row.error && <div className="note">{row.error}</div>}
                </td>
                <td>
                  {row.attempts}
                  {row.status === "failed" && (
                    <button type="button" onClick={() => api(`/admin/rebuilds/${row.requestId}/retry`, { method: "POST" }).then(() => load()).catch((e: Error) => setError(e.message))}>Try again</button>
                  )}
                </td>
              </tr>
            ))}
            {rebuilds.length === 0 && <tr><td colSpan={5}>No rebuilds yet.</td></tr>}
          </tbody>
        </table>
      </section>

      <section>
        <h2>Usage in the last 30 days</h2>
        <table>
          <thead><tr><th>Organization</th><th>Kind</th><th>Count</th></tr></thead>
          <tbody>
            {usage.map((row) => (
              <tr key={`${row.organizationId ?? "none"}:${row.kind}`}>
                <td>{row.organizationName || "No organization"}</td>
                <td>{row.kind}</td>
                <td>{row.units}</td>
              </tr>
            ))}
            {usage.length === 0 && <tr><td colSpan={3}>Nothing counted yet.</td></tr>}
          </tbody>
        </table>
      </section>

      <section>
        <h2>Audit log</h2>
        <table>
          <thead><tr><th>When</th><th>Organization</th><th>Form</th><th>What happened</th></tr></thead>
          <tbody>
            {audit.map((entry) => (
              <tr key={entry.id}>
                <td>{new Date(entry.at).toLocaleString()}</td>
                <td>{entry.organizationName}</td>
                <td>{entry.formId ? <Link href={`/admin/forms/${entry.formId}`}>{entry.address || entry.formId}</Link> : ""}</td>
                <td>{entry.text}</td>
              </tr>
            ))}
            {audit.length === 0 && <tr><td colSpan={4}>Nothing recorded yet.</td></tr>}
          </tbody>
        </table>
      </section>
    </main>
  );
}
