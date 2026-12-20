import { useEffect, useMemo, useRef, useState } from 'react';
import type { PortfolioSeriesPoint, InstrumentDetailDto, AllocationSlice } from './types';
import { money, pct, price, dateLabel, monthLabel, niceTicks, axisMoney } from './portfolioFormat';

/* The Portfolio tab's charts, drawn in SVG like the food log's — no chart library.

   Rules they follow (the dataviz method this app's palette comes from):
   - one y-axis per chart: money and percent never share one, so "Value" and "Return" are two modes;
   - marks are thin: 2px lines, a 10% wash under a single series, hairline solid gridlines;
   - text wears text tokens, never the series colour — a line-key beside it carries identity;
   - a crosshair finds the day; one tooltip lists every series; the same on keyboard (←/→);
   - a dashed stretch of line is an estimate (days before stored prices begin), never decoration;
   - every chart has a table view, so nothing is readable by hover alone. */

export type PerfMode = 'value' | 'return';
export const RANGES = ['1M', '3M', '6M', 'YTD', '1Y', 'ALL'] as const;
export type RangeKey = typeof RANGES[number];

export function useWidth<T extends HTMLElement>(): [React.RefObject<T>, number] {
  const ref = useRef<T>(null);
  const [width, setWidth] = useState(0);
  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    const ro = new ResizeObserver(entries => setWidth(Math.floor(entries[0].contentRect.width)));
    ro.observe(el);
    setWidth(Math.floor(el.getBoundingClientRect().width));
    return () => ro.disconnect();
  }, []);
  return [ref, width];
}

function shiftIso(iso: string, months: number, days = 0): string {
  const [y, m, d] = iso.split('-').map(Number);
  const dt = new Date(Date.UTC(y, m - 1 + months, d + days));
  return dt.toISOString().slice(0, 10);
}

/** The first day a range covers, counted back from the last point. */
export function rangeStart(range: RangeKey, lastIso: string): string {
  switch (range) {
    case '1M': return shiftIso(lastIso, -1);
    case '3M': return shiftIso(lastIso, -3);
    case '6M': return shiftIso(lastIso, -6);
    case '1Y': return shiftIso(lastIso, -12);
    case 'YTD': return `${Number(lastIso.slice(0, 4)) - 1}-12-31`;
    default: return '0000-00-00';
  }
}

export interface PerfRow {
  date: string; value: number; invested: number; gain: number; estimated: boolean;
  /** Time-weighted return since the range began, percent. */
  ret: number;
  /** The benchmark over the same days, percent; from the first day it has a price, picked up at the portfolio's level. */
  bench: number | null;
}

/** Slice the series to a range and re-base both returns to its first day. */
export function sliceRange(points: PortfolioSeriesPoint[], range: RangeKey): PerfRow[] {
  if (points.length === 0) return [];
  const from = rangeStart(range, points[points.length - 1].date);
  // Start from the last point on or before the range's first day, so the first change is a whole one.
  let startIdx = 0;
  for (let i = 0; i < points.length; i++) { if (points[i].date <= from) startIdx = i; else break; }
  const slice = points.slice(startIdx);
  const t0 = slice[0].twr || 1;
  const benchIdx = slice.findIndex(p => p.bench !== null);
  const b0 = benchIdx >= 0 ? slice[benchIdx].bench! : null;
  const anchor = benchIdx >= 0 ? slice[benchIdx].twr / t0 : 1;
  return slice.map((p, i) => ({
    date: p.date, value: p.value, invested: p.invested, gain: p.gain, estimated: p.estimated,
    ret: (p.twr / t0 - 1) * 100,
    bench: b0 !== null && p.bench !== null && i >= benchIdx ? (anchor * (p.bench / b0) - 1) * 100 : null,
  }));
}

interface Series { key: string; label: string; color: string; values: (number | null)[]; step?: boolean; area?: boolean; }

/** A path through the defined values; with `step`, a staircase (a level that holds until it changes). */
function linePath(xs: number[], ys: (number | null)[], step = false, from = 0, to = ys.length - 1): string {
  let d = '';
  let pen = false;
  let lastY = 0;
  for (let i = from; i <= to; i++) {
    const y = ys[i];
    if (y === null) { pen = false; continue; }
    if (!pen) d += `M${xs[i].toFixed(1)},${y.toFixed(1)}`;
    else if (step) d += `H${xs[i].toFixed(1)}V${y.toFixed(1)}`;
    else d += `L${xs[i].toFixed(1)},${y.toFixed(1)}`;
    pen = true; lastY = y;
  }
  void lastY;
  return d;
}

/** Month boundaries to label along the x-axis, thinned so the labels never touch. */
function monthTicks(dates: string[], xs: number[], width: number): { x: number; label: string }[] {
  const starts: { i: number; iso: string }[] = [];
  for (let i = 1; i < dates.length; i++)
    if (dates[i].slice(0, 7) !== dates[i - 1].slice(0, 7)) starts.push({ i, iso: dates[i] });
  if (starts.length === 0) return [];
  const every = Math.max(1, Math.ceil(starts.length / Math.max(2, Math.floor(width / 64))));
  const years = new Set(dates.map(d => d.slice(0, 4))).size > 1;
  return starts.filter((_, n) => n % every === 0).map(s => ({
    x: xs[s.i],
    label: monthLabel(s.iso, years && (s.iso.slice(5, 7) === '01' || every >= 12 || s === starts[0])),
  }));
}

export function PerfChart({ rows, mode, currency, benchmark, height = 260 }: {
  rows: PerfRow[]; mode: PerfMode; currency: string; benchmark: string | null; height?: number;
}) {
  const [ref, width] = useWidth<HTMLDivElement>();
  const [hover, setHover] = useState<number | null>(null);
  useEffect(() => { setHover(null); }, [rows, mode]);

  const series: Series[] = useMemo(() => mode === 'value'
    ? [
        { key: 'value', label: 'Value', color: 'var(--pf-s1)', values: rows.map(r => r.value), area: true },
        { key: 'invested', label: 'Net invested', color: 'var(--pf-context)', values: rows.map(r => r.invested), step: true },
      ]
    : [
        { key: 'ret', label: 'Portfolio', color: 'var(--pf-s1)', values: rows.map(r => r.ret) },
        ...(benchmark && rows.some(r => r.bench !== null)
          ? [{ key: 'bench', label: benchmark, color: 'var(--pf-s2)', values: rows.map(r => r.bench) }] : []),
      ], [rows, mode, benchmark]);

  if (rows.length < 2) return <div ref={ref} className="pf-chart pf-chart-empty">Not enough days yet to draw this.</div>;

  const M = { top: 14, right: mode === 'return' ? 62 : 14, bottom: 24, left: 8 };
  const W = Math.max(width, 240);
  const plotW = W - M.left - M.right;
  const plotH = height - M.top - M.bottom;
  const n = rows.length;
  const xs = rows.map((_, i) => M.left + (n === 1 ? 0 : (i / (n - 1)) * plotW));

  const all = series.flatMap(s => s.values.filter((v): v is number => v !== null));
  let lo = Math.min(...all), hi = Math.max(...all);
  if (mode === 'value') lo = Math.min(lo, 0); else { lo = Math.min(lo, 0); hi = Math.max(hi, 0); }
  const ticks = niceTicks(lo, hi, 4);
  lo = Math.min(lo, ticks[0]); hi = Math.max(hi, ticks[ticks.length - 1]);
  const y = (v: number) => M.top + plotH - ((v - lo) / (hi - lo || 1)) * plotH;
  const fmt = (v: number) => mode === 'value' ? axisMoney(v, Math.max(Math.abs(hi), Math.abs(lo)), currency) : pct(v, { digits: Math.abs(hi - lo) < 10 ? 1 : 0 });

  // Where the estimated stretch ends: everything up to the last estimated day is drawn dashed.
  let lastEst = -1;
  rows.forEach((r, i) => { if (r.estimated) lastEst = i; });

  const onMove = (clientX: number, el: Element) => {
    const rect = el.getBoundingClientRect();
    const t = (clientX - rect.left - M.left) / plotW;
    setHover(Math.max(0, Math.min(n - 1, Math.round(t * (n - 1)))));
  };
  const onKey = (e: React.KeyboardEvent) => {
    if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
    e.preventDefault();
    const stepBy = e.shiftKey ? 10 : 1;
    setHover(h => Math.max(0, Math.min(n - 1, (h ?? n - 1) + (e.key === 'ArrowLeft' ? -stepBy : stepBy))));
  };

  const h = hover;
  const tipLeft = h === null ? 0 : Math.max(96, Math.min(W - 96, xs[h]));
  const zeroY = y(0);

  return (
    <div ref={ref} className="pf-chart" style={{ minHeight: height }}>
      {width > 0 && (
        <svg width={W} height={height} role="img" tabIndex={0}
          aria-label={mode === 'value' ? 'Portfolio value and net invested over time' : 'Time-weighted return over time'}
          onPointerMove={e => onMove(e.clientX, e.currentTarget)} onPointerDown={e => onMove(e.clientX, e.currentTarget)}
          onPointerLeave={() => setHover(null)} onKeyDown={onKey} onBlur={() => setHover(null)}
          style={{ touchAction: 'pan-y' }}>
          {ticks.map(t => (
            <g key={t}>
              <line x1={M.left} x2={M.left + plotW} y1={y(t)} y2={y(t)} className={t === 0 ? 'pf-axis' : 'pf-grid'} />
              <text x={M.left + 2} y={y(t) - 4} className="pf-tick">{fmt(t)}</text>
            </g>
          ))}
          {monthTicks(rows.map(r => r.date), xs, plotW).map((t, i) => (
            <text key={i} x={t.x} y={height - 6} className="pf-tick" textAnchor="middle">{t.label}</text>
          ))}

          {series.map(s => {
            const ys = s.values.map(v => v === null ? null : y(v));
            const solidFrom = Math.max(0, lastEst);
            return (
              <g key={s.key}>
                {s.area && (
                  <path d={`${linePath(xs, ys)}L${xs[n - 1].toFixed(1)},${zeroY.toFixed(1)}L${xs[0].toFixed(1)},${zeroY.toFixed(1)}Z`}
                    fill={s.color} opacity={0.1} />
                )}
                {lastEst > 0 && s.key !== 'invested' && s.key !== 'bench' && (
                  <path d={linePath(xs, ys, s.step, 0, lastEst)} fill="none" stroke={s.color} strokeWidth={2}
                    strokeDasharray="5 4" strokeLinejoin="round" strokeLinecap="round" />
                )}
                <path d={linePath(xs, ys, s.step, s.key === 'invested' || s.key === 'bench' ? 0 : solidFrom)} fill="none" stroke={s.color}
                  strokeWidth={s.key === 'invested' ? 1.5 : 2} strokeLinejoin="round" strokeLinecap="round" />
              </g>
            );
          })}

          {/* End labels: the last value of each line, named in return mode where two lines end apart. */}
          {mode === 'return' && (() => {
            const ends = series.map(s => ({ s, v: s.values[n - 1] })).filter(e => e.v !== null) as { s: Series; v: number }[];
            // Keep two end labels from sitting on each other.
            const placed = ends.map(e => ({ ...e, ly: y(e.v) })).sort((a, b) => a.ly - b.ly);
            for (let i = 1; i < placed.length; i++) if (placed[i].ly - placed[i - 1].ly < 26) placed[i].ly = placed[i - 1].ly + 26;
            return placed.map(e => (
              <g key={e.s.key}>
                <circle cx={xs[n - 1]} cy={y(e.v)} r={4} fill={e.s.color} stroke="var(--pf-surface)" strokeWidth={2} />
                <text x={xs[n - 1] + 8} y={e.ly - 1} className="pf-endlabel">{pct(e.v)}</text>
                <text x={xs[n - 1] + 8} y={e.ly + 11} className="pf-tick">{e.s.label}</text>
              </g>
            ));
          })()}

          {h !== null && (
            <g pointerEvents="none">
              <line x1={xs[h]} x2={xs[h]} y1={M.top} y2={M.top + plotH} className="pf-cross" />
              {series.map(s => s.values[h] === null ? null : (
                <circle key={s.key} cx={xs[h]} cy={y(s.values[h]!)} r={4} fill={s.color} stroke="var(--pf-surface)" strokeWidth={2} />
              ))}
            </g>
          )}
        </svg>
      )}
      {h !== null && (
        <div className="pf-tip" style={{ left: tipLeft, top: M.top + 4 }}>
          <div className="pf-tip-date">{dateLabel(rows[h].date)}{rows[h].estimated ? ' · estimated' : ''}</div>
          {series.map(s => s.values[h] === null ? null : (
            <div key={s.key} className="pf-tip-row">
              <span className="pf-key" style={{ background: s.color }} />
              <b>{mode === 'value' ? money(s.values[h]!, currency) : pct(s.values[h]!)}</b>
              <span>{s.label}</span>
            </div>
          ))}
          {mode === 'value' && (
            <div className="pf-tip-row"><span className="pf-key pf-key-none" /><b>{money(rows[h].gain, currency, { sign: true })}</b><span>Gain</span></div>
          )}
        </div>
      )}
    </div>
  );
}

/** The legend for a PerfChart: a line-key and a name per series, plus the meaning of a dashed stretch when there is one. */
export function PerfLegend({ mode, benchmark, hasBench, estimated }: { mode: PerfMode; benchmark: string | null; hasBench: boolean; estimated: boolean }) {
  return (
    <div className="pf-legend">
      <span><i className="pf-key" style={{ background: 'var(--pf-s1)' }} />{mode === 'value' ? 'Value' : 'Portfolio (time-weighted)'}</span>
      {mode === 'value' && <span><i className="pf-key" style={{ background: 'var(--pf-context)' }} />Net invested</span>}
      {mode === 'return' && hasBench && <span><i className="pf-key" style={{ background: 'var(--pf-s2)' }} />{benchmark}</span>}
      {estimated && <span><i className="pf-key pf-key-dash" />Estimated from your trade prices</span>}
    </div>
  );
}

/** Month-end rows of the same series — the chart's table twin. */
export function PerfTable({ rows, currency, benchmark }: { rows: PerfRow[]; currency: string; benchmark: string | null }) {
  const monthly = rows.filter((r, i) => i === rows.length - 1 || rows[i + 1].date.slice(0, 7) !== r.date.slice(0, 7)).reverse();
  const hasBench = rows.some(r => r.bench !== null);
  return (
    <div className="pf-table-wrap">
      <table className="pf-table">
        <thead><tr><th>Month end</th><th>Value</th><th>Net invested</th><th>Gain</th><th>Return</th>{hasBench && <th>{benchmark}</th>}</tr></thead>
        <tbody>
          {monthly.map(r => (
            <tr key={r.date}>
              <td>{dateLabel(r.date)}{r.estimated ? ' *' : ''}</td>
              <td>{money(r.value, currency)}</td><td>{money(r.invested, currency)}</td>
              <td>{money(r.gain, currency, { sign: true })}</td><td>{pct(r.ret)}</td>
              {hasBench && <td>{pct(r.bench)}</td>}
            </tr>
          ))}
        </tbody>
      </table>
      {rows.some(r => r.estimated) && <div className="pf-note">* estimated: before stored prices begin, drawn between your own trade prices.</div>}
    </div>
  );
}

/** One instrument's closes with the user's buys (▲) and sells (▼) on them and the average cost as a dashed line. */
export function PriceChart({ detail, avgCost, height = 200 }: { detail: InstrumentDetailDto; avgCost: number | null; height?: number }) {
  const [ref, width] = useWidth<HTMLDivElement>();
  const [hover, setHover] = useState<number | null>(null);
  const closes = detail.closes;
  const currency = detail.instrument.currency;
  if (closes.length < 2)
    return <div ref={ref} className="pf-chart pf-chart-empty">{detail.instrument.historyReady ? 'No stored prices for this one yet.' : 'Price history is still being fetched.'}</div>;

  const M = { top: 14, right: 12, bottom: 24, left: 8 };
  const W = Math.max(width, 240);
  const plotW = W - M.left - M.right;
  const plotH = height - M.top - M.bottom;
  const n = closes.length;
  const first = closes[0].date, last = closes[n - 1].date;
  const xs = closes.map((_, i) => M.left + (i / (n - 1)) * plotW);
  const marks = detail.trades.filter(t => t.date >= first && t.date <= last);
  const values = [...closes.map(c => c.close), ...marks.map(m => m.price), ...(avgCost ? [avgCost] : [])];
  let lo = Math.min(...values), hi = Math.max(...values);
  const pad = (hi - lo) * 0.08 || 1;
  lo -= pad; hi += pad;
  const ticks = niceTicks(lo, hi, 3).filter(t => t >= lo && t <= hi);
  const y = (v: number) => M.top + plotH - ((v - lo) / (hi - lo)) * plotH;
  const indexOf = (iso: string) => {
    let i = closes.findIndex(c => c.date >= iso);
    if (i < 0) i = n - 1;
    return i;
  };
  const onMove = (clientX: number, el: Element) => {
    const rect = el.getBoundingClientRect();
    setHover(Math.max(0, Math.min(n - 1, Math.round(((clientX - rect.left - M.left) / plotW) * (n - 1)))));
  };
  const h = hover;
  const dayTrades = h === null ? [] : marks.filter(m => indexOf(m.date) === h);

  return (
    <div ref={ref} className="pf-chart" style={{ minHeight: height }}>
      {width > 0 && (
        <svg width={W} height={height} role="img" tabIndex={0} aria-label={`${detail.instrument.symbol} daily closes with your buys and sells`}
          onPointerMove={e => onMove(e.clientX, e.currentTarget)} onPointerDown={e => onMove(e.clientX, e.currentTarget)}
          onPointerLeave={() => setHover(null)} onBlur={() => setHover(null)}
          onKeyDown={e => {
            if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
            e.preventDefault();
            setHover(v => Math.max(0, Math.min(n - 1, (v ?? n - 1) + (e.key === 'ArrowLeft' ? -1 : 1))));
          }} style={{ touchAction: 'pan-y' }}>
          {ticks.map(t => (
            <g key={t}>
              <line x1={M.left} x2={M.left + plotW} y1={y(t)} y2={y(t)} className="pf-grid" />
              <text x={M.left + 2} y={y(t) - 4} className="pf-tick">{Number.isInteger(t) ? money(t, currency, { cents: false }) : price(t, currency)}</text>
            </g>
          ))}
          {monthTicks(closes.map(c => c.date), xs, plotW).map((t, i) => (
            <text key={i} x={t.x} y={height - 6} className="pf-tick" textAnchor="middle">{t.label}</text>
          ))}
          <path d={linePath(xs, closes.map(c => y(c.close)))} fill="none" stroke="var(--pf-s1)" strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
          {avgCost !== null && avgCost >= lo && avgCost <= hi && (
            <g>
              <line x1={M.left} x2={M.left + plotW} y1={y(avgCost)} y2={y(avgCost)} className="pf-ref" />
              <text x={M.left + plotW} y={y(avgCost) - 5} className="pf-tick pf-halo" textAnchor="end">Average cost {price(avgCost, currency)}</text>
            </g>
          )}
          {marks.map((m, i) => {
            const cx = xs[indexOf(m.date)], cy = y(m.price);
            // Shape says which way: up for a buy, down for a sell. Ink, not a series colour.
            const d = m.type === 'buy' ? `M${cx},${cy - 6}L${cx + 5.5},${cy + 4}H${cx - 5.5}Z` : `M${cx},${cy + 6}L${cx + 5.5},${cy - 4}H${cx - 5.5}Z`;
            return <path key={i} d={d} className={m.type === 'buy' ? 'pf-mark-buy' : 'pf-mark-sell'} />;
          })}
          {h !== null && (
            <g pointerEvents="none">
              <line x1={xs[h]} x2={xs[h]} y1={M.top} y2={M.top + plotH} className="pf-cross" />
              <circle cx={xs[h]} cy={y(closes[h].close)} r={4} fill="var(--pf-s1)" stroke="var(--pf-surface)" strokeWidth={2} />
            </g>
          )}
        </svg>
      )}
      {h !== null && (
        <div className="pf-tip" style={{ left: Math.max(96, Math.min(W - 96, xs[h])), top: M.top + 4 }}>
          <div className="pf-tip-date">{dateLabel(closes[h].date)}</div>
          <div className="pf-tip-row"><span className="pf-key" style={{ background: 'var(--pf-s1)' }} /><b>{price(closes[h].close, currency)}</b><span>Close</span></div>
          {dayTrades.map((t, i) => (
            <div key={i} className="pf-tip-row"><span className="pf-key pf-key-none" /><b>{t.type === 'buy' ? '▲ Bought' : '▼ Sold'} {t.quantity}</b><span>at {price(t.price, currency)}</span></div>
          ))}
        </div>
      )}
    </div>
  );
}

/** Part-to-whole with more than a handful of parts: ranked bars on one baseline, one hue, the share at the tip. */
export function AllocationBars({ slices, currency, max = 12 }: { slices: AllocationSlice[]; currency: string; max?: number }) {
  const [open, setOpen] = useState(false);
  if (slices.length === 0) return <div className="pf-note">Nothing priced yet.</div>;
  const shown = open || slices.length <= max ? slices : slices.slice(0, max - 1);
  const rest = slices.slice(shown.length);
  const top = Math.max(...slices.map(s => s.weight), 1);
  const rows = rest.length > 0
    ? [...shown, { key: '__rest', label: `${rest.length} more`, value: rest.reduce((a, s) => a + s.value, 0), weight: rest.reduce((a, s) => a + s.weight, 0) }]
    : shown;
  return (
    <div className="pf-alloc" role="list">
      {rows.map(s => (
        <div key={s.key} className="pf-alloc-row" role="listitem" title={`${s.label}: ${money(s.value, currency)} · ${s.weight.toFixed(1)}%`}>
          <span className="pf-alloc-name">{s.key === '__rest' ? s.label : (s.key.length <= 6 && s.key === s.key.toUpperCase() ? s.key : s.label)}</span>
          <span className="pf-alloc-track"><span className="pf-alloc-bar" style={{ width: `${Math.max(1, (Math.min(s.weight, top) / top) * 100)}%` }} /></span>
          <span className="pf-alloc-val">{s.weight.toFixed(1)}%</span>
          <span className="pf-alloc-money">{money(s.value, currency, { compact: true })}</span>
        </div>
      ))}
      {slices.length > max && (
        <button type="button" className="pf-link" onClick={() => setOpen(o => !o)}>{open ? 'Show fewer' : `Show all ${slices.length}`}</button>
      )}
    </div>
  );
}
