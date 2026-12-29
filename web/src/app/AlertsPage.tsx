import { useEffect, useState } from 'react';
import { api, ApiError } from '../lib/api';
import { ago, dateTime, describeRule, formatValue } from '../lib/format';
import { linkHandler } from '../lib/router';
import type { Alert } from '../lib/types';
import { Bell, Check } from '../ui/Icons';
import { useToast } from '../ui/Toast';
import { useLive, useLiveEvents } from './Shell';

/** Open alerts first, to acknowledge; then the history. */
export function AlertsPage() {
  const { can } = useLive();
  const toast = useToast();
  const [open, setOpen] = useState<Alert[] | null>(null);
  const [history, setHistory] = useState<Alert[]>([]);

  const load = () => {
    void api<Alert[]>('/v1/alerts?open=true&limit=200').then(setOpen, () => setOpen([]));
    void api<Alert[]>('/v1/alerts?open=false&limit=50').then((all) => setHistory(all.filter((a) => a.closedAt)), () => {});
  };
  useEffect(load, []);
  useLiveEvents((event) => { if (event.type !== 'readings.received') load(); });

  const acknowledge = async (alert: Alert) => {
    try {
      await api(`/v1/alerts/${alert.id}/acknowledge`, { method: 'POST' });
      load();
    } catch (e) {
      toast((e as ApiError).message);
    }
  };

  return (
    <>
      <div className="page-head"><h1>Alerts</h1></div>
      <section className="card">
        <h2 style={{ fontSize: '1rem', padding: '16px 16px 6px' }}>Open now</h2>
        {open === null ? <div className="skeleton" style={{ height: 80, margin: 16 }} /> : open.length === 0 ? (
          <div className="empty"><strong>All quiet</strong>No device is outside its rules.</div>
        ) : (
          <ul className="list">
            {open.map((alert) => (
              <li key={alert.id} className="alert-row">
                <span className="alert-icon"><Bell /></span>
                <div>
                  <a href={`/devices/${alert.deviceId}`} onClick={linkHandler(`/devices/${alert.deviceId}`)}><strong>{alert.deviceName}</strong></a>
                  <span className="muted"> · {alert.site}</span>
                  <div className="small">{describeRule(alert, alert.unit ?? '')}{alert.openingValue !== null && <> · was {formatValue(alert.openingValue)} {alert.unit}</>}</div>
                  <div className="faint small">Since {dateTime(alert.openedAt)} ({ago(alert.openedAt)}){alert.acknowledgedAt && <> · acknowledged by {alert.acknowledgedBy ?? 'someone'} {ago(alert.acknowledgedAt)}</>}</div>
                </div>
                {alert.acknowledgedAt ? <span className="badge ok"><Check /> Seen</span> : can('alerts.acknowledge') && (
                  <button type="button" className="btn small" onClick={() => void acknowledge(alert)}>Acknowledge</button>
                )}
              </li>
            ))}
          </ul>
        )}
      </section>
      <section className="card">
        <h2 style={{ fontSize: '1rem', padding: '16px 16px 6px' }}>Closed</h2>
        {history.length === 0 ? <p className="muted small" style={{ padding: '6px 16px 16px' }}>None yet.</p> : (
          <div style={{ overflowX: 'auto' }}>
            <table className="plain">
              <thead><tr><th>Device</th><th>Rule</th><th>Opened</th><th>Closed</th><th>Acknowledged by</th></tr></thead>
              <tbody>
                {history.map((alert) => (
                  <tr key={alert.id}>
                    <td>{alert.deviceName}</td>
                    <td>{describeRule(alert, alert.unit ?? '')}</td>
                    <td className="tabular">{dateTime(alert.openedAt)}</td>
                    <td className="tabular">{alert.closedAt && dateTime(alert.closedAt)}</td>
                    <td className="muted">{alert.acknowledgedBy ?? '–'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </>
  );
}
