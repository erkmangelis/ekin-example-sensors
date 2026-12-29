import { useCallback, useEffect, useState } from 'react';
import { api, ApiError, download } from '../lib/api';
import { ago, dateTime, describeRule } from '../lib/format';
import { linkHandler } from '../lib/router';
import type { Alert, Device, DeviceKey, Rule, Series } from '../lib/types';
import { Download, Key, Plus } from '../ui/Icons';
import { useToast } from '../ui/Toast';
import { Chart } from './Chart';
import { KeyShown } from './KeyShown';
import { RuleDialog } from './RuleDialog';
import { useLive, useLiveEvents } from './Shell';

const RANGES: [string, number][] = [['1 h', 1], ['6 h', 6], ['24 h', 24], ['7 days', 168], ['30 days', 720]];

export function DevicePage({ id }: { id: string }) {
  const { can } = useLive();
  const toast = useToast();
  const [device, setDevice] = useState<Device | null>(null);
  const [missing, setMissing] = useState(false);
  const [metric, setMetric] = useState<string | null>(null);
  const [hours, setHours] = useState(6);
  const [series, setSeries] = useState<Series | null>(null);
  const [rules, setRules] = useState<Rule[]>([]);
  const [alerts, setAlerts] = useState<Alert[]>([]);
  const [editing, setEditing] = useState<Rule | 'new' | null>(null);
  const [newKey, setNewKey] = useState<string | null>(null);

  const loadDevice = useCallback(() => api<Device>(`/v1/devices/${id}`).then((d) => { setDevice(d); setMetric((m) => m ?? d.metrics[0]?.name ?? null); }, (e: ApiError) => e.status === 404 && setMissing(true)), [id]);
  const loadRules = useCallback(() => api<Rule[]>(`/v1/devices/${id}/rules`).then(setRules, () => {}), [id]);
  const loadAlerts = useCallback(() => api<Alert[]>(`/v1/alerts?open=false&deviceId=${id}&limit=8`).then(setAlerts, () => {}), [id]);
  const loadSeries = useCallback(() => {
    if (!metric) return;
    const to = new Date();
    const from = new Date(to.getTime() - hours * 3_600_000);
    const query = new URLSearchParams({ metric, from: from.toISOString(), to: to.toISOString() });
    void api<Series>(`/v1/devices/${id}/series?${query}`).then(setSeries, () => {});
  }, [id, metric, hours]);

  useEffect(() => { void loadDevice(); void loadRules(); void loadAlerts(); }, [loadDevice, loadRules, loadAlerts]);
  useEffect(() => { loadSeries(); }, [loadSeries]);
  // Short ranges move with the clock; a chart a minute old is fine for longer ones.
  useEffect(() => { const timer = window.setInterval(loadSeries, hours <= 6 ? 10_000 : 60_000); return () => window.clearInterval(timer); }, [loadSeries, hours]);

  useLiveEvents((event) => {
    if (event.data.deviceId !== id) return;
    if (event.type === 'readings.received') void loadDevice();
    else { void loadAlerts(); void loadDevice(); }
  });

  if (missing) return <div className="card empty"><strong>No such device</strong><a href="/" onClick={linkHandler('/')}>Back to devices</a></div>;
  if (!device) return <div className="skeleton" style={{ height: 340 }} />;

  const current = device.metrics.find((m) => m.name === metric);
  const thresholds = rules.filter((r) => r.enabled && r.metric === metric && r.threshold !== null).map((r) => r.threshold!);
  const manage = can('devices.manage');

  const rotate = async () => {
    if (!window.confirm('Give this device a new key? The old key stops working at once, so the device stops sending until it has the new one.')) return;
    const result = await api<DeviceKey>(`/v1/devices/${id}/key`, { method: 'POST' });
    setNewKey(result.key);
  };
  const retire = async () => {
    if (!window.confirm(`Retire ${device.name}? It stops taking readings and its alerts close. Its history stays.`)) return;
    await api(`/v1/devices/${id}/retire`, { method: 'POST' });
    toast(`${device.name} is retired`);
    void loadDevice();
  };
  const exportCsv = () => {
    const to = new Date();
    const from = new Date(to.getTime() - hours * 3_600_000);
    const query = new URLSearchParams({ metric: metric!, from: from.toISOString(), to: to.toISOString() });
    void download(`/v1/devices/${id}/export?${query}`, `${device.name}-${metric}.csv`).catch((e: Error) => toast(e.message));
  };

  return (
    <>
      <div className="page-head">
        <div className="stack" style={{ '--gap': '4px' } as React.CSSProperties}>
          <a href="/" onClick={linkHandler('/')} className="small">← Devices</a>
          <h1>{device.name}</h1>
          <span className="muted small">{device.site} · {device.kind} · last reading {ago(device.lastSeenAt)}{device.keyHint && <> · key {device.keyHint}</>}</span>
        </div>
        {device.retiredAt ? <span className="badge">Retired {dateTime(device.retiredAt)}</span> : manage && (
          <div className="row">
            <button type="button" className="btn small" onClick={() => void rotate()}><Key /> New key</button>
            <button type="button" className="btn small danger" onClick={() => void retire()}>Retire</button>
          </div>
        )}
      </div>

      <div className="two-col">
        <section className="card pad stack">
          <div className="row spread wrap">
            <div className="tabs" role="group" aria-label="Metric">
              {device.metrics.map((m) => <button key={m.name} type="button" aria-pressed={m.name === metric} onClick={() => setMetric(m.name)}>{m.name}</button>)}
            </div>
            <div className="tabs" role="group" aria-label="Range">
              {RANGES.map(([label, value]) => <button key={value} type="button" aria-pressed={value === hours} onClick={() => setHours(value)}>{label}</button>)}
            </div>
          </div>
          {series && current ? <Chart series={series} unit={current.unit} thresholds={thresholds} /> : <div className="skeleton" style={{ height: 260 }} />}
          <div className="chart-foot">
            {series && <span>{series.points.length} points, each {series.stepSeconds >= 3600 ? `${series.stepSeconds / 3600} h` : series.stepSeconds >= 60 ? `${series.stepSeconds / 60} min` : `${series.stepSeconds} s`}, from the {series.source === 'Raw' ? 'raw readings' : series.source === 'Minute' ? 'minute summaries' : 'hour summaries'}</span>}
            {current && <span>Normal range {current.minimum} to {current.maximum} {current.unit}</span>}
            <button type="button" className="link-btn small" onClick={exportCsv} style={{ marginLeft: 'auto', display: 'inline-flex', gap: 4, alignItems: 'center' }}><Download /> CSV</button>
          </div>
        </section>

        <div className="stack" style={{ '--gap': '20px' } as React.CSSProperties}>
          <section className="card">
            <div className="row spread" style={{ padding: '14px 16px 6px' }}>
              <h2 style={{ fontSize: '1rem' }}>Alert rules</h2>
              {manage && !device.retiredAt && <button type="button" className="btn small ghost" onClick={() => setEditing('new')}><Plus /> Add</button>}
            </div>
            {rules.length === 0 ? <p className="muted small" style={{ padding: '6px 16px 16px' }}>No rules: this device never raises an alert.</p> : (
              <ul className="list">
                {rules.map((rule) => (
                  <li key={rule.id}>
                    <div className="grow">
                      <div style={{ opacity: rule.enabled ? 1 : 0.55 }}>{describeRule(rule, device.metrics.find((m) => m.name === rule.metric)?.unit)}</div>
                      <div className="faint small">{rule.recipients.length ? `Emails ${rule.recipients.join(', ')}` : 'No emails'}{!rule.enabled && ' · off'}</div>
                    </div>
                    {manage && <button type="button" className="btn small ghost" onClick={() => setEditing(rule)}>Edit</button>}
                  </li>
                ))}
              </ul>
            )}
          </section>
          <section className="card">
            <h2 style={{ fontSize: '1rem', padding: '14px 16px 6px' }}>Recent alerts</h2>
            {alerts.length === 0 ? <p className="muted small" style={{ padding: '6px 16px 16px' }}>None.</p> : (
              <ul className="list">
                {alerts.map((alert) => (
                  <li key={alert.id}>
                    <div className="grow">
                      <div>{describeRule(alert, alert.unit ?? '')}</div>
                      <div className="faint small">{dateTime(alert.openedAt)}{alert.closedAt ? ` to ${dateTime(alert.closedAt)}` : ''}</div>
                    </div>
                    {alert.closedAt ? <span className="badge">Closed</span> : <span className="badge danger">Open</span>}
                  </li>
                ))}
              </ul>
            )}
          </section>
        </div>
      </div>

      {editing && <RuleDialog device={device} rule={editing === 'new' ? null : editing} onClose={() => setEditing(null)} onSaved={() => { setEditing(null); void loadRules(); void loadAlerts(); }} />}
      {newKey && <KeyShown title="New key" deviceKey={newKey} onClose={() => { setNewKey(null); void loadDevice(); }} />}
    </>
  );
}
