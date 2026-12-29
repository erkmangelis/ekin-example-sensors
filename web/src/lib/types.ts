// The API's answers, as the page uses them. Names follow the C# contracts.

export interface LatestValue { metric: string; time: string; value: number }
export interface Metric { name: string; unit: string; minimum: number; maximum: number; latest: LatestValue | null }
export interface Device {
  id: string; name: string; site: string; kind: string;
  lastSeenAt: string | null; online: boolean; retiredAt: string | null; keyHint: string | null;
  openAlerts: number; metrics: Metric[];
}
export interface DeviceKey { key: string; device: Device }

export type AlertKind = 'Above' | 'Below' | 'NoData';
export interface Rule { id: string; deviceId: string; kind: AlertKind; metric: string | null; threshold: number | null; forSeconds: number; recipients: string[]; enabled: boolean }
export interface Alert {
  id: string; ruleId: string | null; deviceId: string; deviceName: string; site: string;
  kind: AlertKind; metric: string | null; unit: string | null; threshold: number | null; forSeconds: number;
  openedAt: string; openingValue: number | null; closedAt: string | null; acknowledgedAt: string | null; acknowledgedBy: string | null;
}

export interface SeriesPoint { time: string; average: number; minimum: number; maximum: number; count: number }
export interface Series { deviceId: string; metric: string; from: string; to: string; source: 'Raw' | 'Minute' | 'Hour'; stepSeconds: number; points: SeriesPoint[] }

export interface Me { id: string; email: string | null; roles: string[]; permissions: string[] }

export interface SampleAccount { email: string; role: string; description: string }
export interface MetricProfile { metric: string; base: number; amplitude: number; periodMinutes: number; noise: number }
export interface DemoDevice { id: string; name: string; key: string; silent: boolean; profiles: MetricProfile[] }
export interface DemoEmail { id: string; sentAt: string; to: string; subject: string; textBody: string }
