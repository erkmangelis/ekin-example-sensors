import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react';
import { api, liveEvents, onSignOut, setToken, token, type LiveEvent } from '../lib/api';
import { linkHandler, navigate } from '../lib/router';
import type { Me } from '../lib/types';
import { Bell, Grid, LogOut, Pulse, Users } from '../ui/Icons';
import { AlertsPage } from './AlertsPage';
import { Dashboard } from './Dashboard';
import { DevicePage } from './DevicePage';
import { SignIn } from './SignIn';
import { TeamPage } from './TeamPage';

interface Live {
  me: Me;
  can: (permission: string) => boolean;
  connected: boolean;
  /** Calls the handler for every live event while the component is mounted. */
  subscribe: (handler: (event: LiveEvent) => void) => () => void;
}

const LiveContext = createContext<Live | null>(null);
export const useLive = () => useContext(LiveContext)!;

/** Live events for this page, with a cleanup: the hook every page uses. */
export function useLiveEvents(handler: (event: LiveEvent) => void) {
  const { subscribe } = useLive();
  const latest = useRef(handler);
  latest.current = handler;
  useEffect(() => subscribe((event) => latest.current(event)), [subscribe]);
}

export function Shell({ path }: { path: string }) {
  const [signedIn, setSignedIn] = useState(() => token() !== null);
  const [me, setMe] = useState<Me | null>(null);
  const [connected, setConnected] = useState(false);
  const [openAlerts, setOpenAlerts] = useState(0);
  const handlers = useRef(new Set<(event: LiveEvent) => void>());

  useEffect(() => onSignOut(() => { setSignedIn(false); setMe(null); }), []);

  useEffect(() => {
    if (!signedIn) return;
    api<Me>('/v1/me').then(setMe, () => {});
    const refreshCount = () => api<unknown[]>('/v1/alerts?open=true&limit=200').then((alerts) => setOpenAlerts(alerts.length), () => {});
    refreshCount();
    return liveEvents((event) => {
      if (event.type !== 'readings.received') refreshCount();
      handlers.current.forEach((handler) => handler(event));
    }, setConnected);
  }, [signedIn]);

  const subscribe = useCallback((handler: (event: LiveEvent) => void) => {
    handlers.current.add(handler);
    return () => { handlers.current.delete(handler); };
  }, []);

  if (!signedIn) return <SignIn onSignedIn={() => setSignedIn(true)} />;
  if (!me) return null;

  const can = (permission: string) => me.permissions.includes(permission);
  const device = /^\/devices\/([0-9a-f-]{36})$/.exec(path);
  const section = path.startsWith('/alerts') ? 'alerts' : path.startsWith('/team') ? 'team' : 'devices';
  const nav = (to: string, label: string, icon: React.ReactNode, active: boolean, extra?: React.ReactNode) => (
    <a href={to} onClick={linkHandler(to)} aria-current={active ? 'page' : undefined}>{icon}<span className="label">{label}</span>{extra}</a>
  );

  return (
    <LiveContext.Provider value={{ me, can, connected, subscribe }}>
      <header className="shell-top">
        <div className="shell-top-inner">
          <a href="/" onClick={linkHandler('/')} className="brand"><span className="brand-mark"><Pulse /></span><span>Sensors</span></a>
          <nav className="nav" aria-label="Sections">
            {nav('/', 'Devices', <Grid />, section === 'devices')}
            {nav('/alerts', 'Alerts', <Bell />, section === 'alerts', openAlerts > 0 ? <span className="count">{openAlerts}</span> : null)}
            {can('users.roles.manage') && nav('/team', 'Team', <Users />, section === 'team')}
          </nav>
          <div className="who">
            <span>{me.email}</span>
            <button type="button" className="btn ghost icon-btn" aria-label="Sign out" title="Sign out"
              onClick={() => { void api('/v1/auth/logout', { method: 'POST' }).catch(() => {}); setToken(null); setSignedIn(false); setMe(null); navigate('/'); }}>
              <LogOut />
            </button>
          </div>
        </div>
      </header>
      <main id="main" className="page">
        {device ? <DevicePage id={device[1]!} /> : section === 'alerts' ? <AlertsPage /> : section === 'team' ? <TeamPage /> : <Dashboard />}
      </main>
    </LiveContext.Provider>
  );
}
