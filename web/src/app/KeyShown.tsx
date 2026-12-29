import { demoSession } from '../lib/api';
import { Dialog } from '../ui/Dialog';
import { Copy } from '../ui/Icons';
import { useToast } from '../ui/Toast';

/** A device key, shown the one time the API returns it, with a ready-made request to try it. */
export function KeyShown({ title, deviceKey, onClose }: { title: string; deviceKey: string; onClose: () => void }) {
  const toast = useToast();
  const demo = demoSession();
  const curl = [
    `curl -X POST ${location.origin}/v1/ingest \\`,
    `  -H "X-Device-Key: ${deviceKey}" \\`,
    ...(demo ? [`  -H "X-Demo-Session: ${demo.id}" \\`] : []),
    `  -H "Content-Type: application/json" \\`,
    `  -d '{"readings":[{"metric":"temperature","time":"'$(date -u +%FT%TZ)'","value":4.2}]}'`,
  ].join('\n');
  const copy = (text: string, what: string) => navigator.clipboard.writeText(text).then(() => toast(`${what} copied`));
  return (
    <Dialog title={title} onClose={onClose} footer={<button type="button" className="btn primary" onClick={onClose}>Done</button>}>
      <div className="stack">
        <p>This is the device's key. Put it in the device's configuration now: it is stored hashed and cannot be shown again.</p>
        <div className="row"><div className="key-box grow">{deviceKey}</div><button type="button" className="btn icon-btn" aria-label="Copy the key" onClick={() => void copy(deviceKey, 'Key')}><Copy /></button></div>
        <p className="small muted">Send a reading with it from a terminal:</p>
        <div className="row" style={{ alignItems: 'flex-start' }}><pre className="key-box grow" style={{ margin: 0, whiteSpace: 'pre-wrap' }}>{curl}</pre><button type="button" className="btn icon-btn" aria-label="Copy the command" onClick={() => void copy(curl, 'Command')}><Copy /></button></div>
      </div>
    </Dialog>
  );
}
