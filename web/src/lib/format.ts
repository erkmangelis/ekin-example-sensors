// Numbers and times as the dashboard shows them. Times are in the viewer's own zone: a control room
// watches its own clock.

const number = new Intl.NumberFormat('en-GB', { maximumFractionDigits: 1 });
export const formatValue = (value: number) => number.format(value);

export function ago(iso: string | null, now = Date.now()): string {
  if (!iso) return 'never';
  const seconds = Math.max(0, Math.round((now - new Date(iso).getTime()) / 1000));
  if (seconds < 10) return 'just now';
  if (seconds < 60) return `${seconds} s ago`;
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.round(minutes / 60);
  if (hours < 48) return `${hours} h ago`;
  return `${Math.round(hours / 24)} days ago`;
}

export const clock = (iso: string) => new Date(iso).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' });
export const dateTime = (iso: string) => new Date(iso).toLocaleString('en-GB', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });

export function duration(seconds: number): string {
  if (seconds === 0) return 'at once';
  if (seconds < 120) return `for ${seconds} s`;
  if (seconds < 7200) return `for ${Math.round(seconds / 60)} min`;
  return `for ${Math.round(seconds / 3600)} h`;
}

/** What a rule watches, in words: "temperature above 6 °C for 2 min". */
export function describeRule(rule: { kind: string; metric: string | null; threshold: number | null; forSeconds: number }, unit = ''): string {
  if (rule.kind === 'NoData') return `no data ${duration(rule.forSeconds)}`;
  return `${rule.metric} ${rule.kind === 'Above' ? 'above' : 'below'} ${formatValue(rule.threshold ?? 0)}${unit ? ` ${unit}` : ''} ${duration(rule.forSeconds)}`;
}
