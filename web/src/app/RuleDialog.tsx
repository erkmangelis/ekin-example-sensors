import { useState } from 'react';
import { api, ApiError } from '../lib/api';
import type { AlertKind, Device, Rule } from '../lib/types';
import { Dialog } from '../ui/Dialog';

/** Adds or changes one alert rule. Deleting it keeps its past alerts. */
export function RuleDialog({ device, rule, onClose, onSaved }: { device: Device; rule: Rule | null; onClose: () => void; onSaved: () => void }) {
  const [kind, setKind] = useState<AlertKind>(rule?.kind ?? 'Above');
  const [metric, setMetric] = useState(rule?.metric ?? device.metrics[0]?.name ?? '');
  const [threshold, setThreshold] = useState(String(rule?.threshold ?? device.metrics[0]?.maximum ?? ''));
  const [minutes, setMinutes] = useState(String((rule?.forSeconds ?? 120) / 60));
  const [recipients, setRecipients] = useState((rule?.recipients ?? []).join(', '));
  const [enabled, setEnabled] = useState(rule?.enabled ?? true);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [idempotencyKey] = useState(() => crypto.randomUUID());

  const body = () => ({
    kind,
    metric: kind === 'NoData' ? null : metric,
    threshold: kind === 'NoData' ? null : Number(threshold),
    forSeconds: Math.round(Number(minutes) * 60),
    recipients: recipients.split(/[,\s]+/).map((r) => r.trim()).filter(Boolean),
    enabled,
  });

  const run = async (work: () => Promise<unknown>) => {
    setBusy(true);
    setError(null);
    try {
      await work();
      onSaved();
    } catch (e) {
      setError((e as ApiError).message);
      setBusy(false);
    }
  };

  const save = () => run(() => rule
    ? api(`/v1/alert-rules/${rule.id}`, { method: 'PUT', json: body() })
    : api(`/v1/devices/${device.id}/rules`, { method: 'POST', headers: { 'Idempotency-Key': idempotencyKey }, json: body() }));
  const remove = () => rule && window.confirm('Delete this rule? Its past alerts stay.') && run(() => api(`/v1/alert-rules/${rule.id}`, { method: 'DELETE' }));

  return (
    <Dialog title={rule ? 'Change the rule' : `New rule for ${device.name}`} onClose={onClose} footer={<>
      {rule && <button type="button" className="btn danger" style={{ marginRight: 'auto' }} disabled={busy} onClick={() => void remove()}>Delete</button>}
      <button type="button" className="btn" onClick={onClose}>Cancel</button>
      <button type="button" className="btn primary" disabled={busy} onClick={() => void save()}>Save</button>
    </>}>
      <div className="stack">
        <label className="field"><span>Alert when</span>
          <select className="select" value={kind} onChange={(e) => setKind(e.target.value as AlertKind)}>
            <option value="Above">a value goes above a threshold</option>
            <option value="Below">a value goes below a threshold</option>
            <option value="NoData">the device sends nothing</option>
          </select>
        </label>
        {kind !== 'NoData' && (
          <div className="grid-2">
            <label className="field"><span>Metric</span>
              <select className="select" value={metric} onChange={(e) => setMetric(e.target.value)}>
                {device.metrics.map((m) => <option key={m.name} value={m.name}>{m.name} ({m.unit})</option>)}
              </select>
            </label>
            <label className="field"><span>Threshold</span><input className="input" type="number" step="any" value={threshold} onChange={(e) => setThreshold(e.target.value)} /></label>
          </div>
        )}
        <label className="field"><span>For at least (minutes) <span className="hint">{kind === 'NoData' ? 'at least 1' : '0 alerts on the first reading past the threshold'}</span></span>
          <input className="input" type="number" min="0" step="0.5" value={minutes} onChange={(e) => setMinutes(e.target.value)} />
        </label>
        <label className="field"><span>Email <span className="hint">addresses, separated by commas; empty for none</span></span>
          <input className="input" value={recipients} onChange={(e) => setRecipients(e.target.value)} placeholder="ops@example.com" />
        </label>
        <label className="check"><input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} /> On</label>
        {error && <div className="notice error" role="alert">{error}</div>}
      </div>
    </Dialog>
  );
}
