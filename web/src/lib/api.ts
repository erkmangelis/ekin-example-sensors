// Every call to the API goes through here: the demo session header, the signed-in person's token,
// and problem responses turned into errors.

import type { Alert, DemoDevice, LatestValue, SampleAccount } from './types';

const DEMO_KEY = 'sensors.demo';
const TOKEN_KEY = 'sensors.token';

export interface DemoSession { id: string; accounts: SampleAccount[]; password: string; idleMinutes: number; devices: DemoDevice[] }

export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly code?: string, readonly errors?: Record<string, string[]>) {
    super(message);
  }
}

let demo: DemoSession | null = read<DemoSession>(DEMO_KEY);
let onExpired: (() => void) | null = null;
let onSignedOut: (() => void) | null = null;

function read<T>(key: string): T | null {
  try {
    const raw = sessionStorage.getItem(key);
    return raw ? (JSON.parse(raw) as T) : null;
  } catch {
    return null;
  }
}

/** The demo copy this tab uses. sessionStorage is per tab, so a new tab gets a new copy. */
export const demoSession = () => demo;

/** Asks for a private copy of the demo once per tab; false when the server is not a demo (404). */
export async function startDemo(force = false): Promise<boolean> {
  if (demo && !force) return true;
  const response = await fetch('/v1/demo/sessions', { method: 'POST' });
  if (response.status === 404) return false;
  if (!response.ok) throw await toError(response);
  demo = (await response.json()) as DemoSession;
  sessionStorage.setItem(DEMO_KEY, JSON.stringify(demo));
  sessionStorage.removeItem(TOKEN_KEY);
  return true;
}

export const onDemoExpired = (handler: () => void) => { onExpired = handler; };
export const onSignOut = (handler: () => void) => { onSignedOut = handler; };

export const token = () => sessionStorage.getItem(TOKEN_KEY);
export function setToken(value: string | null) {
  if (value) sessionStorage.setItem(TOKEN_KEY, value);
  else sessionStorage.removeItem(TOKEN_KEY);
}

async function toError(response: Response): Promise<ApiError> {
  let body: { title?: string; detail?: string; code?: string; errors?: Record<string, string[]> } = {};
  try {
    body = await response.json();
  } catch {
    // Not JSON: keep the status text.
  }
  const fromErrors = body.errors ? Object.values(body.errors).flat()[0] : undefined;
  const message = fromErrors ?? body.detail ?? body.title ?? (response.statusText || 'Something went wrong.');
  return new ApiError(message, response.status, body.code, body.errors);
}

async function send(path: string, init: RequestInit & { json?: unknown; deviceKey?: string } = {}): Promise<Response> {
  const headers = new Headers(init.headers);
  if (demo) headers.set('X-Demo-Session', demo.id);
  const bearer = token();
  if (init.deviceKey) headers.set('X-Device-Key', init.deviceKey);
  else if (bearer) headers.set('Authorization', `Bearer ${bearer}`);
  let body = init.body;
  if (init.json !== undefined) {
    headers.set('Content-Type', 'application/json');
    body = JSON.stringify(init.json);
  }
  let response: Response;
  try {
    response = await fetch(path, { ...init, headers, body });
  } catch {
    throw new ApiError('Could not reach the server. Check your connection and try again.', 0);
  }
  if (response.status === 410 && demo) onExpired?.();
  if (response.status === 401 && bearer && !init.deviceKey) {
    setToken(null);
    onSignedOut?.();
  }
  if (!response.ok) throw await toError(response);
  return response;
}

export async function api<T>(path: string, init: RequestInit & { json?: unknown; deviceKey?: string } = {}): Promise<T> {
  const response = await send(path, init);
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}

/** Downloads a file the API serves (it needs the same headers, so a plain link would not do). */
export async function download(path: string, fileName: string) {
  const response = await send(path);
  const url = URL.createObjectURL(await response.blob());
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export type LiveEvent =
  | { type: 'readings.received'; data: { deviceId: string; values: LatestValue[] } }
  | { type: 'alert.opened' | 'alert.closed' | 'alert.acknowledged'; data: Alert };

/**
 * The live event stream for the dashboard. EventSource cannot send headers, so the token and demo go
 * in the query. Reports whether it is connected, so the page can say "live".
 */
export function liveEvents(onEvent: (event: LiveEvent) => void, onState: (connected: boolean) => void): () => void {
  const bearer = token();
  if (!bearer) return () => {};
  const query = new URLSearchParams({ access_token: bearer });
  if (demo) query.set('demo', demo.id);
  const source = new EventSource(`/v1/realtime/events?${query}`);
  const types = ['readings.received', 'alert.opened', 'alert.closed', 'alert.acknowledged'];
  const listener = (event: MessageEvent<string>) => {
    try {
      onEvent({ type: event.type, data: JSON.parse(event.data).data } as LiveEvent);
    } catch {
      // Ignore a frame that is not ours.
    }
  };
  types.forEach((type) => source.addEventListener(type, listener as EventListener));
  source.onopen = () => onState(true);
  source.onerror = () => onState(false);
  return () => source.close();
}
