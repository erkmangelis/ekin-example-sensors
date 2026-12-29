import { useEffect, useState } from 'react';
import { api } from '../lib/api';
import { ago, formatValue } from '../lib/format';
import { linkHandler } from '../lib/router';
import type { Device } from '../lib/types';
import { Plus } from '../ui/Icons';
import { AddDevice } from './AddDevice';
import { useLive, useLiveEvents } from './Shell';

/** Every device by site, with its latest values. The values move as readings arrive. */
export function Dashboard() {
  const { can, connected } = useLive();
  const [devices, setDevices] = useState<Device[] | null>(null);
  const [flash, setFlash] = useState<Record<string, number>>({});
  const [adding, setAdding] = useState(false);
  const [, tick] = useState(0);

  const load = () => api<Device[]>('/v1/devices').then(setDevices, () => setDevices([]));
  useEffect(() => { void load(); }, []);
  // "12 s ago" and online/offline move on without a reload.
  useEffect(() => { const timer = window.setInterval(() => tick((n) => n + 1), 5000); return () => window.clearInterval(timer); }, []);

  useLiveEvents((event) => {
    if (event.type === 'readings.received') {
      const { deviceId, values } = event.data;
      setDevices((current) => current?.map((device) => device.id !== deviceId ? device : {
        ...device,
        online: true,
        lastSeenAt: new Date().toISOString(),
        metrics: device.metrics.map((metric) => {
          const latest = values.find((value) => value.metric === metric.name);
          return latest ? { ...metric, latest } : metric;
        }),
      }) ?? null);
      setFlash((current) => ({ ...current, [deviceId]: Date.now() }));
    } else {
      void load();
    }
  });

  const sites = [...new Set((devices ?? []).map((device) => device.site))];
  return (
    <>
      <div className="page-head">
        <div className="stack" style={{ '--gap': '4px' } as React.CSSProperties}>
          <h1>Devices</h1>
          <span className={connected ? 'live' : 'live off'}><span className="dot" />{connected ? 'Live: values update as readings arrive' : 'Connecting…'}</span>
        </div>
        {can('devices.manage') && <button type="button" className="btn primary" onClick={() => setAdding(true)}><Plus /> Add device</button>}
      </div>
      {devices === null ? (
        <div className="devices">{[0, 1, 2, 3].map((i) => <div key={i} className="skeleton" style={{ height: 150 }} />)}</div>
      ) : devices.length === 0 ? (
        <div className="card empty"><strong>No devices yet</strong>Add one, put its key in its configuration, and its readings show up here.</div>
      ) : sites.map((site) => (
        <section key={site} className="site">
          <h2>{site}</h2>
          <div className="devices">
            {devices.filter((device) => device.site === site).map((device) => (
              <DeviceCard key={device.id} device={device} flashed={flash[device.id]} />
            ))}
          </div>
        </section>
      ))}
      {adding && <AddDevice onClose={() => setAdding(false)} onAdded={() => void load()} />}
    </>
  );
}

function DeviceCard({ device, flashed }: { device: Device; flashed: number | undefined }) {
  const to = `/devices/${device.id}`;
  // Online means a batch in the last two minutes; the server says so on load, the clock after that.
  const online = device.lastSeenAt !== null && Date.now() - new Date(device.lastSeenAt).getTime() < 120_000;
  return (
    <a href={to} onClick={linkHandler(to)} className={`card device${device.openAlerts > 0 ? ' alerting' : ''}`}>
      <div className="device-head">
        <span className="dot" style={{ background: online ? 'var(--ok)' : 'var(--faint)' }} title={online ? 'Online' : 'Offline'} />
        <h3>{device.name}</h3>
        {device.openAlerts > 0 && <span className="badge danger">{device.openAlerts} alert{device.openAlerts > 1 ? 's' : ''}</span>}
      </div>
      <div className="metrics">
        {device.metrics.map((metric) => {
          const value = metric.latest?.value;
          const out = value !== undefined && (value < metric.minimum || value > metric.maximum);
          return (
            <div key={metric.name} className="metric">
              <div className="label">{metric.name}</div>
              <div key={flashed} className={`value${out ? ' out' : ''}${flashed ? ' flash' : ''}`}>
                {value === undefined ? '–' : formatValue(value)}<small>{metric.unit}</small>
              </div>
            </div>
          );
        })}
      </div>
      <div className="state">{device.kind} · last reading {ago(device.lastSeenAt)}</div>
    </a>
  );
}
