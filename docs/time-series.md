# Time series

Devices send readings (a temperature, a humidity, a CO2 level, a power draw), people read charts
of them, and rules raise alerts. The code is in `Features/Devices`, `Features/Readings` and
`Features/Alerts`.

| Endpoint | Who | Does |
| --- | --- | --- |
| `POST /v1/ingest` | a device (`X-Device-Key`) | Stores a batch of up to 500 readings: `{ "readings": [{ "metric": "temperature", "time": "2026-12-29T10:00:00Z", "value": 4.2 }] }`. Answers how many were received and stored, and which were refused and why |
| `GET /v1/devices` | monitoring readers | Every device with each metric's latest value and its open alerts |
| `GET /v1/devices/{id}/series?metric=&from=&to=` | monitoring readers | A chart: about 300 points (average, minimum, maximum, count) for any range up to 400 days |
| `GET /v1/devices/{id}/export?metric=&from=&to=` | monitoring readers | The same range as CSV (flag `ReadingExport`) |
| `POST /v1/devices`, `PUT`, `POST …/key`, `POST …/retire` | `devices.manage` | Add, change, give a new key, retire |
| `GET`/`POST /v1/devices/{id}/rules`, `PUT`/`DELETE /v1/alert-rules/{id}` | readers / `devices.manage` | Alert rules |
| `GET /v1/alerts`, `POST /v1/alerts/{id}/acknowledge` | readers / `alerts.acknowledge` | Open and past alerts |

"Monitoring readers" are users with `monitoring.read` (every role) and API keys with the
`monitoring:read` scope, whose owner has that permission too.

## Devices and their keys

A device is not a person, so it does not sign in as one. Each device has a key of its own,
`dk_<lookup id>_<secret>`, shown once when the device is added or given a new key. Only a SHA-256
hash of the secret is stored, next to the lookup id. The `Device` authentication scheme
(`DeviceAuthentication.cs`) reads `X-Device-Key`, finds the key by its lookup id (cached for 30
seconds, so a device that sends every few seconds costs no lookup), compares the hash in constant
time and signs the request in with a `device_id` claim. A key gives one thing: writing that
device's readings. A person's password change does nothing to it; a new key or retiring the device
revokes it at once and removes it from the cache.

Each device has its own rate limit (`Readings:DeviceBatchesPerMinute`, a token bucket so a device
back from an outage can send its backlog in a burst). The app-wide limit, which is per person or
address, skips devices: many devices behind one address must not share it.

## Ingestion

One `INSERT ... SELECT unnest(...) ON CONFLICT DO NOTHING` per batch, with the values passed as
array parameters. The key is device, metric and time, so a device that resends a batch it never saw
the answer to stores nothing twice. Readings for a metric the device does not have, more than
`Readings:MaxClockAheadMinutes` in the future or older than the raw retention are refused one by
one, and the answer says which. The device's last-seen time is written at most every 10 seconds,
then `readings.received` goes out to every dashboard with the latest values.

Ingestion does no alert work: a slow rule or email never holds a device up.

## Summaries and charts

TimescaleDB's continuous aggregates are under the Timescale License, so this app builds its own
summaries with the Apache-2 parts only. `ReadingRollupJob` (Hangfire, every minute, one instance at
a time) upserts per-minute rows (`ReadingsPerMinute`) from the raw readings and per-hour rows
(`ReadingsPerHour`) from the minutes, each with average, minimum, maximum and count. It starts
`Readings:LateArrivalMinutes` back each run, so readings that arrive late still land in their
minute. `RollupProgress` remembers where each table got to.

`SeriesPlan.For` picks the table for a chart (unit tested): raw readings for up to 6 hours while
they are kept, minutes for up to 7 days, hours beyond that, and a step that gives about 300 points
in whole minutes or hours. Averages of summaries are weighted by count.

## Retention

All three tables are hypertables, and `ReadingsRetentionLoop` drops whole chunks with
`drop_chunks`: raw readings after `Readings:RawRetentionDays` (3), minutes after
`MinuteRetentionDays` (31), hours after `HourRetentionDays` (400). Old data costs no `DELETE`, no
dead rows and no vacuum.

## Alerts

A rule watches one metric of one device: above or below a threshold for at least a duration, or no
data for a duration. `AlertEvaluationLoop` runs every `Alerts:EvaluationSeconds` (5) with a
distributed lock, loads each rule's new readings since it last looked (`AlertRuleState`) and asks
`AlertEvaluator`, pure functions with unit tests for every edge. Nothing else decides when an alert
opens or closes. One alert per rule is open at a time (a unique partial index guards it). Opening
and closing queue `AlertEmailJob`, which sends each email once, and publish `alert.opened` or
`alert.closed`. Acknowledging keeps the first person who did it.

## Licences

TimescaleDB comes in two parts. The Apache-2 part (hypertables, `time_bucket`, `drop_chunks`) is all
this code uses. Compression, continuous aggregates and the background retention policies are under
the Timescale License: free to use in your own product, but not open source, and not allowed in a
database you offer as a service.

Compose and the tests run `timescale/timescaledb:*-oss`, the Apache-2 part only. Managed
services: Timescale Cloud, or any PostgreSQL that allows the `timescaledb` extension.
