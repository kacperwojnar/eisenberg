"use client";

import { FormEvent, useEffect, useState } from "react";
import { api, attempt } from "../../../lib/api";

type Organization = { id: string; name: string };
type User = {
  id: string;
  email: string;
  role: string;
  disabled: boolean;
  contentUnderstandingEnabled: boolean | null;
  organizationIds: string[];
  memberships: { organizationId: string; canUpload: boolean; canEdit: boolean; canFill: boolean }[];
};

export default function UsersPage() {
  const [organizations, setOrganizations] = useState<Organization[]>([]);
  const [users, setUsers] = useState<User[]>([]);
  const [email, setEmail] = useState("");
  const [role, setRole] = useState("user");
  const [selected, setSelected] = useState<string[]>([]);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [addTo, setAddTo] = useState<Record<string, string>>({});

  function nameOf(id: string) {
    return organizations.find((organization) => organization.id === id)?.name || id;
  }

  async function load() {
    setOrganizations(await api<Organization[]>("/organizations"));
    setUsers(await api<User[]>("/users"));
  }

  useEffect(() => {
    load().catch((e: Error) => setError(e.message));
  }, []);

  function toggle(id: string) {
    setSelected((current) => current.includes(id) ? current.filter((x) => x !== id) : [...current, id]);
  }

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
    if (selected.length === 0) {
      setError("Choose at least one organization.");
      return;
    }
    const created = await run(() => api("/users", {
      method: "POST",
      body: JSON.stringify({ email, role, organizationIds: selected })
    }), "User created. They sign in with this email address.");
    if (created) {
      setEmail("");
      setSelected([]);
    }
  }

  async function addOrganization(id: string) {
    const organizationId = addTo[id];
    if (!organizationId) return;
    if (await run(() => api(`/users/${id}/organizations`, { method: "POST", body: JSON.stringify({ organizationId }) }), "Organization added."))
      setAddTo((current) => ({ ...current, [id]: "" }));
  }

  function setSwitch(id: string, enabled: boolean | null) {
    return run(() => api(`/users/${id}/content-understanding`, {
      method: "PUT",
      body: JSON.stringify({ enabled })
    }), "Reading switch saved. Files this user uploaded that have no reading yet are read again.");
  }

  return (
    <main className="wide">
      <h1>Users</h1>
      <p className="note">A user signs in with this email address. A user belongs to one or more organizations. Membership can be removed, and an account can be disabled.</p>
      {error && <p className="failed">{error}</p>}
      {notice && <p className="note">{notice}</p>}
      <form onSubmit={create}>
        <input value={email} onChange={(e) => setEmail(e.target.value)} placeholder="Email" type="email" required maxLength={320} />
        <select value={role} onChange={(e) => setRole(e.target.value)} aria-label="Role">
          <option value="user">user</option>
          <option value="admin">admin</option>
        </select>
        {organizations.map((organization) => (
          <label key={organization.id} className="row">
            <input type="checkbox" checked={selected.includes(organization.id)} onChange={() => toggle(organization.id)} />
            {organization.name}
          </label>
        ))}
        <button type="submit">Create</button>
      </form>
      <table>
        <thead><tr><th>Email</th><th>Role</th><th>Organizations</th><th>Account</th><th>Content Understanding</th></tr></thead>
        <tbody>
          {users.map((user) => {
            const missing = organizations.filter((organization) => !user.organizationIds.includes(organization.id));
            return (
              <tr key={user.id}>
                <td>{user.email}{user.disabled ? " (disabled)" : ""}</td>
                <td>{user.role}</td>
                <td>
                  {(user.memberships ?? user.organizationIds.map((organizationId) => ({ organizationId, canUpload: true, canEdit: true, canFill: true }))).map((membership) => (
                    <span key={membership.organizationId} className="row">
                      {nameOf(membership.organizationId)}
                      <label><input type="checkbox" checked={membership.canUpload} onChange={(e) => run(() => api(`/users/${user.id}/organizations/${membership.organizationId}`, { method: "PUT", body: JSON.stringify({ canUpload: e.target.checked, canEdit: membership.canEdit, canFill: membership.canFill }) }), "Access saved.")} /> upload</label>
                      <label><input type="checkbox" checked={membership.canEdit} onChange={(e) => run(() => api(`/users/${user.id}/organizations/${membership.organizationId}`, { method: "PUT", body: JSON.stringify({ canUpload: membership.canUpload, canEdit: e.target.checked, canFill: membership.canFill }) }), "Access saved.")} /> edit</label>
                      <label><input type="checkbox" checked={membership.canFill} onChange={(e) => run(() => api(`/users/${user.id}/organizations/${membership.organizationId}`, { method: "PUT", body: JSON.stringify({ canUpload: membership.canUpload, canEdit: membership.canEdit, canFill: e.target.checked }) }), "Access saved.")} /> fill</label>
                      <button type="button" onClick={() => run(() => api(`/users/${user.id}/organizations/${membership.organizationId}`, { method: "DELETE" }), "Membership removed.")}>Remove</button>
                    </span>
                  ))}
                  {user.organizationIds.length === 0 && "none"}
                  {missing.length > 0 && (
                    <form className="row" onSubmit={(event) => { event.preventDefault(); addOrganization(user.id); }}>
                      <select value={addTo[user.id] || ""} onChange={(e) => setAddTo((current) => ({ ...current, [user.id]: e.target.value }))} aria-label="Add to organization">
                        <option value="">Add to</option>
                        {missing.map((organization) => (
                          <option key={organization.id} value={organization.id}>{organization.name}</option>
                        ))}
                      </select>
                      <button type="submit" disabled={!addTo[user.id]}>Add</button>
                    </form>
                  )}
                </td>
                <td>
                  <button type="button" onClick={() => run(() => api(`/users/${user.id}/disabled`, { method: "PUT", body: JSON.stringify({ disabled: !user.disabled }) }), user.disabled ? "Account enabled." : "Account disabled.")}>
                    {user.disabled ? "Enable" : "Disable"}
                  </button>
                </td>
                <td>
                  <select
                    aria-label="Content Understanding for this user"
                    value={user.contentUnderstandingEnabled === null ? "" : String(user.contentUnderstandingEnabled)}
                    onChange={(e) => setSwitch(user.id, e.target.value === "" ? null : e.target.value === "true")}
                  >
                    <option value="">unset (use the switch for everyone)</option>
                    <option value="true">on</option>
                    <option value="false">off</option>
                  </select>
                </td>
              </tr>
            );
          })}
          {users.length === 0 && <tr><td colSpan={5}>No users yet.</td></tr>}
        </tbody>
      </table>
    </main>
  );
}
