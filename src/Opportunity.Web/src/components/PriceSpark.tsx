import { formatBRL, formatDateTime, formatPct } from '../format';
import type { PricePoint } from '../types';

function numeric(points: PricePoint[]): Array<{ at: string; price: number }> {
  return points.filter((p): p is { at: string; price: number } => p.price !== null);
}

/** Variação entre o primeiro e o último preço conhecidos (%). null se não houver como calcular. */
export function priceDeltaPct(points: PricePoint[]): number | null {
  const v = numeric(points);
  if (v.length < 2) return null;
  const first = v[0]!.price;
  const last = v[v.length - 1]!.price;
  if (first === 0) return null;
  return ((last - first) / first) * 100;
}

export function PriceSpark({ points, width = 96, height = 28, large = false }: { points: PricePoint[]; width?: number; height?: number; large?: boolean }) {
  const v = numeric(points);
  if (v.length < 2) return null;
  const w = large ? 560 : width;
  const h = large ? 120 : height;
  const pad = 4;
  const min = Math.min(...v.map((p) => p.price));
  const max = Math.max(...v.map((p) => p.price));
  const span = max - min || 1;
  const coords = v.map((p, i) => {
    const x = pad + (i / (v.length - 1)) * (w - pad * 2);
    const y = h - pad - ((p.price - min) / span) * (h - pad * 2);
    return [x, y] as const;
  });
  const d = coords.map(([x, y], i) => `${i === 0 ? 'M' : 'L'}${x.toFixed(1)},${y.toFixed(1)}`).join(' ');
  const last = coords[coords.length - 1]!;
  const falling = v[v.length - 1]!.price <= v[0]!.price;
  return (
    <svg
      className={`spark ${falling ? 'spark--down' : 'spark--up'}`}
      viewBox={`0 0 ${w} ${h}`}
      width={large ? '100%' : w}
      height={large ? undefined : h}
      role="img"
      aria-label={`Histórico de preço: de ${formatBRL(v[0]!.price)} para ${formatBRL(v[v.length - 1]!.price)}`}
      preserveAspectRatio="none"
    >
      <path className="spark__line" d={d} fill="none" strokeWidth={large ? 2.5 : 2} strokeLinecap="round" strokeLinejoin="round" vectorEffect="non-scaling-stroke" />
      {large ? null : <circle className="spark__dot" cx={last[0]} cy={last[1]} r={2.6} />}
    </svg>
  );
}

export function PriceDelta({ points }: { points: PricePoint[] }) {
  const d = priceDeltaPct(points);
  if (d === null || Math.abs(d) < 0.05) return null;
  return (
    <span className={d < 0 ? 'delta delta--down' : 'delta delta--up'}>
      {d < 0 ? '▼' : '▲'} {formatPct(d)}
    </span>
  );
}

export function PriceHistory({ points }: { points: PricePoint[] }) {
  if (points.length === 0) return <p className="muted">Sem histórico de preço registrado.</p>;
  return (
    <div className="pricehist">
      <PriceSpark points={points} large />
      <table className="table">
        <caption className="sr-only">Histórico de preço do anúncio</caption>
        <thead>
          <tr>
            <th scope="col">Data</th>
            <th scope="col">Preço</th>
          </tr>
        </thead>
        <tbody>
          {[...points].reverse().map((p, i) => (
            <tr key={`${p.at}-${i}`}>
              <td>{formatDateTime(p.at)}</td>
              <td>{formatBRL(p.price)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
