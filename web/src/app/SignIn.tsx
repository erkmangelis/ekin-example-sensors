import { useState } from 'react';
import { api, ApiError, demoSession, setToken } from '../lib/api';
import { Pulse } from '../ui/Icons';

/** People sign in. In the demo, every sample account is one click away. */
export function SignIn({ onSignedIn }: { onSignedIn: () => void }) {
  const demo = demoSession();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const signIn = async (address: string, secret: string) => {
    setBusy(address);
    setError(null);
    try {
      const result = await api<{ accessToken: string }>('/v1/auth/login', { method: 'POST', json: { email: address, password: secret } });
      setToken(result.accessToken);
      onSignedIn();
    } catch (e) {
      const apiError = e as ApiError;
      setError(apiError.status === 401 ? 'That email and password do not match.' : apiError.message);
      setBusy(null);
    }
  };

  return (
    <main id="main" className="signin">
      <div className="signin-card card">
        <div className="brand"><span className="brand-mark"><Pulse /></span> Sensors</div>
        <h1>Sign in</h1>
        <p className="muted">Live readings from every device, with alerts when something drifts.</p>
        {demo && (
          <div className="stack">
            <p className="small">Pick a sample account.</p>
            <ul className="account-list">
              {demo.accounts.map((account) => (
                <li key={account.email}>
                  <button type="button" className="account" disabled={busy !== null} onClick={() => signIn(account.email, demo.password)}>
                    <span className="avatar">{account.role.charAt(0)}</span>
                    <span className="grow"><strong>{account.role}</strong> <span className="faint small">{account.email}</span><span className="muted small block">{account.description}</span></span>
                    {busy === account.email && <span className="spinner" />}
                  </button>
                </li>
              ))}
            </ul>
            <p className="faint small">Password for both: {demo.password}</p>
          </div>
        )}
        <form className="stack" onSubmit={(e) => { e.preventDefault(); void signIn(email, password); }}>
          <label className="field"><span>Email</span><input className="input" type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} required /></label>
          <label className="field"><span>Password</span><input className="input" type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} required /></label>
          {error && <div className="notice error" role="alert">{error}</div>}
          <button type="submit" className={demo ? 'btn block' : 'btn primary block'} disabled={busy !== null || !email || !password}>Sign in</button>
        </form>
      </div>
    </main>
  );
}
