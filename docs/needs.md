# Needs: sensor monitoring

Written before looking at Ekin's options, so the project decides and the template has to fit.

## Who uses it

A small facilities or operations team that watches a few dozen sensors spread over a handful of
sites: cold rooms, server rooms, greenhouses, warehouses. Typical sensors measure temperature,
humidity, CO2, power draw or door state. One team, a few people, one company.

- **Devices** have no person behind them. Each has its own secret, sends readings on its own, and
  must keep working when a person's password changes. A device can only write its own readings.
- **Operators** sign in, watch live charts, acknowledge alerts and see history.
- **Admins** add and retire devices, hand out and revoke device secrets, set alert rules and say
  who gets alert emails.

## What it must do

1. **Take in readings, constantly.** Each device sends a reading every few seconds to a minute,
   one at a time or in a small batch (it may have buffered while offline). The endpoint must be
   cheap: tens of devices at one reading per second each is normal, a few hundred per second in
   bursts must not fall over. Readings carry their own timestamp (the device's clock), a metric
   name and a value. Duplicates from retries must not count twice. Readings far in the future or
   for unknown metrics are refused.
2. **Show it live.** A dashboard with the current value of every device and a chart per device
   that moves as readings arrive, without reloading. Several people may watch at once.
3. **Keep history, but not forever at full detail.** Raw readings for a few days, then one-minute
   averages (min, max, avg) for a month, then hourly for a year. Charts of any range answer fast
   by picking the right level. Old raw data is removed on a schedule.
4. **Alert.** Rules per device and metric: above or below a threshold for longer than N seconds,
   and "no data for N minutes" (device offline). An alert opens once, stays open while the
   condition holds, and closes itself when it clears. Opening an alert emails the people on the
   rule, once. Operators acknowledge alerts. The live dashboard shows open alerts as they open.
5. **Devices.** Name, site, kind, which metrics it sends with unit and expected range, last seen,
   online or offline. Rotate or revoke a device's secret without deleting its history.
6. **Export.** Download a device's readings for a range as CSV.

## Quality bar

- Ingestion keeps answering when the dashboard or history queries are busy.
- A device that floods gets slowed down (per-device rate limit), not the whole service.
- Times are UTC on the wire and in storage; the page shows the viewer's local time (sensors have no
  business time zone, unlike bookings).
- Works on one small server. Must also make sense if the team later runs two instances: the alert
  evaluator and the downsampling must not run twice at once.
- Device secrets are stored hashed and shown once.

## Left out on purpose

Multiple companies (tenancy), MQTT or other device protocols beyond HTTPS, firmware updates, maps,
SMS or phone alerts, anomaly detection, and per-reading edits. A real product would add MQTT first;
it is noted as the biggest gap in the findings.
