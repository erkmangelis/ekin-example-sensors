// The demo's devices. Real devices would run this loop themselves: every few seconds each one posts
// its readings to /v1/ingest with its own key (X-Device-Key), exactly as below. Nothing here is part
// of the app: it only stands in for hardware the visitor does not have.

import { api, ApiError, demoSession } from '../lib/api';
import type { DemoDevice, MetricProfile } from '../lib/types';

export type Mode = 'normal' | 'spike' | 'silent';
export interface DeviceState { device: DemoDevice; mode: Mode; sent: number; problem: string | null }

const INTERVAL_MS = 5000;
const listeners = new Set<() => void>();
let states: DeviceState[] = [];
let timer: number | null = null;

/** The same wave the server drew the sample history with (SampleData.Wave), plus noise. */
function valueOf(profile: MetricProfile, at: number, mode: Mode): number {
  const wave = profile.base + profile.amplitude * Math.sin((2 * Math.PI * (at / 60_000)) / profile.periodMinutes);
  const noise = profile.noise * (Math.random() * 2 - 1);
  // A door left open: well past any sensible rule, whatever the metric's scale.
  const spike = mode === 'spike' ? Math.max(4.5, profile.amplitude * 3) : 0;
  return Math.round((wave + noise + spike) * 100) / 100;
}

async function sendAll() {
  const at = Date.now();
  await Promise.all(states.map(async (state) => {
    if (state.mode === 'silent' || state.problem === 'key') return;
    const readings = state.device.profiles.map((profile) => ({ metric: profile.metric, time: new Date(at).toISOString(), value: valueOf(profile, at, state.mode) }));
    try {
      await api('/v1/ingest', { method: 'POST', deviceKey: state.device.key, json: { readings } });
      state.sent += 1;
      state.problem = null;
    } catch (e) {
      // A rotated key or a retired device stops the simulated one, as it would stop a real one.
      const error = e as ApiError;
      state.problem = error.status === 401 ? 'key' : error.status === 409 ? 'retired' : error.message;
    }
  }));
  listeners.forEach((listener) => listener());
}

export const Simulator = {
  start() {
    const demo = demoSession();
    if (!demo || timer !== null) return;
    states = demo.devices.map((device) => ({ device, mode: device.silent ? 'silent' : 'normal', sent: 0, problem: null }));
    void sendAll();
    timer = window.setInterval(() => void sendAll(), INTERVAL_MS);
  },
  states: () => states,
  setMode(id: string, mode: Mode) {
    const state = states.find((s) => s.device.id === id);
    if (state) state.mode = mode;
    listeners.forEach((listener) => listener());
  },
  subscribe(listener: () => void) {
    listeners.add(listener);
    return () => { listeners.delete(listener); };
  },
  intervalSeconds: INTERVAL_MS / 1000,
};
