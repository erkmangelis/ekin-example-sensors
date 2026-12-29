// k6 load test for the sensors API: https://grafana.com/docs/k6/latest/
//   k6 run loadtest/ingest.js
//   docker run --rm -i --network host grafana/k6:2.4.0 run - < loadtest/ingest.js
// Settings come from environment variables (k6 run -e NAME=value, or docker run -e NAME=value):
//   BASE_URL     the API, http://localhost:8080 by default
//   VUS          concurrent virtual users, 20 by default; each one plays a device
//   DURATION     how long to keep the load up, 30s by default
//   DEVICE_KEYS  device keys separated by commas (dk_...): each iteration sends a batch of 10
//                readings with one of them. Give as many keys as VUS for a realistic spread: each
//                device has its own rate limit (Readings:DeviceBatchesPerMinute).
//   TOKEN        an operator's bearer access token: each iteration also reads the device list and
//                one device's last hour, as a person watching the dashboard would.
//   Without DEVICE_KEYS and TOKEN, only the health check is measured.
// Turn rate limiting off for the API under test (RATE_LIMITING_ENABLED=false in compose), or the
// limit, not the API, is what gets measured. See docs/load-testing.md.
import http from 'k6/http';
import { check, group } from 'k6';

const baseUrl = __ENV.BASE_URL || 'http://localhost:8080';
const keys = (__ENV.DEVICE_KEYS || '').split(',').map((key) => key.trim()).filter(Boolean);
const reader = __ENV.TOKEN ? { Authorization: `Bearer ${__ENV.TOKEN}` } : null;

export const options = {
  scenarios: {
    devices: {
      executor: 'constant-vus',
      vus: Number(__ENV.VUS || 20),
      duration: __ENV.DURATION || '30s',
    },
  },
  // The run fails when these are not met, so CI fails on a regression.
  thresholds: {
    http_req_failed: ['rate<0.01'],
    http_req_duration: ['p(95)<500'],
    checks: ['rate>0.99'],
  },
};

export function setup() {
  const ready = http.get(`${baseUrl}/health/ready`);
  if (ready.status !== 200) {
    throw new Error(`${baseUrl}/health/ready answered ${ready.status}; start the API first.`);
  }
  if (keys.length === 0 && !reader) {
    console.warn('No DEVICE_KEYS or TOKEN: measuring the health check only.');
  }
}

export default function () {
  if (keys.length === 0 && !reader) {
    check(http.get(`${baseUrl}/health/ready`), { 'ready answers 200': (r) => r.status === 200 });
    return;
  }

  if (keys.length > 0) {
    group('send a batch', () => {
      const key = keys[(__VU - 1) % keys.length];
      const now = Date.now();
      // Ten seconds of readings, one a second, of a metric the device must have.
      const metric = __ENV.METRIC || 'temperature';
      const readings = Array.from({ length: 10 }, (_, i) => ({
        metric,
        time: new Date(now - (9 - i) * 1000).toISOString(),
        value: 4 + Math.random(),
      }));
      const sent = http.post(`${baseUrl}/v1/ingest`, JSON.stringify({ readings }), {
        headers: { 'Content-Type': 'application/json', 'X-Device-Key': key },
        tags: { name: 'POST /v1/ingest' },
      });
      check(sent, { 'batch answers 200': (r) => r.status === 200 });
    });
  }

  if (reader) {
    group('watch the dashboard', () => {
      const devices = http.get(`${baseUrl}/v1/devices`, { headers: reader, tags: { name: 'GET /v1/devices' } });
      check(devices, { 'devices answer 200': (r) => r.status === 200 });
      const first = devices.status === 200 ? devices.json('0') : null;
      if (first && first.metrics.length > 0) {
        const to = new Date();
        const from = new Date(to.getTime() - 3600 * 1000);
        const query = `metric=${first.metrics[0].name}&from=${from.toISOString()}&to=${to.toISOString()}`;
        const series = http.get(`${baseUrl}/v1/devices/${first.id}/series?${query}`, {
          headers: reader,
          tags: { name: 'GET /v1/devices/{id}/series' },
        });
        check(series, { 'series answers 200': (r) => r.status === 200 });
      }
    });
  }
}
