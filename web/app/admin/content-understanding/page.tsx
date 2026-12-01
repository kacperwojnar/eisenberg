"use client";

import { useEffect, useState } from "react";
import { api, attempt } from "../../../lib/api";

type FileRow = {
  id: string;
  organizationName: string;
  uploadedBy: string;
  originalFileName: string;
  status: string;
  statusText: string;
  contentUnderstandingEnabled: boolean | null;
  uploadedAt: string;
  hasReading: boolean;
};

function sentence(file: FileRow) {
  if (file.statusText) return file.statusText;
  if (file.status === "failed") return "Reading failed.";
  if (file.status === "ready") return "Read and indexed.";
  if (file.status === "processing") return "Reading the document.";
  return "Saved. No reading result yet.";
}

export default function ContentUnderstandingPage() {
  const [enabled, setEnabled] = useState(false);
  const [connected, setConnected] = useState(false);
  const [files, setFiles] = useState<FileRow[]>([]);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  async function load() {
    const global = await api<{ enabled: boolean; connected: boolean }>("/content-understanding");
    setEnabled(global.enabled);
    setConnected(global.connected);
    setFiles(await api<FileRow[]>("/admin/files"));
  }

  useEffect(() => {
    load().catch((e: Error) => setError(e.message));
  }, []);

  useEffect(() => {
    if (!files.some((file) => file.status === "processing" || /^Waiting/.test(file.statusText))) return;
    const timer = setTimeout(() => load().catch((e: Error) => setError(e.message)), 4000);
    return () => clearTimeout(timer);
  }, [files]);

  function run(work: () => Promise<{ queued?: number } | void>, done: (queued: number) => string) {
    setError("");
    setNotice("");
    return attempt(async () => {
      const result = await work();
      setNotice(done(result && typeof result === "object" && "queued" in result ? result.queued ?? 0 : 0));
      await load();
    }, setError);
  }

  const queuedText = (queued: number) => queued > 0 ? ` ${queued} file${queued === 1 ? " is" : "s are"} read again.` : "";

  return (
    <main className="wide">
      <h1>Reading</h1>
      <p className="note">
        Content Understanding is <strong>{connected ? "connected" : "not connected"}</strong>.
        {!connected && " Until it is, plain-text files are read locally and other files wait."}
        {" "}The most specific switch wins: this import, otherwise the user, otherwise the switch for everyone.
        Turning a switch on reads again the files that have no reading yet. Files are not uploaded or deleted here.
      </p>
      {error && <p className="failed">{error}</p>}
      {notice && <p className="note">{notice}</p>}
      <label className="row">
        <input
          type="checkbox"
          checked={enabled}
          onChange={(e) => run(() => api<{ queued: number }>("/content-understanding", { method: "PUT", body: JSON.stringify({ enabled: e.target.checked }) }),
            (queued) => `The switch for everyone is ${e.target.checked ? "on" : "off"}.${queuedText(queued)}`)}
        />
        On for everyone
      </label>
      <table>
        <thead><tr><th>Organization</th><th>Import</th><th>Uploaded by</th><th>Reading</th><th>Switch</th><th></th></tr></thead>
        <tbody>
          {files.map((file) => (
            <tr key={file.id}>
              <td>{file.organizationName}</td>
              <td>{file.originalFileName}<div className="note">{new Date(file.uploadedAt).toLocaleString()}</div></td>
              <td>{file.uploadedBy}</td>
              <td className={file.status === "failed" ? "failed" : undefined}>{sentence(file)}</td>
              <td>
                <select
                  aria-label="Content Understanding for this import"
                  value={file.contentUnderstandingEnabled === null ? "" : String(file.contentUnderstandingEnabled)}
                  onChange={(e) => {
                    const value = e.target.value === "" ? null : e.target.value === "true";
                    run(() => api<{ queued: number }>(`/files/${file.id}/content-understanding`, { method: "PUT", body: JSON.stringify({ enabled: value }) }),
                      (queued) => `Switch saved for ${file.originalFileName}.${queuedText(queued)}`);
                  }}
                >
                  <option value="">unset</option>
                  <option value="true">on</option>
                  <option value="false">off</option>
                </select>
              </td>
              <td>
                <button
                  type="button"
                  disabled={file.status === "processing"}
                  title="Drop the stored reading and read the file again"
                  onClick={() => {
                    if (file.hasReading && !window.confirm(`Read ${file.originalFileName} again? Its current reading is replaced.`)) return;
                    run(() => api(`/admin/files/${file.id}/read`, { method: "POST" }), () => `${file.originalFileName} is read again.`);
                  }}
                >
                  Read again
                </button>
              </td>
            </tr>
          ))}
          {files.length === 0 && <tr><td colSpan={6}>No imports yet.</td></tr>}
        </tbody>
      </table>
    </main>
  );
}
