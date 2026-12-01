"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { api } from "../../lib/api";
import { processStates } from "../../lib/process";

type Waiting = { formId: string; address: string; runId: string; liveViewUrl: string | null; statusText: string };
type Failed = { formId: string; address: string; runId: string; status: string; statusText: string };
type SettingsReport = { id: string; organizationId: string; organizationName: string; userEmail: string; createdAt: string; text: string };
type FormChange = { id: string; formId: string; address: string; organizationName: string; userEmail: string; createdAt: string; text: string };
type Process = { id: string; formId: string; address: string; state: string; freezeMode: string; createdAt: string };
type Notice = { id: string; kind: string; text: string; formId: string | null; createdAt: string };
type Attention = { waiting: Waiting[]; failed: Failed[]; settings: SettingsReport[]; formChanges: FormChange[]; processes: Process[]; notices: Notice[]; failedFiles: number };


export default function AdminHome() {
  const [attention, setAttention] = useState<Attention | null>(null);
  const [error, setError] = useState("");

  async function load() {
    setAttention(await api<Attention>("/admin/attention"));
  }

  useEffect(() => {
    load().catch((e: Error) => setError(e.message));
    // The overview is a place to wait on; it follows the work without a reload.
    const timer = setInterval(() => load().catch(() => undefined), 15000);
    return () => clearInterval(timer);
  }, []);

  async function dismiss(id: string) {
    setError("");
    try {
      await api(`/admin/notices/${id}/read`, { method: "POST" });
      await load();
    } catch (e) {
      setError((e as Error).message);
    }
  }

  async function startRun(id: string, freezeMode: "block" | "warn") {
    setError("");
    try {
      await api(`/admin/form-changes/${id}/run`, { method: "POST", body: JSON.stringify({ freezeMode }) });
      await load();
    } catch (e) {
      setError((e as Error).message);
    }
  }

  return (
    <main className="wide">
      <h1>Admin</h1>
      <p className="note">What is waiting: a run that needs a sign-in, a run that failed, a settings report, or a form whose open page no longer matches the model.</p>
      {error && <p className="failed">{error}</p>}
      {attention && (
        <div className="cards">
          <article><strong>{attention.processes.length}</strong><span>reinterpretations in progress</span></article>
          <article><strong>{attention.waiting.length}</strong><span>runs waiting for sign-in</span></article>
          <article><strong>{attention.formChanges.length + attention.settings.length}</strong><span>open reports</span></article>
          <article><strong>{attention.failedFiles}</strong><span><Link href="/admin/content-understanding">documents that could not be read</Link></span></article>
        </div>
      )}
      {attention && attention.notices.length > 0 && (
        <section>
          <h2>Notices</h2>
          <table>
            <thead><tr><th>When</th><th>Notice</th><th></th></tr></thead>
            <tbody>
              {attention.notices.map((item) => (
                <tr key={item.id}>
                  <td>{new Date(item.createdAt).toLocaleString()}</td>
                  <td>{item.formId ? <Link href={`/admin/forms/${item.formId}`}>{item.text}</Link> : item.text}</td>
                  <td><button type="button" onClick={() => dismiss(item.id)}>Dismiss</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}
      <section>
        <h2>Reinterpretations in progress</h2>
        <p className="note">Users cannot fill a form while its reinterpretation is in progress.</p>
        <table>
          <thead><tr><th>Started</th><th>Form</th><th>Step</th></tr></thead>
          <tbody>
            {attention?.processes.map((item) => (
              <tr key={item.id}>
                <td>{new Date(item.createdAt).toLocaleString()}</td>
                <td><Link href={`/admin/forms/${item.formId}`}>{item.address}</Link></td>
                <td>{processStates[item.state] ?? item.state}</td>
              </tr>
            ))}
            {attention && attention.processes.length === 0 && <tr><td colSpan={3}>None.</td></tr>}
          </tbody>
        </table>
      </section>
      <section>
        <h2>Waiting for sign-in</h2>
        <table>
          <thead><tr><th>Form</th><th>Status</th><th>Live view</th></tr></thead>
          <tbody>
            {attention?.waiting.map((item) => (
              <tr key={item.runId}>
                <td><Link href={`/admin/forms/${item.formId}`}>{item.address}</Link></td>
                <td>{item.statusText}</td>
                <td>{item.liveViewUrl ? <a href={item.liveViewUrl} target="_blank" rel="noreferrer">Open the live view</a> : "No link yet"}</td>
              </tr>
            ))}
            {attention && attention.waiting.length === 0 && <tr><td colSpan={3}>None.</td></tr>}
          </tbody>
        </table>
      </section>
      <section>
        <h2>Failed runs</h2>
        <table>
          <thead><tr><th>Form</th><th>Status</th></tr></thead>
          <tbody>
            {attention?.failed.map((item) => (
              <tr key={item.runId}>
                <td><Link href={`/admin/forms/${item.formId}`}>{item.address}</Link></td>
                <td>{item.status}: {item.statusText}</td>
              </tr>
            ))}
            {attention && attention.failed.length === 0 && <tr><td colSpan={2}>None.</td></tr>}
          </tbody>
        </table>
      </section>
      <section>
        <h2>Forms that no longer match</h2>
        <table>
          <thead><tr><th>When</th><th>Form</th><th>Organization</th><th>User</th><th>What differed</th><th></th></tr></thead>
          <tbody>
            {attention?.formChanges.map((item) => (
              <tr key={item.id}>
                <td>{new Date(item.createdAt).toLocaleString()}</td>
                <td><Link href={`/admin/forms/${item.formId}`}>{item.address}</Link></td>
                <td>{item.organizationName}</td>
                <td>{item.userEmail}</td>
                <td>{item.text}</td>
                <td>
                  {attention?.processes.some((process) => process.formId === item.formId)
                    ? <Link href={`/admin/forms/${item.formId}`}>In progress</Link>
                    : (
                      <div className="row">
                        <button type="button" onClick={() => startRun(item.id, "block")} title="Users cannot fill this form until the new model is published">Reinterpret and pause filling</button>
                        <button type="button" onClick={() => startRun(item.id, "warn")} title="Users can still fill with the old model and are warned">Reinterpret, only warn users</button>
                      </div>
                    )}
                </td>
              </tr>
            ))}
            {attention && attention.formChanges.length === 0 && <tr><td colSpan={6}>None. The extension adds a row here when the open page no longer matches the model.</td></tr>}
          </tbody>
        </table>
      </section>
      <section>
        <h2>Settings reports</h2>
        <table>
          <thead><tr><th>When</th><th>Organization</th><th>User</th><th>Text</th></tr></thead>
          <tbody>
            {attention?.settings.map((item) => (
              <tr key={item.id}>
                <td>{new Date(item.createdAt).toLocaleString()}</td>
                <td><Link href={`/admin/mismatches?organization=${item.organizationId}`}>{item.organizationName}</Link></td>
                <td>{item.userEmail}</td>
                <td>{item.text}</td>
              </tr>
            ))}
            {attention && attention.settings.length === 0 && <tr><td colSpan={4}>None.</td></tr>}
          </tbody>
        </table>
      </section>
    </main>
  );
}
