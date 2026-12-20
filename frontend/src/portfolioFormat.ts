// Number and date formatting for the Portfolio tab. One place, so a figure reads the same in a
// tile, a table cell, a tooltip and a chart's axis.

const SYMBOL: Record<string, string> = { USD: '$', EUR: '€', GBP: '£', AMD: '֏', CHF: 'CHF ', JPY: '¥' };

export function money(v: number | null | undefined, currency = 'USD', opts: { sign?: boolean; compact?: boolean; cents?: boolean } = {}): string {
  if (v === null || v === undefined || !Number.isFinite(v)) return '—';
  const abs = Math.abs(v);
  const sym = SYMBOL[currency] ?? `${currency} `;
  let body: string;
  if (opts.compact && abs >= 1_000_000) body = `${(abs / 1_000_000).toFixed(abs >= 10_000_000 ? 1 : 2)}M`;
  else if (opts.compact && abs >= 10_000) body = `${(abs / 1000).toFixed(abs >= 100_000 ? 0 : 1)}K`;
  else {
    const cents = opts.cents ?? (abs < 1000 && !opts.compact);
    body = abs.toLocaleString('en-US', { minimumFractionDigits: cents ? 2 : 0, maximumFractionDigits: cents ? 2 : 0 });
  }
  // A real minus sign, and the sign before the currency: −$1,234, +$56.
  const sign = v < 0 ? '−' : opts.sign && v > 0 ? '+' : '';
  return `${sign}${sym}${body}`;
}

/** A share price: two decimals, more when the price is small enough for them to matter. */
export function price(v: number | null | undefined, currency = 'USD'): string {
  if (v === null || v === undefined || !Number.isFinite(v)) return '—';
  const sym = SYMBOL[currency] ?? `${currency} `;
  const digits = Math.abs(v) < 1 ? 4 : 2;
  return `${sym}${v.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: digits })}`;
}

export function pct(v: number | null | undefined, opts: { sign?: boolean; digits?: number } = {}): string {
  if (v === null || v === undefined || !Number.isFinite(v)) return '—';
  const digits = opts.digits ?? (Math.abs(v) >= 100 ? 0 : Math.abs(v) >= 10 ? 1 : 2);
  const sign = v < 0 ? '−' : (opts.sign ?? true) && v > 0 ? '+' : '';
  return `${sign}${Math.abs(v).toFixed(digits)}%`;
}

export function qty(v: number): string {
  return v.toLocaleString('en-US', { maximumFractionDigits: 4 });
}

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** "18 Dec 2026" from yyyy-MM-dd, without going through a Date (no timezone to get wrong). */
export function dateLabel(iso: string | null | undefined, opts: { year?: boolean } = {}): string {
  if (!iso) return '—';
  const [y, m, d] = iso.slice(0, 10).split('-').map(Number);
  if (!y || !m || !d) return iso;
  return `${d} ${MONTHS[m - 1]}${opts.year === false ? '' : ` ${y}`}`;
}

export function monthLabel(iso: string, withYear: boolean): string {
  const [y, m] = iso.split('-').map(Number);
  return withYear ? `${MONTHS[m - 1]} ’${String(y).slice(2)}` : MONTHS[m - 1];
}

export function heldFor(days: number): string {
  if (days < 31) return `${days}d`;
  if (days < 365) return `${Math.round(days / 30.4)}mo`;
  const years = days / 365.25;
  return `${years.toFixed(years >= 10 ? 0 : 1)}y`;
}

export function todayIso(): string {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

/** Axis labels in one style per axis: thousands as K (and millions as M) once the axis reaches 10,000, in full below that. */
export function axisMoney(v: number, axisMax: number, currency = 'USD'): string {
  const sym = SYMBOL[currency] ?? `${currency} `;
  const sign = v < 0 ? '−' : '';
  const abs = Math.abs(v);
  const trim = (n: number) => Number(n.toFixed(1)).toString();
  if (axisMax >= 10_000_000) return `${sign}${sym}${trim(abs / 1_000_000)}M`;
  if (axisMax >= 10_000) return `${sign}${sym}${trim(abs / 1000)}K`;
  return `${sign}${sym}${abs.toLocaleString('en-US', { maximumFractionDigits: 0 })}`;
}

/** Round axis ticks covering [min, max]: about `count` of them, on 1/2/2.5/5 × 10ⁿ. */
export function niceTicks(min: number, max: number, count = 4): number[] {
  if (!Number.isFinite(min) || !Number.isFinite(max)) return [0];
  if (min === max) { min -= 1; max += 1; }
  const raw = (max - min) / count;
  const mag = Math.pow(10, Math.floor(Math.log10(raw)));
  const step = [1, 2, 2.5, 5, 10].map(m => m * mag).find(s => s >= raw) ?? raw;
  const ticks: number[] = [];
  for (let t = Math.floor(min / step) * step; t <= max + step * 0.5; t += step) ticks.push(Number(t.toFixed(10)));
  return ticks;
}

/** The message inside an "API 400: {"error": "..."}" rejection, for showing to a person. */
export function apiError(e: unknown): string {
  const text = e instanceof Error ? e.message : String(e);
  const m = text.match(/^API \d+: (.*)$/s);
  if (!m) return text;
  try {
    const body = JSON.parse(m[1]);
    if (body && typeof body.error === 'string') return body.error;
  } catch { /* not JSON */ }
  return m[1] || text;
}
