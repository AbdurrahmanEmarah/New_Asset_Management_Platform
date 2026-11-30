/**
 * Small charts drawn as SVG with the design tokens, so they follow light and dark.
 * Each is one colour (no legend to decode) and always sits next to a table with the same numbers.
 */

const num = new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 });
const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
/** "2026-09" → "Sep" (fixed names: some browsers write "Sept"). */
export const shortMonth = (m: string) => MONTHS[Number(m.slice(5, 7)) - 1] ?? m;

export interface Bar { key: string; label: string; value: number | null; note?: string }

/** Horizontal bars, longest first as given: MTTR by asset type, downtime by asset, stock value by store. */
export function HBarChart({ bars, unit, title }: { bars: Bar[]; unit: string; title: string }) {
  const max = Math.max(1, ...bars.map((b) => b.value ?? 0));
  const row = 30;
  const labelW = 190;
  const width = 640;
  const plot = width - labelW - 70;
  const height = bars.length * row + 4;
  return (
    <svg className="chart" viewBox={`0 0 ${width} ${height}`} role="img" aria-label={`${title}: ${bars.map((b) => `${b.label} ${b.value === null ? 'none' : `${num.format(b.value)} ${unit}`}`).join('; ')}`}
      preserveAspectRatio="xMinYMin meet">
      {bars.map((b, i) => {
        const y = i * row + 2;
        const w = b.value ? Math.max(2, (b.value / max) * plot) : 0;
        return (
          <g key={b.key}>
            <text x={labelW - 10} y={y + row / 2} className="chart-label" textAnchor="end" dominantBaseline="middle">{b.label.length > 26 ? `${b.label.slice(0, 25)}…` : b.label}</text>
            <rect x={labelW} y={y + 6} width={w} height={row - 12} rx={3} className="chart-bar" />
            <text x={labelW + w + 6} y={y + row / 2} className="chart-value" dominantBaseline="middle">{b.value === null ? '–' : `${num.format(b.value)} ${unit}`}</text>
          </g>
        );
      })}
    </svg>
  );
}

/** Vertical bars by month for one series, 0–100 %: PM compliance per site (one small chart per site). */
export function MonthBars({ points, title }: { points: { month: string; percent: number | null }[]; title: string }) {
  const width = 640;
  const height = 150;
  const top = 10;
  const bottom = 24;
  const left = 34;
  const plotH = height - top - bottom;
  const slot = (width - left) / Math.max(1, points.length);
  const label = (m: string) => shortMonth(m);
  return (
    <svg className="chart" viewBox={`0 0 ${width} ${height}`} role="img" preserveAspectRatio="xMinYMin meet"
      aria-label={`${title}: ${points.map((p) => `${label(p.month)} ${p.month.slice(0, 4)} ${p.percent === null ? 'nothing due' : `${num.format(p.percent)}%`}`).join('; ')}`}>
      {[0, 50, 100].map((t) => {
        const y = top + plotH - (t / 100) * plotH;
        return (
          <g key={t}>
            <line x1={left} x2={width} y1={y} y2={y} className="chart-grid" />
            <text x={left - 6} y={y} className="chart-axis" textAnchor="end" dominantBaseline="middle">{t}%</text>
          </g>
        );
      })}
      {points.map((p, i) => {
        const x = left + i * slot;
        const h = p.percent === null ? 0 : Math.max(1, (p.percent / 100) * plotH);
        return (
          <g key={p.month}>
            {p.percent === null
              ? <text x={x + slot / 2} y={top + plotH - 6} className="chart-axis" textAnchor="middle">–</text>
              : <rect x={x + slot * 0.2} y={top + plotH - h} width={slot * 0.6} height={h} rx={2} className={p.percent < 80 ? 'chart-bar chart-bar-warn' : 'chart-bar'} />}
            <text x={x + slot / 2} y={height - 8} className="chart-axis" textAnchor="middle">{label(p.month)}</text>
          </g>
        );
      })}
    </svg>
  );
}
