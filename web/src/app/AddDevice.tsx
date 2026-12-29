import { useState } from 'react';
import { api, ApiError } from '../lib/api';
import type { DeviceKey } from '../lib/types';
import { Dialog } from '../ui/Dialog';
import { Plus, Trash } from '../ui/Icons';
import { KeyShown } from './KeyShown';

interface MetricDraft { name: string; unit: string; minimum: string; maximum: string }

/** Adds a device and shows its key, once. */
export function AddDevice({ onClose, onAdded }: { onClose: () => void; onAdded: () => void }) {
  const [name, setName] = useState('');
  const [site, setSite] = useState('');
  const [kind, setKind] = useState('');
  const [metrics, setMetrics] = useState<MetricDraft[]>([{ name: 'temperature', unit: '°C', minimum: '0', maximum: '8' }]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [created, setCreated] = useState<DeviceKey | null>(null);
  // One key per form, so a double click or a retry after a lost answer adds one device.
  const [idempotencyKey] = useState(() => crypto.randomUUID());

  if (created) return <KeyShown title={`${created.device.name} is added`} deviceKey={created.key} onClose={onClose} />;

  const save = async () => {
    setBusy(true);
    setError(null);
    try {
      const result = await api<DeviceKey>('/v1/devices', {
        method: 'POST',
        headers: { 'Idempotency-Key': idempotencyKey },
        json: { name, site, kind, metrics: metrics.map((m) => ({ name: m.name.trim(), unit: m.unit.trim(), minimum: Number(m.minimum), maximum: Number(m.maximum) })) },
      });
      setCreated(result);
      onAdded();
    } catch (e) {
      setError((e as ApiError).message);
    } finally {
      setBusy(false);
    }
  };

  const update = (index: number, change: Partial<MetricDraft>) => setMetrics((current) => current.map((m, i) => (i === index ? { ...m, ...change } : m)));

  return (
    <Dialog title="Add a device" onClose={onClose} footer={<>
      <button type="button" className="btn" onClick={onClose}>Cancel</button>
      <button type="button" className="btn primary" disabled={busy || !name || !site || !kind || metrics.length === 0} onClick={() => void save()}>Add device</button>
    </>}>
      <div className="stack">
        <label className="field"><span>Name</span><input className="input" value={name} onChange={(e) => setName(e.target.value)} placeholder="Cold room 3" /></label>
        <div className="grid-2">
          <label className="field"><span>Site</span><input className="input" value={site} onChange={(e) => setSite(e.target.value)} placeholder="Warehouse" /></label>
          <label className="field"><span>Kind</span><input className="input" value={kind} onChange={(e) => setKind(e.target.value)} placeholder="Cold room probe" /></label>
        </div>
        <fieldset className="stack" style={{ border: 0, padding: 0, margin: 0 }}>
          <legend className="small" style={{ fontWeight: 600, marginBottom: 6 }}>What it measures <span className="hint muted">(name, unit, normal range)</span></legend>
          {metrics.map((metric, index) => (
            <div key={index} className="row" style={{ '--gap': '6px' } as React.CSSProperties}>
              <input className="input grow" aria-label="Metric name" value={metric.name} onChange={(e) => update(index, { name: e.target.value })} />
              <input className="input" style={{ width: 64 }} aria-label="Unit" value={metric.unit} onChange={(e) => update(index, { unit: e.target.value })} />
              <input className="input" style={{ width: 70 }} aria-label="Minimum" type="number" value={metric.minimum} onChange={(e) => update(index, { minimum: e.target.value })} />
              <input className="input" style={{ width: 70 }} aria-label="Maximum" type="number" value={metric.maximum} onChange={(e) => update(index, { maximum: e.target.value })} />
              <button type="button" className="btn ghost icon-btn" aria-label="Remove metric" onClick={() => setMetrics((current) => current.filter((_, i) => i !== index))}><Trash /></button>
            </div>
          ))}
          <button type="button" className="btn small ghost" style={{ alignSelf: 'flex-start' }} onClick={() => setMetrics((current) => [...current, { name: '', unit: '', minimum: '0', maximum: '100' }])}><Plus /> Add a metric</button>
        </fieldset>
        {error && <div className="notice error" role="alert">{error}</div>}
      </div>
    </Dialog>
  );
}
