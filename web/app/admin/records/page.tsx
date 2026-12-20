"use client";

import { useEffect, useState } from "react";
import { api } from "../../../lib/api";

type Organization = { id: string; name: string };
type RecordRow = {
  id: string;
  organizationId: string;
  organizationName: string;
  typeName: string;
  label: string;
  generated: boolean;
  needsReview: boolean;
  updatedAt: string;
};

export default function AdminRecordsPage() {
  const [organizations, setOrganizations] = useState<Organization[]>([]);
  const [organizationId, setOrganizationId] = useState("");
  const [rows, setRows] = useState<RecordRow[]>([]);
  const [error, setError] = useState("");

  async function load(selected: string) {
    const query = selected ? `?organizationId=${selected}` : "";
    setRows(await api<RecordRow[]>(`/admin/records${query}`));
  }

  useEffect(() => {
    api<Organization[]>("/organizations").then(setOrganizations).catch((e: Error) => setError(e.message));
  }, []);

  useEffect(() => {
    load(organizationId).catch((e: Error) => setError(e.message));
  }, [organizationId]);

  return (
    <main className="wide">
      <h1>Records</h1>
      <p className="note">Every current and older record. Users see only records of the model published to their organization. A record marked for review is missing a required value.</p>
      {error && <p className="failed">{error}</p>}
      <label className="row">
        Organization
        <select value={organizationId} onChange={(e) => setOrganizationId(e.target.value)}>
          <option value="">Every organization</option>
          {organizations.map((organization) => <option key={organization.id} value={organization.id}>{organization.name}</option>)}
        </select>
      </label>
      <table>
        <thead><tr><th>Updated</th><th>Organization</th><th>Record</th><th>Type</th><th>State</th></tr></thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.id}>
              <td>{new Date(row.updatedAt).toLocaleString()}</td>
              <td>{row.organizationName}</td>
              <td>{row.label || row.typeName}</td>
              <td>{row.typeName}</td>
              <td>{row.needsReview ? "needs review" : row.generated ? "generated" : "corrected"}</td>
            </tr>
          ))}
          {rows.length === 0 && <tr><td colSpan={5}>No records yet.</td></tr>}
        </tbody>
      </table>
    </main>
  );
}
