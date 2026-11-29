"use client";

import { useCallback, useEffect, useState } from "react";
import { api } from "../../../../lib/api";
import { processStates } from "../../../../lib/process";

type Process = {
  id: string;
  state: string;
  active: boolean;
  freezeMode: string;
  draftModelId: string | null;
  failureReason: string | null;
  createdAt: string;
  updatedAt: string;
};
type Problem = { instanceId: string; label: string; property: string | null; message: string };
type Migration = { id: string; organizationId: string; organizationName: string; status: string; keptCount: number; droppedCount: number; problems: Problem[] };
type Detail = { process: Process; migrations: Migration[] };

/** The reinterpretation started from a form-change report: its step, and the admin's decisions. */
export default function ProcessPanel({ formId, onChange }: { formId: string; onChange: () => void }) {
  const [detail, setDetail] = useState<Detail | null>(null);
  const [skip, setSkip] = useState<string[]>([]);
  const [reason, setReason] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    const processes = await api<Process[]>(`/admin/reinterpretations?formId=${formId}`);
    const latest = processes[0];
    if (!latest) { setDetail(null); return null; }
    const next = await api<Detail>(`/admin/reinterpretations/${latest.id}`);
    setDetail(next);
    return next;
  }, [formId]);

  useEffect(() => {
    let stopped = false;
    let lastState = "";
    async function poll() {
      const next = await load();
      if (stopped) return;
      if (next && next.process.state !== lastState) {
        if (lastState) onChange();
        lastState = next.process.state;
      }
      if (next?.process.active) setTimeout(() => poll().catch((e: Error) => setError(e.message)), 4000);
    }
    poll().catch((e: Error) => setError(e.message));
    return () => { stopped = true; };
  }, [load, onChange]);

  async function act(path: string, body: unknown) {
    setError("");
    setBusy(true);
    try {
      await api(`/admin/reinterpretations/${detail!.process.id}/${path}`, { method: "POST", body: JSON.stringify(body) });
      // The process moves on in the worker; give it a moment before reading the new step.
      setTimeout(() => load().then(() => onChange()).catch((e: Error) => setError(e.message)).finally(() => setBusy(false)), 1500);
    } catch (e) {
      setError((e as Error).message);
      setBusy(false);
    }
  }

  if (!detail) return null;
  const { process, migrations } = detail;
  const state = processStates[process.state] ?? process.state;
  const reviewing = process.state === "AwaitingReview";
  const migrating = process.state === "AwaitingMigrationReview";
  const canReject = process.active && process.state !== "Publishing";

  return (
    <section>
      <h2>Reinterpretation after a form change</h2>
      <p>
        <strong>{state}</strong>
        <span className="note"> since {new Date(process.updatedAt).toLocaleString()}</span>
      </p>
      {process.active && (
        <p className="note">
          {process.freezeMode === "warn"
            ? "Users can still fill this form with the old model, and the extension warns them that it changed."
            : "Filling this form is paused for users until the new model is published or the process stops."}
        </p>
      )}
      {process.failureReason && !process.active && <p className={process.state === "Completed" ? "note" : "failed"}>{process.failureReason}</p>}
      {error && <p className="failed">{error}</p>}

      {reviewing && (
        <div className="row">
          <p className="note">Review and edit the draft below. Accepting it works out how each organization&apos;s records move to the new model. Nothing is published yet.</p>
          <button type="button" disabled={busy} onClick={() => act("accept-draft", {})}>Accept the draft</button>
        </div>
      )}

      {migrations.length > 0 && (
        <table>
          <thead><tr><th>Organization</th><th>Records kept</th><th>Records dropped</th><th>What changes</th>{migrating && <th>Rebuild from documents instead</th>}<th>Status</th></tr></thead>
          <tbody>
            {migrations.map((item) => (
              <tr key={item.id}>
                <td>{item.organizationName}</td>
                <td>{item.keptCount}</td>
                <td>{item.droppedCount}</td>
                <td>
                  {item.problems.length === 0 ? "Nothing is lost." : (
                    <ul>
                      {item.problems.slice(0, 12).map((problem, index) => (
                        <li key={index}>{problem.label}: {problem.message}</li>
                      ))}
                      {item.problems.length > 12 && <li>and {item.problems.length - 12} more</li>}
                    </ul>
                  )}
                </td>
                {migrating && (
                  <td>
                    <input
                      type="checkbox"
                      checked={skip.includes(item.organizationId)}
                      onChange={(event) => setSkip((current) => event.target.checked ? [...current, item.organizationId] : current.filter((value) => value !== item.organizationId))}
                    />
                  </td>
                )}
                <td>{item.status}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      {migrating && (
        <div className="row">
          <button type="button" disabled={busy} onClick={() => act("accept-migration", { skipOrganizationIds: skip })}>Accept the migration and publish</button>
        </div>
      )}

      {canReject && (
        <form className="row" onSubmit={(event) => { event.preventDefault(); act("reject", { reason }); }}>
          <input value={reason} onChange={(event) => setReason(event.target.value)} placeholder="Why (optional)" />
          <button type="submit" disabled={busy}>Reject and unfreeze</button>
        </form>
      )}
    </section>
  );
}
