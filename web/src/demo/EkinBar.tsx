import { useEffect, useState, useSyncExternalStore } from 'react';
import { api, demoSession } from '../lib/api';
import type { DemoEmail } from '../lib/types';
import { Dialog } from '../ui/Dialog';
import { Copy, External, Inbox, Info, Refresh, Sliders } from '../ui/Icons';
import { useToast } from '../ui/Toast';
import { Simulator, type Mode } from './simulator';
import './ekin.css';

// Everything in this file is about the demo, not about monitoring. It is the only part of the page
// in Ekin's colours; the app itself has its own look.

const REPO = 'https://github.com/erkmangelis/ekin-example-sensors';
const COMMAND = 'ek new Sensors --auth identity --db postgres --email smtp --jobs hangfire --realtime --timeseries --cache memory --agents claude';
const CONFIGURATOR = 'https://getekin.dev/new/?name=Sensors&auth=identity&db=postgres&email=smtp&jobs=hangfire&realtime=true&timeseries=true&cache=memory&agents=claude';

const OPTIONS: [string, string][] = [
  ['--timeseries', 'Readings go into a TimescaleDB hypertable (Apache-2 features only), in batches. Minute and hour summaries are built by a job, because continuous aggregates need the Timescale License.'],
  ['--db postgres', 'TimescaleDB is a PostgreSQL extension, and the demo gives each visitor a database of their own.'],
  ['--realtime', 'Every batch a device sends moves the dashboard at once, over server-sent events.'],
  ['--jobs hangfire', 'The minute and hour summaries are a job every minute, and alert emails go out in a job that sends each one once.'],
  ['--cache memory', 'Device keys and metric names are cached for 30 seconds, so a device sending every few seconds costs one insert, not three queries.'],
  ['--auth identity', 'People sign in with email and password. Devices are not people: they send with a key of their own, a scheme written for this app.'],
  ['--email smtp', 'Alert and all-clear emails to the addresses on each rule, and the code a new team member sets a password with.'],
  ['--agents claude', 'Guidance for AI coding agents, kept up to date by Ekin.'],
];

export function EkinBar() {
  const [hidden, setHidden] = useState(() => sessionStorage.getItem('sensors.bar') === 'hidden');
  const [panel, setPanel] = useState<'about' | 'inbox' | 'devices' | null>(null);
  const [count, setCount] = useState(0);
  const session = demoSession();

  useEffect(() => {
    if (!session) return;
    let live = true;
    const poll = () => api<DemoEmail[]>('/v1/demo/inbox').then((mail) => live && setCount(mail.length), () => {});
    poll();
    const timer = window.setInterval(poll, 4000);
    return () => { live = false; window.clearInterval(timer); };
  }, [session]);

  const hide = (value: boolean) => {
    setHidden(value);
    sessionStorage.setItem('sensors.bar', value ? 'hidden' : 'shown');
  };

  if (!session) return null;

  return (
    <>
      {hidden ? (
        <button type="button" className="ekin-pill" onClick={() => hide(false)} aria-label="Show the Ekin example bar">
          <img src="/ekin-mark.svg" alt="" width="18" height="18" /> Ekin example
        </button>
      ) : (
        <div className="ekin-bar" role="region" aria-label="About this example">
          <div className="ekin-bar-inner">
            <img src="/ekin-mark.svg" alt="" width="22" height="22" />
            <p className="ekin-bar-text">
              <strong>Example app made with Ekin.</strong>{' '}
              <span className="ekin-bar-sub">Your own copy of the sample site, with devices simulated by this page: change anything, close the tab and it starts fresh.</span>
            </p>
            <div className="ekin-bar-actions">
              <button type="button" className="ekin-btn" onClick={() => setPanel('devices')}>
                <Sliders /> <span>Devices</span>
              </button>
              <button type="button" className="ekin-btn" onClick={() => setPanel('inbox')}>
                <Inbox /> <span>Emails</span>{count > 0 && <span className="ekin-count">{count}</span>}
              </button>
              <button type="button" className="ekin-btn strong" onClick={() => setPanel('about')}>
                <Info /> <span>How it's built</span>
              </button>
              <button type="button" className="ekin-btn icon" onClick={() => hide(true)} aria-label="Hide this bar">×</button>
            </div>
          </div>
        </div>
      )}
      {panel === 'about' && <About onClose={() => setPanel(null)} />}
      {panel === 'inbox' && <InboxPanel onClose={() => setPanel(null)} />}
      {panel === 'devices' && <DevicesPanel onClose={() => setPanel(null)} />}
    </>
  );
}

function About({ onClose }: { onClose: () => void }) {
  const toast = useToast();
  return (
    <Dialog title="How this app is built" onClose={onClose} drawer>
      <div className="stack ekin-about" style={{ '--gap': '22px' } as React.CSSProperties}>
        <p>
          Monitoring for a site full of sensors: cold rooms, a freezer, a server room, a meter. Devices send readings every few seconds,
          people watch them live, and rules raise alerts. It was generated with <strong>Ekin 1.5.0</strong>, then devices, ingestion, summaries,
          alerts and this web page were written on top.
        </p>

        <section className="stack">
          <h3>The command</h3>
          <div className="ekin-code">
            <code>{COMMAND}</code>
            <button type="button" className="btn ghost icon-btn" aria-label="Copy the command" onClick={() => navigator.clipboard.writeText(COMMAND).then(() => toast('Command copied'))}>
              <Copy />
            </button>
          </div>
        </section>

        <section className="stack">
          <h3>Why these options</h3>
          <dl className="ekin-options">
            {OPTIONS.map(([option, why]) => (
              <div key={option}>
                <dt><code>{option}</code></dt>
                <dd>{why}</dd>
              </div>
            ))}
          </dl>
        </section>

        <section className="stack">
          <h3>Try it yourself</h3>
          <div className="stack" style={{ '--gap': '8px' } as React.CSSProperties}>
            <a className="btn primary" href={CONFIGURATOR} target="_blank" rel="noopener noreferrer">Open this setup in the configurator <External /></a>
            <a className="btn" href={REPO} target="_blank" rel="noopener noreferrer">Source code <External /></a>
            <a className="btn" href={`${REPO}/blob/main/docs/findings.md`} target="_blank" rel="noopener noreferrer">What fit, and what didn't <External /></a>
          </div>
        </section>

        <section className="stack small muted">
          <h3>Demo only</h3>
          <p>Each tab gets a private copy of the sample data with a fresh day of readings, deleted after {demoSession()?.idleMinutes ?? 45} idle minutes. The six devices are simulated by this page while it is open. Emails are caught and shown here instead of being sent. None of this is part of the app itself.</p>
          <button type="button" className="btn small" onClick={() => { sessionStorage.clear(); location.assign('/'); }}>
            <Refresh /> Start again with fresh data
          </button>
        </section>
      </div>
    </Dialog>
  );
}

function InboxPanel({ onClose }: { onClose: () => void }) {
  const [mail, setMail] = useState<DemoEmail[] | null>(null);
  const [open, setOpen] = useState<DemoEmail | null>(null);

  useEffect(() => {
    api<DemoEmail[]>('/v1/demo/inbox').then(setMail, () => setMail([]));
  }, []);

  return (
    <Dialog title={open ? open.subject : 'Emails sent'} onClose={onClose} drawer>
      {open ? (
        <div className="stack">
          <button type="button" className="btn small ghost" style={{ alignSelf: 'flex-start' }} onClick={() => setOpen(null)}>← All emails</button>
          <p className="small muted">To {open.to} · {new Date(open.sentAt).toLocaleString('en-GB')}</p>
          <div className="ekin-mail">{open.textBody.replace(/https?:\/\/\S+/g, '').trim()}</div>
        </div>
      ) : mail === null ? (
        <div className="stack">{[0, 1, 2].map((i) => <div key={i} className="skeleton" style={{ height: 58 }} />)}</div>
      ) : mail.length === 0 ? (
        <div className="empty">
          <strong>No emails yet</strong>
          Alert emails show up here. Under Devices, push Cold room 1 out of range and wait two minutes.
        </div>
      ) : (
        <ul className="ekin-inbox">
          {mail.map((message) => (
            <li key={message.id}>
              <button type="button" onClick={() => setOpen(message)}>
                <span className="row spread"><strong>{message.to}</strong><span className="faint small">{new Date(message.sentAt).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })}</span></span>
                <span className="small">{message.subject}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </Dialog>
  );
}

const MODES: [Mode, string][] = [['normal', 'Normal'], ['spike', 'Out of range'], ['silent', 'Silent']];

/** The simulated devices: push one out of range to trip its rule, or silence it to trip "no data". */
function DevicesPanel({ onClose }: { onClose: () => void }) {
  const states = useSyncExternalStore(Simulator.subscribe, () => Simulator.states().map((s) => `${s.mode}:${s.sent}:${s.problem}`).join('|'));
  void states;
  return (
    <Dialog title="Simulated devices" onClose={onClose} drawer>
      <div className="stack" style={{ '--gap': '16px' } as React.CSSProperties}>
        <p className="small muted">
          This page plays six devices. Every {Simulator.intervalSeconds} seconds each sends its readings to <code>POST /v1/ingest</code> with
          its own device key, as real hardware would. Change how one behaves and watch the dashboard, its alert rules and the emails follow.
        </p>
        <ul className="ekin-devices">
          {Simulator.states().map((state) => (
            <li key={state.device.id}>
              <div className="row spread">
                <strong>{state.device.name}</strong>
                <span className="faint small">{state.problem === 'key' ? 'key changed: stopped' : state.problem === 'retired' ? 'retired' : state.problem ? 'failing' : `${state.sent} batches`}</span>
              </div>
              <div className="faint small">{state.device.profiles.map((p) => p.metric).join(', ')}</div>
              <div className="ekin-modes" role="group" aria-label={`How ${state.device.name} behaves`}>
                {MODES.map(([mode, label]) => (
                  <button key={mode} type="button" aria-pressed={state.mode === mode} onClick={() => Simulator.setMode(state.device.id, mode)}>{label}</button>
                ))}
              </div>
            </li>
          ))}
        </ul>
        <p className="faint small">The freezer starts silent, so its no-data alert is open when you arrive.</p>
      </div>
    </Dialog>
  );
}
