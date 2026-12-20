"use client";

import { FormEvent, useEffect, useRef, useState } from "react";
import { ApiError, api, attempt, type FieldProblem } from "../../lib/api";

type Source = { fileName?: string; page?: number | null; location?: string };
type Property = { name: string; description: string; kind: string; required: boolean; limits?: string; shownWhen?: string; pageLabel: string; options: string[]; incomplete?: boolean };
type Instance = {
  id: string;
  organizationId: string;
  organizationName: string;
  modelId: string;
  formId: string | null;
  formAddress: string;
  frozen?: boolean;
  freezeMode?: string | null;
  typeName: string;
  subclassName: string | null;
  label: string;
  generated: boolean;
  needsReview?: boolean;
  missing?: string[] | null;
  values: Record<string, string> | null;
  sources: Record<string, Source> | null;
  properties: Property[];
};
type ModelType = { name: string; subclassOf: string | null; properties: Property[] };
type PublishedModel = { key: string; organizationId: string; organizationName: string; formId: string; modelId: string; address: string; frozen?: boolean; freezeMode?: string | null; types: ModelType[] };

function split(problems: FieldProblem[]) {
  const byField: Record<string, string> = {};
  const rest: string[] = [];
  for (const problem of problems) {
    if (problem.property) byField[problem.property] = problem.message;
    else rest.push(problem.message);
  }
  return { byField, rest: rest.join(" ") };
}

function Field({ property, value, error, source, onChange }: { property: Property; value: string; error?: string; source?: Source; onChange: (value: string) => void }) {
  const place = source?.location ? source.location.slice(0, 120) : "";
  return (
    <label>
      <span>{property.pageLabel || property.name}{property.required ? " *" : ""}</span>
      {property.description && <span className="note">{property.description}</span>}
      {property.shownWhen && <span className="note">Only asked when {property.shownWhen}.</span>}
      {property.limits && <span className="note">{property.limits}</span>}
      {source !== undefined && (
        <span className="note">
          {source?.fileName
            ? `From ${source.fileName}${source.page ? `, page ${source.page}` : ""}${place ? `, ${place}` : ""}`
            : "The reading does not locate this value."}
        </span>
      )}
      {property.options.length > 0 && !property.incomplete ? (
        <select value={value} onChange={(e) => onChange(e.target.value)}>
          <option value="">Choose</option>
          {value && !property.options.includes(value) && <option value={value}>{value}</option>}
          {property.options.map((option) => <option key={option} value={option}>{option}</option>)}
        </select>
      ) : (
        <>
          <input
            type="text"
            inputMode={property.kind === "number" ? "decimal" : undefined}
            value={value}
            list={property.options.length > 0 ? `options-${property.name}` : undefined}
            placeholder={property.kind === "date" ? "YYYY-MM-DD" : property.incomplete ? "As the documents state it" : undefined}
            onChange={(e) => onChange(e.target.value)}
          />
          {property.options.length > 0 && (
            <datalist id={`options-${property.name}`}>
              {property.options.map((option) => <option key={option} value={option} />)}
            </datalist>
          )}
        </>
      )}
      {error && <span className="failed">{error}</span>}
    </label>
  );
}

export default function InstancesPage() {
  const [instances, setInstances] = useState<Instance[]>([]);
  const [selected, setSelected] = useState<Instance | null>(null);
  const [values, setValues] = useState<Record<string, string>>({});
  const [label, setLabel] = useState("");
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});
  const [models, setModels] = useState<PublishedModel[]>([]);
  const [modelKey, setModelKey] = useState("");
  const [typeName, setTypeName] = useState("");
  const [draft, setDraft] = useState<Record<string, string>>({});
  const [draftErrors, setDraftErrors] = useState<Record<string, string>>({});
  const [newLabel, setNewLabel] = useState("");
  const [adding, setAdding] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [query, setQuery] = useState("");
  const selectedRef = useRef<Instance | null>(null);

  async function load() {
    const body = await api<{ instances: Instance[] }>(query.trim() ? `/form-instances?q=${encodeURIComponent(query.trim())}` : "/form-instances");
    setInstances(body.instances);
    const published = await api<PublishedModel[]>("/published-models");
    setModels(published);
    setModelKey((current) => (published.some((item) => item.key === current) ? current : published[0]?.key || ""));
    return body.instances;
  }

  useEffect(() => {
    load().catch((e: Error) => setError(e.message));
  }, []);

  // Records are rebuilt in the background after an upload or a publication. The stream says when the
  // change feed moves. Polling stays as the fallback if the stream cannot be opened.
  useEffect(() => {
    let latest: number | null = null;
    let stopped = false;
    const controller = new AbortController();
    async function refresh(next: number) {
      if (stopped) return;
      if (latest !== null && next > latest && !selectedRef.current) {
        await load();
        setNotice("Records were rebuilt. The list is up to date.");
      }
      latest = next;
    }
    async function listen() {
      const token = (await import("../../lib/api")).signInToken();
      const response = await fetch("/backend/records-changes/stream", { headers: token ? { Authorization: `Bearer ${token}` } : {}, signal: controller.signal });
      if (!response.ok || !response.body) throw new Error("stream");
      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = "";
      while (!stopped) {
        const chunk = await reader.read();
        if (chunk.done) break;
        buffer += decoder.decode(chunk.value, { stream: true });
        const parts = buffer.split("\n\n");
        buffer = parts.pop() ?? "";
        for (const part of parts) {
          const line = part.split("\n").find((item) => item.startsWith("data: "));
          if (line) await refresh(Number(line.slice(6)));
        }
      }
    }
    listen().catch(() => {
      const timer = setInterval(() => {
        api<{ latest: number }>(`/records-changes?after=${latest ?? 0}`).then((body) => refresh(body.latest)).catch(() => {});
      }, 15000);
      controller.signal.addEventListener("abort", () => clearInterval(timer));
    });
    return () => { stopped = true; controller.abort(); };
  }, []);

  useEffect(() => { selectedRef.current = selected; }, [selected]);

  function open(instance: Instance | null) {
    setSelected(instance);
    setLabel(instance?.label ?? "");
    setValues(instance?.values ?? {});
    setFieldErrors({});
    setError("");
  }

  async function save(event: FormEvent) {
    event.preventDefault();
    if (!selected) return;
    setError("");
    setNotice("");
    setFieldErrors({});
    try {
      await api(`/form-instances/${selected.id}`, { method: "PUT", body: JSON.stringify({ label, values }) });
      const next = await load();
      open(next.find((item) => item.id === selected.id) ?? null);
      setNotice("Record saved. Open the form address, then choose this record in the extension.");
    } catch (e) {
      if (e instanceof ApiError && e.problems.length > 0) {
        const { byField, rest } = split(e.problems);
        setFieldErrors(byField);
        setError(rest || "Some values were not accepted. See the fields below.");
      } else {
        setError((e as Error).message);
      }
    }
  }

  async function remove() {
    if (!selected) return;
    const warning = selected.generated
      ? "Delete this record? It was built from the documents, so the next rebuild may build it again."
      : "Delete this record? This cannot be undone.";
    if (!window.confirm(warning)) return;
    setNotice("");
    const ok = await attempt(() => api(`/form-instances/${selected.id}`, { method: "DELETE" }), setError);
    if (!ok) return;
    open(null);
    setNotice("Record deleted.");
    await load().catch((e: Error) => setError(e.message));
  }

  const model = models.find((item) => item.key === modelKey) || models[0];
  const chosen = model?.types?.find((type) => type.name === typeName) || model?.types?.[0];

  async function add(event: FormEvent) {
    event.preventDefault();
    if (!model || !chosen) return;
    setDraftErrors({});
    setError("");
    setNotice("");
    try {
      await api("/form-instances", {
        method: "POST",
        body: JSON.stringify({
          organizationId: model.organizationId,
          modelId: model.modelId,
          typeName: chosen.name,
          label: newLabel || chosen.name,
          values: draft
        })
      });
      setNewLabel("");
      setDraft({});
      setAdding(false);
      setNotice("Record added.");
      await load();
    } catch (e) {
      if (e instanceof ApiError && e.problems.length > 0) {
        const { byField, rest } = split(e.problems);
        setDraftErrors(byField);
        setError(rest || "Some values were not accepted. See the fields below.");
      } else {
        setError((e as Error).message);
      }
    }
  }

  const groups = new Map<string, Instance[]>();
  for (const instance of instances) {
    const key = `${instance.organizationId}:${instance.modelId}`;
    groups.set(key, [...(groups.get(key) ?? []), instance]);
  }
  const emptyModels = models.filter((item) => !groups.has(item.key));

  return (
    <main className="wide">
      <h1>Records</h1>
      <p className="note">The extractor builds these from the organization&apos;s documents and the published form. Open the form address in the browser, then choose the record in the extension.</p>
      {error && <p className="failed">{error}</p>}
      {notice && <p className="note">{notice}</p>}
      {models.filter((item) => item.frozen).map((item) => (
        <p key={item.key} className="failed">
          {item.address}: {item.freezeMode === "warn"
            ? "this form changed and is being updated. Check every field the extension fills before you submit."
            : "this form is being updated after a reported change. Filling is paused until the new model is published."}
        </p>
      ))}
      {models.length === 0 && <p>No form is published to your organizations yet. The admin publishes forms; records appear here after that.</p>}
      <form className="row" onSubmit={(event) => { event.preventDefault(); load().catch((e: Error) => setError(e.message)); }}>
        <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Search records" aria-label="Search records" />
        <button type="submit">Search</button>
      </form>

      {models.length > 0 && model && (
        adding ? (
          <form className="stack" onSubmit={add}>
            <h2>Add a record</h2>
            <label>
              Form
              <select value={model.key} onChange={(e) => {
                const next = models.find((item) => item.key === e.target.value) || models[0];
                setModelKey(next.key);
                setTypeName(next?.types?.[0]?.name || "");
                setDraft({});
                setDraftErrors({});
              }}>
                {models.map((item) => <option key={item.key} value={item.key}>{item.organizationName} · {item.address}</option>)}
              </select>
            </label>
            <label>
              Type
              <select value={chosen?.name ?? ""} onChange={(e) => { setTypeName(e.target.value); setDraft({}); setDraftErrors({}); }}>
                {(model.types ?? []).map((type) => (
                  <option key={type.name} value={type.name}>{type.subclassOf ? `${type.name} (a kind of ${type.subclassOf})` : type.name}</option>
                ))}
              </select>
            </label>
            <label>Record name<input value={newLabel} onChange={(e) => setNewLabel(e.target.value)} placeholder={chosen?.name || "Record name"} maxLength={200} /></label>
            {!chosen && <p className="note">This published model has no types.</p>}
            {chosen?.properties.map((property) => (
              <Field
                key={property.name}
                property={property}
                value={draft[property.name] ?? ""}
                error={draftErrors[property.name]}
                onChange={(value) => setDraft((current) => ({ ...current, [property.name]: value }))}
              />
            ))}
            <div className="row">
              <button type="submit" disabled={!chosen}>Add the record</button>
              <button type="button" onClick={() => { setAdding(false); setDraftErrors({}); }}>Cancel</button>
            </div>
          </form>
        ) : (
          <div className="row"><button type="button" onClick={() => { setAdding(true); open(null); }}>Add a record by hand</button></div>
        )
      )}

      <div className="split">
        <div>
          {[...groups.entries()].map(([key, items]) => (
            <section key={key}>
              <h2>{items[0].organizationName || "Organization"}</h2>
              <p>
                <a href={items[0].formAddress} target="_blank" rel="noreferrer">{items[0].formAddress}</a>
                {items[0].frozen && <span className="stamp">being updated</span>}
              </p>
              <ul className="record-list">
                {items.map((instance) => (
                  <li key={instance.id}>
                    <button type="button" aria-pressed={selected?.id === instance.id} onClick={() => { setAdding(false); open(instance); }}>
                      <strong>{instance.label || instance.typeName}</strong>
                      <span>{instance.subclassName || instance.typeName}{instance.generated ? "" : " · corrected or added by hand"}{instance.needsReview ? " · needs review" : ""}</span>
                    </button>
                  </li>
                ))}
              </ul>
            </section>
          ))}
          {emptyModels.map((item) => (
            <section key={item.key}>
              <h2>{item.organizationName}</h2>
              <p><a href={item.address} target="_blank" rel="noreferrer">{item.address}</a></p>
              <p className="note">No records yet. Import a document for {item.organizationName}, or add one by hand.</p>
            </section>
          ))}
        </div>
        {selected && (
          <form className="stack" onSubmit={save}>
            <h2>{selected.label || selected.typeName}</h2>
            <p>Open <a href={selected.formAddress} target="_blank" rel="noreferrer">{selected.formAddress}</a>, then choose this record in the extension.</p>
            <label>Record name<input value={label} onChange={(e) => setLabel(e.target.value)} maxLength={200} /></label>
            {selected.properties.length === 0 && <p className="note">This type has no fields.</p>}
            {selected.properties.map((property) => (
              <Field
                key={property.name}
                property={property}
                value={values[property.name] ?? ""}
                error={fieldErrors[property.name]}
                source={selected.sources?.[property.name] ?? {}}
                onChange={(value) => setValues((current) => ({ ...current, [property.name]: value }))}
              />
            ))}
            <div className="row">
              <button type="submit">Save record</button>
              <button type="button" onClick={() => open(null)}>Close</button>
              <button type="button" className="danger" onClick={remove}>Delete record</button>
            </div>
          </form>
        )}
      </div>
    </main>
  );
}
