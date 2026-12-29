import type { Series } from '../lib/types';
import { clock, formatValue } from '../lib/format';

interface Props { series: Series; unit: string; thresholds: number[] }

const W = 900;
const H = 260;
const PAD = { left: 44, right: 12, top: 12, bottom: 26 };

/**
 * One metric over time: the average as a line, the minimum to maximum of each step as a band, and
 * the rules' thresholds as dashed lines. Plain SVG: one chart type does not need a chart library.
 */
export function Chart({ series, unit, thresholds }: Props) {
  const points = series.points;
  const from = new Date(series.from).getTime();
  const to = new Date(series.to).getTime();
  const values = points.flatMap((p) => [p.minimum, p.maximum]).concat(thresholds);
  let low = values.length ? Math.min(...values) : 0;
  let high = values.length ? Math.max(...values) : 1;
  const margin = (high - low || 1) * 0.12;
  low -= margin;
  high += margin;
  const x = (time: string) => PAD.left + ((new Date(time).getTime() - from) / (to - from)) * (W - PAD.left - PAD.right);
  const y = (value: number) => PAD.top + (1 - (value - low) / (high - low)) * (H - PAD.top - PAD.bottom);

  // A gap of more than three steps (the device was silent) breaks the line instead of bridging it.
  const gap = series.stepSeconds * 3000;
  const segments: (typeof points)[] = [];
  points.forEach((point, index) => {
    const previous = points[index - 1];
    if (!previous || new Date(point.time).getTime() - new Date(previous.time).getTime() > gap) segments.push([]);
    segments[segments.length - 1]!.push(point);
  });

  const ticksY = Array.from({ length: 5 }, (_, i) => low + ((high - low) * i) / 4);
  const ticksX = Array.from({ length: 6 }, (_, i) => new Date(from + ((to - from) * i) / 5).toISOString());
  const span = to - from;
  const label = (iso: string) => span > 2 * 86_400_000 ? new Date(iso).toLocaleDateString('en-GB', { day: 'numeric', month: 'short' }) : clock(iso);

  return (
    <svg className="chart" viewBox={`0 0 ${W} ${H}`} preserveAspectRatio="none" role="img" aria-label={`${series.metric} from ${label(series.from)} to ${label(series.to)}`}>
      {ticksY.map((tick) => (
        <g key={tick}>
          <line className="grid" x1={PAD.left} x2={W - PAD.right} y1={y(tick)} y2={y(tick)} />
          <text className="axis" x={PAD.left - 6} y={y(tick) + 4} textAnchor="end">{formatValue(tick)}</text>
        </g>
      ))}
      {ticksX.map((tick, i) => (
        <text key={tick} className="axis" x={x(tick)} y={H - 6} textAnchor={i === 0 ? 'start' : i === ticksX.length - 1 ? 'end' : 'middle'}>{label(tick)}</text>
      ))}
      {segments.map((segment, i) => (
        <g key={i}>
          <path className="band" d={`M${segment.map((p) => `${x(p.time)},${y(p.maximum)}`).join('L')}L${[...segment].reverse().map((p) => `${x(p.time)},${y(p.minimum)}`).join('L')}Z`} />
          <path className="line" d={`M${segment.map((p) => `${x(p.time)},${y(p.average)}`).join('L')}`} vectorEffect="non-scaling-stroke" />
        </g>
      ))}
      {thresholds.map((threshold) => (
        <g key={threshold}>
          <line className="threshold" x1={PAD.left} x2={W - PAD.right} y1={y(threshold)} y2={y(threshold)} vectorEffect="non-scaling-stroke" />
          <text className="threshold-label" x={W - PAD.right - 4} y={y(threshold) - 4} textAnchor="end">{formatValue(threshold)} {unit}</text>
        </g>
      ))}
    </svg>
  );
}
