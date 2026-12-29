import { useEffect, useState } from 'react';
import { api, ApiError } from '../lib/api';
import { useToast } from '../ui/Toast';

interface Member { id: string; email: string | null; roles: string[] }

const ROLES: [string, string][] = [
  ['operator', 'Watches the dashboard and acknowledges alerts'],
  ['admin', 'Also adds devices, sets alert rules and adds people'],
  ['auditor', 'Reads the dashboard and the audit log, changes nothing'],
];

/** Who can see the dashboard, and adding someone: they get an email with a code to set their password. */
export function TeamPage() {
  const toast = useToast();
  const [members, setMembers] = useState<Member[] | null>(null);
  const [email, setEmail] = useState('');
  const [role, setRole] = useState('operator');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const load = () => api<{ items: Member[] }>('/v1/admin/users?pageSize=100').then((page) => setMembers(page.items), () => setMembers([]));
  useEffect(() => { void load(); }, []);

  const add = async () => {
    setBusy(true);
    setError(null);
    try {
      await api('/v1/admin/team', { method: 'POST', json: { email, role } });
      toast(`${email} is added and has an email with a code to set a password`);
      setEmail('');
      void load();
    } catch (e) {
      setError((e as ApiError).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <div className="page-head"><h1>Team</h1></div>
      <div className="two-col">
        <section className="card">
          {members === null ? <div className="skeleton" style={{ height: 120, margin: 16 }} /> : (
            <ul className="list">
              {members.map((member) => (
                <li key={member.id}>
                  <span className="avatar">{(member.email ?? '?').charAt(0).toUpperCase()}</span>
                  <span className="grow">{member.email}</span>
                  {member.roles.map((r) => <span key={r} className="badge">{r}</span>)}
                  {member.roles.length === 0 && <span className="badge warn">no role</span>}
                </li>
              ))}
            </ul>
          )}
        </section>
        <form className="card pad stack" onSubmit={(e) => { e.preventDefault(); void add(); }}>
          <h2 style={{ fontSize: '1rem' }}>Add someone</h2>
          <label className="field"><span>Email</span><input className="input" type="email" value={email} onChange={(e) => setEmail(e.target.value)} required /></label>
          <fieldset className="stack" style={{ border: 0, padding: 0, margin: 0, '--gap': '8px' } as React.CSSProperties}>
            <legend className="small" style={{ fontWeight: 600, marginBottom: 6 }}>Role</legend>
            {ROLES.map(([value, description]) => (
              <label key={value} className="check" style={{ alignItems: 'flex-start' }}>
                <input type="radio" name="role" value={value} checked={role === value} onChange={() => setRole(value)} />
                <span><strong style={{ textTransform: 'capitalize' }}>{value}</strong><span className="muted small block">{description}</span></span>
              </label>
            ))}
          </fieldset>
          {error && <div className="notice error" role="alert">{error}</div>}
          <button type="submit" className="btn primary" disabled={busy || !email}>Add and email a code</button>
        </form>
      </div>
    </>
  );
}
