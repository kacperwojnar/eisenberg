"use client";

import { FormEvent, Fragment, useEffect, useRef, useState } from "react";
import { api, attempt } from "../../lib/api";

type Organization = { id: string; name: string };
type FileRow = { id: string; organizationId: string; originalFileName: string; status: string; statusText: string; uploadedAt: string };
type Segment = { page: number | null; text: string; location: string };
type Cited = { id: string; label: string; properties: string[] };
type Reading = { status: string; statusText: string; text: string; segments: Segment[]; records: Cited[] };

function readingSentence(status: string, statusText: string) {
  if (statusText) return statusText;
  if (status === "processing") return "Reading the document.";
  if (status === "ready") return "Read and indexed.";
  if (status === "failed") return "Reading failed. No further detail was stored.";
  return "Saved. Waiting to be read.";
}

/** Still moving: the worker is reading it, or has not picked it up yet. */
function waiting(file: FileRow) {
  return file.status === "processing" || (file.status === "stored" && /^Waiting/.test(file.statusText));
}

export default function FilesPage() {
  const [organizations, setOrganizations] = useState<Organization[]>([]);
  const [organizationId, setOrganizationId] = useState("");
  const [files, setFiles] = useState<FileRow[]>([]);
  const [selected, setSelected] = useState<string>("");
  const [reading, setReading] = useState<Reading | null>(null);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const [query, setQuery] = useState("");
  const fileInput = useRef<HTMLInputElement>(null);

  async function loadFiles(current: string) {
    const search = query.trim() ? `&q=${encodeURIComponent(query.trim())}` : "";
    setFiles(current ? await api<FileRow[]>(`/files?organizationId=${current}${search}`) : []);
  }

  useEffect(() => {
    api<Organization[]>("/organizations")
      .then(async (mine) => {
        setOrganizations(mine);
        const first = mine[0]?.id || "";
        setOrganizationId(first);
        await loadFiles(first);
      })
      .catch((e: Error) => setError(e.message));
  }, []);

  useEffect(() => {
    if (!files.some(waiting)) return;
    const timer = setTimeout(() => loadFiles(organizationId).catch((e: Error) => setError(e.message)), 3000);
    return () => clearTimeout(timer);
  }, [files, organizationId]);

  useEffect(() => {
    if (!selected) return;
    let cancelled = false;
    api<Reading>(`/files/${selected}/reading`)
      .then((body) => { if (!cancelled) setReading(body); })
      .catch((e: Error) => { if (!cancelled) setError(e.message); });
    return () => { cancelled = true; };
  }, [selected, files]);

  function chooseOrganization(next: string) {
    setOrganizationId(next);
    setSelected("");
    setReading(null);
    loadFiles(next).catch((e: Error) => setError(e.message));
  }

  function open(id: string) {
    setReading(null);
    setSelected((current) => current === id ? "" : id);
  }

  async function upload(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const chosen = fileInput.current?.files ? [...fileInput.current.files] : [];
    if (chosen.length === 0) return;
    setError("");
    setNotice("");
    setBusy(true);
    let imported = 0;
    for (const file of chosen) {
      const form = new FormData();
      form.set("organizationId", organizationId);
      form.set("file", file);
      const ok = await attempt(() => api("/files", { method: "POST", body: form }), (message) => setError(`${file.name}: ${message}`));
      if (ok) imported++;
    }
    setBusy(false);
    if (fileInput.current) fileInput.current.value = "";
    if (imported > 0) setNotice(`${imported} document${imported === 1 ? "" : "s"} imported. Reading runs in the background.`);
    await loadFiles(organizationId).catch((e: Error) => setError(e.message));
  }

  async function remove(file: FileRow) {
    if (!window.confirm(`Delete ${file.originalFileName}? The records built from it are rebuilt without it.`)) return;
    setError("");
    setNotice("");
    const ok = await attempt(() => api(`/files/${file.id}`, { method: "DELETE" }), setError);
    if (!ok) return;
    if (selected === file.id) {
      setSelected("");
      setReading(null);
    }
    setNotice(`${file.originalFileName} deleted.`);
    await loadFiles(organizationId).catch((e: Error) => setError(e.message));
  }

  return (
    <main className="wide">
      <h1>Documents</h1>
      <p className="note">Import the files for one organization. The extractor reads each file, keeps the text with its page and place, and builds records for every published form in that organization. Only you see the files you import.</p>
      {error && <p className="failed">{error}</p>}
      {notice && <p className="note">{notice}</p>}
      {organizations.length === 0 && !error && <p>You do not belong to an organization yet. Ask an admin to add you.</p>}
      {organizations.length > 0 && (
        <form onSubmit={upload}>
          <select value={organizationId} onChange={(e) => chooseOrganization(e.target.value)} aria-label="Organization">
            {organizations.map((organization) => (
              <option key={organization.id} value={organization.id}>{organization.name}</option>
            ))}
          </select>
          <input ref={fileInput} name="file" type="file" multiple required />
          <button type="submit" disabled={busy}>{busy ? "Importing" : "Import"}</button>
        </form>
      )}
      {organizations.length > 0 && (
        <form className="row" onSubmit={(event) => { event.preventDefault(); loadFiles(organizationId).catch((e: Error) => setError(e.message)); }}>
          <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Search files and readings" aria-label="Search files and readings" />
          <button type="submit">Search</button>
        </form>
      )}
      <table>
        <thead><tr><th>Document</th><th>Imported</th><th>Extractor</th><th></th><th></th></tr></thead>
        <tbody>
          {files.map((file) => (
            <Fragment key={file.id}>
              <tr>
                <td>{file.originalFileName}</td>
                <td>{new Date(file.uploadedAt).toLocaleString()}</td>
                <td className={file.status === "failed" ? "failed" : undefined}>{readingSentence(file.status, file.statusText)}</td>
                <td><button type="button" onClick={() => open(file.id)}>{selected === file.id ? "Hide reading" : "Reading"}</button></td>
                <td><button type="button" className="danger" onClick={() => remove(file)}>Delete</button></td>
              </tr>
              {selected === file.id && reading && (
                <tr>
                  <td colSpan={5}>
                    <p>{readingSentence(reading.status, reading.statusText)}</p>
                    {reading.records.length > 0
                      ? <p>Records from this document: {reading.records.map((record) => `${record.label || "record"} (${record.properties.join(", ")})`).join("; ")}</p>
                      : <p className="note">No record cites this document yet.</p>}
                    {reading.segments.length > 0 ? reading.segments.map((segment, index) => (
                      <article key={index}>
                        <h3>Page {segment.page ?? index + 1}</h3>
                        <p className="note">{segment.location ? segment.location.slice(0, 160) : "No place on the page was stored."}</p>
                        <p style={{ whiteSpace: "pre-wrap" }}>{segment.text || "No text on this page."}</p>
                      </article>
                    )) : <p style={{ whiteSpace: "pre-wrap" }}>{reading.text || "No reading text yet."}</p>}
                  </td>
                </tr>
              )}
            </Fragment>
          ))}
          {files.length === 0 && organizations.length > 0 && <tr><td colSpan={5}>No documents yet.</td></tr>}
        </tbody>
      </table>
    </main>
  );
}
