import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { PortfolioDto, PortfolioPositionDto, PortfolioTransactionDto, PortfolioTxType, InstrumentDetailDto,
  WatchlistItemDto, InstrumentSearchResult, SavePortfolioTransactionRequest } from './types';
import { api } from './api';
import { money, price, pct, qty, dateLabel, heldFor, todayIso, apiError } from './portfolioFormat';
import { PriceChart } from './PortfolioCharts';

/** A change, never by colour alone: an arrow for direction, a sign on the figure, colour on top. */
export function Delta({ value, percent, currency = 'USD', chip, percentOnly }: {
  value?: number | null; percent?: number | null; currency?: string; chip?: boolean; percentOnly?: boolean;
}) {
  const basis = percentOnly ? percent : value;
  if (basis === null || basis === undefined) return <span className="pf-flat">—</span>;
  const dir = basis > 0.0001 ? 'pf-up' : basis < -0.0001 ? 'pf-down' : 'pf-flat';
  const arrow = basis > 0.0001 ? '▲' : basis < -0.0001 ? '▼' : '';
  return (
    <span className={`${chip ? 'pf-delta ' : ''}${dir}`}>
      {chip && arrow && <span aria-hidden="true" style={{ fontSize: '0.7em' }}>{arrow}</span>}
      {percentOnly ? pct(percent) : money(value, currency, { sign: true })}
      {!percentOnly && percent !== null && percent !== undefined && <span> ({pct(percent)})</span>}
    </span>
  );
}

/** What a transaction form starts from: a new one of a type, or an existing one to edit. */
export interface TxDraft {
  id?: string; type: PortfolioTxType; symbol?: string | null; date?: string; quantity?: number; price?: number;
  fees?: number; amount?: number; lotId?: string | null; note?: string | null;
}

// ─── Positions ───

type SortKey = 'value' | 'symbol' | 'day' | 'gain' | 'gainPct' | 'weight';

export function PositionsView({ data, onTrade, onChanged }: { data: PortfolioDto; onTrade: (d: TxDraft) => void; onChanged: () => void }) {
  const cur = data.summary.baseCurrency;
  const [sort, setSort] = useState<SortKey>('value');
  const [open, setOpen] = useState<string | null>(null);
  const sorted = useMemo(() => {
    const by: Record<SortKey, (p: PortfolioPositionDto) => number | string> = {
      value: p => -(p.marketValue ?? -1), weight: p => -(p.weight ?? -1), symbol: p => p.instrument.symbol,
      day: p => -(p.dayChangePct ?? -1e9), gain: p => -(p.gain ?? -1e12), gainPct: p => -(p.gainPct ?? -1e9),
    };
    return [...data.positions].sort((a, b) => {
      const x = by[sort](a), y = by[sort](b);
      return typeof x === 'string' ? x.localeCompare(y as string) : x - (y as number);
    });
  }, [data.positions, sort]);
  const top = Math.max(...data.positions.map(p => p.weight ?? 0), 1);
  const Head = ({ k, children, className }: { k: SortKey; children: React.ReactNode; className?: string }) => (
    <span className={className}><button className={sort === k ? 'on' : ''} onClick={() => setSort(k)} title="Sort">{children}{sort === k ? ' ↓' : ''}</button></span>
  );

  if (data.positions.length === 0)
    return <div className="pf-empty"><b>No open positions</b><span>Record a buy and it shows up here with its price, value and gain.</span>
      <button className="btn btn-accent" onClick={() => onTrade({ type: 'buy' })}>+ Buy</button></div>;

  return (
    <div className="pf-list">
      <div className="pf-list-head pf-cols-pos">
        <Head k="symbol">Holding</Head>
        <span className="pf-num pf-hide-m">Shares</span>
        <span className="pf-num pf-hide-m">Avg cost</span>
        <span className="pf-num">Price</span>
        <Head k="day" className="pf-num pf-hide-m">Day</Head>
        <Head k="value" className="pf-num">Value</Head>
        <Head k="weight" className="pf-num pf-hide-m">Weight</Head>
        <Head k="gain" className="pf-num">Gain</Head>
      </div>
      {sorted.map(p => {
        const i = p.instrument;
        const isOpen = open === i.id;
        return (
          <div key={i.id} className="pf-row">
            <button className="pf-row-main pf-cols-pos" aria-expanded={isOpen} onClick={() => setOpen(isOpen ? null : i.id)}>
              <span className="pf-cell">
                <span className="pf-sym">{i.symbol}{i.type === 'etf' && <span className="pf-chip">ETF</span>}{i.priceSource === 'manual' && <span className="pf-chip warn" title="No automatic price source: the price is entered by hand">manual</span>}</span>
                <span className="pf-sub">{i.name}</span>
              </span>
              <span className="pf-num pf-hide-m">{qty(p.quantity)}</span>
              <span className="pf-num pf-hide-m">{price(p.avgCost, i.currency)}</span>
              <span className="pf-num">{price(i.lastPrice, i.currency)}<span className="pf-sub"><Delta percentOnly percent={p.dayChangePct} /></span></span>
              <span className="pf-num pf-hide-m"><Delta value={p.dayChange} currency={cur} /></span>
              <span className="pf-num">{money(p.marketValue, cur)}<span className="pf-sub">{qty(p.quantity)} sh</span></span>
              <span className="pf-num pf-hide-m">
                <span className="pf-weight"><i style={{ width: `${Math.max(2, ((p.weight ?? 0) / top) * 44)}px` }} />{p.weight === null ? '—' : `${p.weight.toFixed(1)}%`}</span>
              </span>
              <span className="pf-num"><Delta value={p.gain} currency={cur} /><span className="pf-sub"><Delta percentOnly percent={p.gainPct} /></span></span>
            </button>
            {isOpen && <PositionDetail position={p} currency={cur} onTrade={onTrade} onChanged={onChanged} />}
          </div>
        );
      })}
    </div>
  );
}

function PositionDetail({ position: p, currency, onTrade, onChanged }: {
  position: PortfolioPositionDto; currency: string; onTrade: (d: TxDraft) => void; onChanged: () => void;
}) {
  const i = p.instrument;
  const [detail, setDetail] = useState<InstrumentDetailDto | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let live = true;
    api.getInstrument(i.symbol).then(d => { if (live) setDetail(d); }).catch(() => { if (live) setFailed(true); });
    return () => { live = false; };
  }, [i.symbol, i.lastPrice]);

  const setPrice = async () => {
    const text = window.prompt(`Price of ${i.symbol} today, in ${i.currency}`, i.lastPrice?.toString() ?? '');
    if (!text) return;
    const v = Number(text.replace(',', '.'));
    if (!Number.isFinite(v) || v <= 0) { window.alert('That is not a price.'); return; }
    try { await api.setInstrumentPrice(i.symbol, v); onChanged(); } catch (e) { window.alert(apiError(e)); }
  };

  return (
    <div className="pf-expand">
      <div className="pf-expand-head">
        <div className="pf-facts">
          <span>{[i.exchange, i.type === 'etf' ? 'ETF' : i.sector].filter(Boolean).join(' · ') || 'Stock'}</span>
          <span>Cost <b>{money(p.costBasis, currency)}</b></span>
          {detail?.high52 != null && <span>52-week <b>{price(detail.low52, i.currency)} – {price(detail.high52, i.currency)}</b></span>}
          {p.realized !== 0 && <span>Realised so far <b>{money(p.realized, currency, { sign: true })}</b></span>}
          <span>Price from <b>{dateLabel(i.lastPriceDate)}</b>{i.lastPriceSource === 'manual' ? ' (entered by hand)' : ''}</span>
        </div>
        <div style={{ display: 'flex', gap: 8 }}>
          {i.priceSource === 'manual' && <button className="btn btn-sm" onClick={setPrice}>Set price</button>}
          <button className="btn btn-sm" onClick={() => onTrade({ type: 'buy', symbol: i.symbol })}>Buy more</button>
          <button className="btn btn-sm" onClick={() => onTrade({ type: 'sell', symbol: i.symbol, quantity: p.quantity, price: i.lastPrice ?? undefined })}>Sell</button>
        </div>
      </div>
      {i.syncError && <div className="pf-warning">Price data: {i.syncError}</div>}
      {failed ? <div className="pf-note">Could not load the price history.</div>
        : detail ? <PriceChart detail={detail} avgCost={p.avgCost} />
        : <div className="pf-chart pf-chart-empty">Loading…</div>}
      {detail && detail.closes.length >= 2 && (
        <div className="pf-legend">
          <span><i className="pf-key" style={{ background: 'var(--pf-s1)' }} />Daily close</span>
          <span>▲ your buys</span><span>▽ your sells</span>
        </div>
      )}
      <div className="pf-table-wrap">
        <table className="pf-table">
          <thead><tr><th>Lot bought</th><th>Shares</th><th>Cost / share</th><th>Cost</th><th>Value</th><th>Gain</th><th>Held</th><th></th></tr></thead>
          <tbody>
            {p.lots.map(l => (
              <tr key={l.buyId}>
                <td>{dateLabel(l.date)}{l.splitFactor !== 1 && <span className="pf-chip" style={{ marginLeft: 6 }} title={`Bought as ${qty(l.boughtQuantity / l.splitFactor)} shares; one of those is ${qty(l.splitFactor)} today`}>split ×{qty(l.splitFactor)}</span>}
                  {l.note && <span className="pf-sub" title={l.note} style={{ maxWidth: 260 }}>{l.note}</span>}</td>
                <td>{qty(l.quantity)}</td><td>{price(l.price, i.currency)}</td><td>{money(l.costBasis, currency)}</td>
                <td>{money(l.marketValue, currency)}</td>
                <td><Delta value={l.gain} percent={l.gainPct} currency={currency} /></td>
                <td>{heldFor(l.daysHeld)}</td>
                <td><button className="pf-link" onClick={() => onTrade({ type: 'sell', symbol: i.symbol, quantity: l.quantity, price: i.lastPrice ?? undefined, lotId: l.buyId })}>Sell lot</button></td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

// ─── Closed lots ───

export function ClosedView({ data }: { data: PortfolioDto }) {
  const cur = data.summary.baseCurrency;
  const years = useMemo(() => [...new Set(data.closed.map(c => c.sellDate.slice(0, 4)))].sort().reverse(), [data.closed]);
  const [year, setYear] = useState<string>('all');
  const rows = year === 'all' ? data.closed : data.closed.filter(c => c.sellDate.startsWith(year));
  if (data.closed.length === 0) return <div className="pf-empty"><b>Nothing sold yet</b><span>Every sale shows up here against the buy it closed.</span></div>;

  const gain = rows.reduce((a, c) => a + c.gain, 0);
  const wins = rows.filter(c => c.gain > 0).length;
  const judged = rows.filter(c => c.sinceSold !== null);
  const since = judged.reduce((a, c) => a + (c.sinceSold ?? 0), 0);

  return <>
    <div className="pf-filters">
      <div className="pf-seg" role="group" aria-label="Year sold">
        <button className={year === 'all' ? 'on' : ''} onClick={() => setYear('all')}>All</button>
        {years.map(y => <button key={y} className={year === y ? 'on' : ''} onClick={() => setYear(y)}>{y}</button>)}
      </div>
    </div>
    <div className="pf-card">
      <div className="pf-perf-stats" style={{ margin: 0 }}>
        <span><b><Delta value={gain} currency={cur} /></b>realised</span>
        <span><b>{wins} of {rows.length}</b>lots sold at a gain</span>
        {judged.length > 0 && (
          <span title="Price now against the price sold at, on the same shares">
            <b>{money(Math.abs(since), cur)}</b>{since > 0 ? 'more had everything sold been kept' : 'saved by having sold'}
          </span>
        )}
      </div>
    </div>
    <div className="pf-list">
      <div className="pf-list-head pf-cols-closed">
        <span>Sold</span><span className="pf-num pf-hide-m">Shares</span><span className="pf-hide-m">Bought</span><span>Sale</span>
        <span className="pf-num pf-hide-m">Held</span><span className="pf-num">Gain</span><span className="pf-num">Since the sale</span>
      </div>
      {rows.map(c => {
        const moved = c.sinceSoldPct;
        return (
          <div key={`${c.sellId}-${c.buyId}`} className="pf-row">
            <div className="pf-row-main static pf-cols-closed">
              <span className="pf-cell"><span className="pf-sym">{c.symbol}</span><span className="pf-sub">{c.name}</span></span>
              <span className="pf-num pf-hide-m">{qty(c.quantity)}</span>
              <span className="pf-cell pf-hide-m">{dateLabel(c.buyDate)}<span className="pf-sub">at {price(c.buyPrice, c.currency)}</span></span>
              <span className="pf-cell">{dateLabel(c.sellDate)}<span className="pf-sub">{qty(c.quantity)} at {price(c.sellPrice, c.currency)}</span></span>
              <span className="pf-num pf-hide-m">{heldFor(c.daysHeld)}</span>
              <span className="pf-num"><Delta value={c.gain} currency={cur} /><span className="pf-sub"><Delta percentOnly percent={c.gainPct} /></span></span>
              <span className="pf-num">
                {moved === null || c.sinceSold === null ? <span className="pf-flat">no price now</span> : <>
                  <span className={`pf-chip ${Math.abs(moved) < 3 ? '' : moved > 0 ? 'warn' : 'good'}`}>{Math.abs(moved) < 3 ? 'About flat' : moved > 0 ? 'Rose after' : 'Fell after'}</span>
                  <span className="pf-sub">{price(c.priceNow, c.currency)} now, {pct(moved)} · {money(c.sinceSold, cur, { sign: true })}</span>
                </>}
              </span>
            </div>
          </div>
        );
      })}
    </div>
  </>;
}

// ─── Transactions ───

const TYPE_LABEL: Record<PortfolioTxType, string> = { buy: 'Buy', sell: 'Sell', dividend: 'Dividend', deposit: 'Deposit', withdrawal: 'Withdrawal', fee: 'Fee' };

export function TransactionsView({ data, onEdit, onChanged }: { data: PortfolioDto; onEdit: (d: TxDraft) => void; onChanged: () => void }) {
  const cur = data.summary.baseCurrency;
  const [rows, setRows] = useState<PortfolioTransactionDto[] | null>(null);
  const [filter, setFilter] = useState<'all' | 'notes' | PortfolioTxType>('all');
  const [query, setQuery] = useState('');
  const [shown, setShown] = useState(100);
  useEffect(() => { let live = true; api.getPortfolioTransactions(data.id).then(r => { if (live) setRows(r); }); return () => { live = false; }; }, [data.id]);

  if (rows === null) return <div className="pf-empty">Loading…</div>;
  const types = [...new Set(rows.map(r => r.type))];
  const q = query.trim().toUpperCase();
  const noted = rows.filter(r => r.note).length;
  const filtered = rows.filter(r => (filter === 'all' || (filter === 'notes' ? !!r.note : r.type === filter)) && (!q || (r.symbol ?? '').includes(q) || (r.name ?? '').toUpperCase().includes(q)));

  const remove = async (t: PortfolioTransactionDto) => {
    if (!window.confirm(`Delete this ${TYPE_LABEL[t.type].toLowerCase()}${t.symbol ? ` of ${t.symbol}` : ''} on ${dateLabel(t.date)}?`)) return;
    try { await api.deletePortfolioTransaction(t.id); onChanged(); } catch (e) { window.alert(apiError(e)); }
  };

  return <>
    <div className="pf-filters">
      <div className="pf-seg" role="group" aria-label="Type">
        <button className={filter === 'all' ? 'on' : ''} onClick={() => setFilter('all')}>All</button>
        {types.map(t => <button key={t} className={filter === t ? 'on' : ''} onClick={() => setFilter(t)}>{TYPE_LABEL[t]}</button>)}
        {noted > 0 && <button className={filter === 'notes' ? 'on' : ''} onClick={() => setFilter('notes')} title="Only transactions that carry a note">With a note<span className="pf-count">{noted}</span></button>}
      </div>
      <input className="inline-input" style={{ maxWidth: 180 }} placeholder="Filter by ticker…" value={query} onChange={e => setQuery(e.target.value)} />
      <span className="pf-note">{filtered.length} of {rows.length}</span>
    </div>
    {rows.length === 0 ? <div className="pf-empty"><b>The ledger is empty</b><button className="btn btn-accent" onClick={() => onEdit({ type: 'buy' })}>+ Transaction</button></div> : (
      <div className="pf-list">
        <div className="pf-list-head pf-cols-tx">
          <span>Date</span><span className="pf-hide-m">Type</span><span>What</span><span className="pf-num pf-hide-m">Shares</span>
          <span className="pf-num">Price</span><span className="pf-num">Cash</span><span className="pf-hide-m">Note</span><span></span>
        </div>
        {filtered.slice(0, shown).map(t => (
          <div key={t.id} className="pf-row">
            <div className="pf-row-main static pf-cols-tx">
              <span>{dateLabel(t.date)}</span>
              <span className="pf-hide-m"><span className="pf-chip">{TYPE_LABEL[t.type]}</span></span>
              <span className="pf-cell"><span className="pf-sym">{t.symbol ?? TYPE_LABEL[t.type]}</span><span className="pf-sub">{t.symbol ? <><span className="pf-only-m" style={{ display: 'inline' }}>{TYPE_LABEL[t.type]} · </span>{t.name}</> : ''}</span>
                {filter === 'notes' && t.note && <span className="pf-note2 pf-only-m">{t.note}</span>}</span>
              <span className="pf-num pf-hide-m">{t.quantity ? qty(t.quantity) : ''}{t.splitFactor !== 1 && <span className="pf-sub" title="In today's share count">= {qty(t.quantity * t.splitFactor)} now</span>}</span>
              <span className="pf-num">{t.quantity ? price(t.price, t.currency) : ''}<span className="pf-sub pf-only-m">{t.quantity ? `× ${qty(t.quantity)}` : ''}</span></span>
              <span className="pf-num">{money(t.cashEffect, cur, { sign: true })}</span>
              <span className="pf-cell pf-hide-m"><span className="pf-note2" title={t.note ?? ''}>{t.note}</span></span>
              <span className="pf-num" style={{ display: 'flex', gap: 2 }}>
                <button className="btn btn-ghost btn-sm" title="Edit" onClick={() => onEdit({ id: t.id, type: t.type, symbol: t.symbol, date: t.date, quantity: t.quantity, price: t.price, fees: t.fees, amount: t.amount, lotId: t.lotId, note: t.note })}>✎</button>
                <button className="btn btn-ghost btn-sm pf-hide-m" title="Delete" onClick={() => remove(t)}>✕</button>
              </span>
            </div>
          </div>
        ))}
      </div>
    )}
    {filtered.length > shown && <button className="pf-link" onClick={() => setShown(s => s + 200)}>Show more</button>}
  </>;
}

// ─── Watchlist ───

export function WatchlistView({ onBuy, onCount }: { onBuy: (symbol: string) => void; onCount: (n: number) => void }) {
  const [items, setItems] = useState<WatchlistItemDto[] | null>(null);
  const [editing, setEditing] = useState<WatchlistItemDto | 'new' | null>(null);
  const load = useCallback(async () => { const w = await api.getWatchlist(); setItems(w); onCount(w.length); }, [onCount]);
  useEffect(() => { load(); }, [load]);
  if (items === null) return <div className="pf-empty">Loading…</div>;

  const remove = async (w: WatchlistItemDto) => {
    if (!window.confirm(`Take ${w.title} off the watchlist?`)) return;
    await api.deleteWatchlistItem(w.id); load();
  };

  return <>
    <div className="pf-filters">
      <button className="btn btn-accent btn-sm" onClick={() => setEditing('new')}>+ Add to watchlist</button>
      <span className="pf-note">Things worth buying one day, with the reason. Shared by every portfolio.</span>
    </div>
    {items.length === 0 ? <div className="pf-empty"><b>Nothing on the watchlist</b></div> : (
      <div className="pf-list">
        <div className="pf-list-head pf-cols-watch">
          <span title="Priority">#</span><span>What</span><span className="pf-num">Price</span><span className="pf-num pf-hide-m">Day</span>
          <span>Why</span><span className="pf-num pf-hide-m">Target</span><span></span>
        </div>
        {items.map(w => {
          const i = w.instrument;
          return (
            <div key={w.id} className="pf-row">
              <div className="pf-row-main static pf-cols-watch">
                <span className="pf-flat">{w.priority ?? '·'}</span>
                <span className="pf-cell">
                  <span className="pf-sym">{i ? i.symbol : w.title}{i?.type === 'etf' && <span className="pf-chip">ETF</span>}{w.heldQuantity > 0 && <span className="pf-chip good" title={`${qty(w.heldQuantity)} shares held`}>held</span>}</span>
                  <span className="pf-sub">{i ? i.name : 'An idea, no ticker'}</span>
                </span>
                <span className="pf-num">{i ? price(i.lastPrice, i.currency) : ''}<span className="pf-sub">{i?.lastPriceDate ? dateLabel(i.lastPriceDate, { year: false }) : ''}</span></span>
                <span className="pf-num pf-hide-m">{i ? <Delta percentOnly percent={i.dayChangePct} /> : ''}</span>
                <span className="pf-cell" style={{ whiteSpace: 'normal', fontSize: 13, color: 'var(--text-secondary)' }}>{w.reason}</span>
                <span className="pf-num pf-hide-m">{w.targetPrice ? <>{price(w.targetPrice, i?.currency)}<span className="pf-sub">{w.toTargetPct !== null ? `${pct(w.toTargetPct)} away` : ''}</span></> : ''}</span>
                <span className="pf-num" style={{ display: 'flex', gap: 2, justifyContent: 'flex-end' }}>
                  {i && <button className="btn btn-ghost btn-sm pf-hide-m" title="Record a buy" onClick={() => onBuy(i.symbol)}>Buy</button>}
                  <button className="btn btn-ghost btn-sm" title="Edit" onClick={() => setEditing(w)}>✎</button>
                  <button className="btn btn-ghost btn-sm" title="Remove" onClick={() => remove(w)}>✕</button>
                </span>
              </div>
            </div>
          );
        })}
      </div>
    )}
    {editing && <WatchForm item={editing === 'new' ? null : editing} onClose={() => setEditing(null)} onSaved={() => { setEditing(null); load(); }} />}
  </>;
}

// ─── Forms ───

/** A ticker field that suggests as you type: what is already in the app first, then the price provider's directory. */
function SymbolField({ value, onChange, autoFocus }: { value: string; onChange: (s: string) => void; autoFocus?: boolean }) {
  const [results, setResults] = useState<InstrumentSearchResult[]>([]);
  const [open, setOpen] = useState(false);
  const picked = useRef(value);
  useEffect(() => {
    const q = value.trim();
    if (q.length < 1 || q === picked.current) { setResults([]); return; }
    // The directory lookup is rate-limited server-side; wait for a pause in typing.
    const timer = setTimeout(() => {
      api.searchInstruments(q).then(r => { setResults(r.results); setOpen(true); }).catch(() => setResults([]));
    }, 350);
    return () => clearTimeout(timer);
  }, [value]);
  return <>
    <label>Ticker</label>
    <input type="text" value={value} autoFocus={autoFocus} placeholder="AAPL, VOO, or a company name" autoCapitalize="characters" autoComplete="off"
      onChange={e => onChange(e.target.value)} onBlur={() => setTimeout(() => setOpen(false), 150)} onFocus={() => setOpen(true)} />
    {open && results.length > 0 && (
      <div className="pf-suggest">
        {results.map(r => (
          <button type="button" key={r.symbol} onMouseDown={e => e.preventDefault()}
            onClick={() => { picked.current = r.symbol; onChange(r.symbol); setOpen(false); setResults([]); }}>
            <b>{r.symbol}</b><span>{r.name}{r.type === 'etf' ? ' · ETF' : ''}{r.exchange ? ` · ${r.exchange}` : ''}</span>
          </button>
        ))}
      </div>
    )}
  </>;
}

const num = (text: string): number | null => {
  const t = text.trim().replace(',', '.');
  if (!t) return null;
  const n = Number(t);
  return Number.isFinite(n) ? n : null;
};

export function TransactionForm({ portfolio, draft, onClose, onSaved }: {
  portfolio: PortfolioDto; draft: TxDraft; onClose: () => void; onSaved: () => void;
}) {
  const cur = portfolio.summary.baseCurrency;
  const [type, setType] = useState<PortfolioTxType>(draft.type);
  const [symbol, setSymbol] = useState(draft.symbol ?? '');
  const [date, setDate] = useState(draft.date ?? todayIso());
  const [quantity, setQuantity] = useState(draft.quantity?.toString() ?? '');
  const [priceText, setPriceText] = useState(draft.price?.toString() ?? '');
  const [fees, setFees] = useState(draft.fees ? draft.fees.toString() : '');
  const [amount, setAmount] = useState(draft.amount ? draft.amount.toString() : '');
  const [lotId, setLotId] = useState<string>(draft.lotId ?? '');
  const [note, setNote] = useState(draft.note ?? '');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const trade = type === 'buy' || type === 'sell';
  const needsSymbol = trade || type === 'dividend';
  const position = portfolio.positions.find(p => p.instrument.symbol === symbol.trim().toUpperCase());
  const total = trade && num(quantity) !== null && num(priceText) !== null ? num(quantity)! * num(priceText)! + (type === 'buy' ? 1 : -1) * (num(fees) ?? 0) : null;
  const types: PortfolioTxType[] = portfolio.tracksCash ? ['buy', 'sell', 'dividend', 'deposit', 'withdrawal', 'fee'] : ['buy', 'sell', 'dividend', 'fee'];

  const submit = async () => {
    const body: SavePortfolioTransactionRequest = {
      type, date, symbol: needsSymbol ? symbol.trim().toUpperCase() : null,
      quantity: trade ? num(quantity) : null, price: trade ? num(priceText) : null, fees: trade ? num(fees) : null,
      amount: trade ? null : num(amount), lotId: type === 'sell' && lotId ? lotId : null, note: note.trim() || null,
    };
    setBusy(true); setError(null);
    try {
      if (draft.id) await api.updatePortfolioTransaction(draft.id, body);
      else await api.addPortfolioTransaction(portfolio.id, body);
      onSaved();
    } catch (e) { setError(apiError(e)); setBusy(false); }
  };

  return (
    <div className="modal-overlay" onClick={onClose}>
      <div className="modal pf-modal" onClick={e => e.stopPropagation()}>
        <h2>{draft.id ? 'Edit transaction' : 'New transaction'} · {portfolio.name}</h2>
        <div className="pf-types pf-seg" role="group" aria-label="Type">
          {types.map(t => <button type="button" key={t} className={type === t ? 'on' : ''} aria-pressed={type === t} onClick={() => setType(t)}>{TYPE_LABEL[t]}</button>)}
        </div>

        {needsSymbol && <SymbolField value={symbol} onChange={setSymbol} autoFocus={!draft.symbol} />}
        <div className="form-row">
          <div><label>Date</label><input type="date" value={date} max={todayIso()} onChange={e => setDate(e.target.value)} /></div>
          {trade ? <>
            <div><label>Shares</label><input type="number" min={0} step="any" value={quantity} onChange={e => setQuantity(e.target.value)} placeholder="10" /></div>
            <div><label>Price</label><input type="number" min={0} step="any" value={priceText} onChange={e => setPriceText(e.target.value)} placeholder="123.45" /></div>
          </> : <div><label>Amount ({type === 'dividend' ? (position?.instrument.currency ?? cur) : cur})</label><input type="number" min={0} step="any" value={amount} onChange={e => setAmount(e.target.value)} placeholder="100" /></div>}
        </div>
        {trade && (
          <div className="form-row">
            <div><label>Fees</label><input type="number" min={0} step="any" value={fees} onChange={e => setFees(e.target.value)} placeholder="0" /></div>
            {type === 'sell' && (
              <div style={{ flex: 2 }}>
                <label>Which shares</label>
                <select value={lotId} onChange={e => setLotId(e.target.value)}>
                  <option value="">Oldest first (FIFO)</option>
                  {(position?.lots ?? []).map(l => <option key={l.buyId} value={l.buyId}>{dateLabel(l.date)} · {qty(l.quantity)} at {price(l.price, position!.instrument.currency)}</option>)}
                </select>
              </div>
            )}
          </div>
        )}
        {trade && (
          <div className="pf-total">
            {total !== null && <>{type === 'buy' ? 'Cost' : 'Proceeds'} <b>{money(total, position?.instrument.currency ?? cur)}</b>. </>}
            {type === 'sell' && position && <>You hold <b>{qty(position.quantity)}</b> {position.instrument.symbol}.</>}
            {type === 'sell' && symbol.trim() && !position && <>You hold no {symbol.trim().toUpperCase()} in this portfolio.</>}
            <span> Enter the trade as the broker confirmed it; later splits are applied automatically.</span>
          </div>
        )}
        <label>Note</label>
        <input type="text" value={note} onChange={e => setNote(e.target.value)} placeholder="Optional" />

        {error && <div className="pf-form-error" role="alert">{error}</div>}
        <div className="modal-actions">
          <button type="button" className="btn btn-sm" onClick={onClose}>Cancel</button>
          <button type="button" className="btn btn-sm btn-accent" onClick={submit} disabled={busy}>{busy ? 'Saving…' : draft.id ? 'Save' : `Record ${TYPE_LABEL[type].toLowerCase()}`}</button>
        </div>
      </div>
    </div>
  );
}

export function PortfolioForm({ portfolio, onClose, onSaved }: { portfolio: PortfolioDto | null; onClose: () => void; onSaved: (id: string) => void }) {
  const [name, setName] = useState(portfolio?.name ?? '');
  const [tracksCash, setTracksCash] = useState(portfolio?.tracksCash ?? false);
  const [benchmark, setBenchmark] = useState(portfolio?.benchmark ?? 'VOO');
  const [note, setNote] = useState(portfolio?.note ?? '');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async () => {
    setBusy(true); setError(null);
    try {
      const body = { name: name.trim(), tracksCash, benchmark: benchmark.trim(), note: note.trim() };
      const saved = portfolio ? await api.updatePortfolio(portfolio.id, body) : await api.createPortfolio(body);
      onSaved(saved.id);
    } catch (e) { setError(apiError(e)); setBusy(false); }
  };
  const remove = async () => {
    if (!portfolio) return;
    if (!window.confirm(`Delete "${portfolio.name}" and every transaction in it? This cannot be undone.`)) return;
    try { await api.deletePortfolio(portfolio.id); onSaved(''); } catch (e) { setError(apiError(e)); }
  };

  return (
    <div className="modal-overlay" onClick={onClose}>
      <div className="modal pf-modal" onClick={e => e.stopPropagation()}>
        <h2>{portfolio ? 'Portfolio settings' : 'New portfolio'}</h2>
        <label>Name</label>
        <input type="text" value={name} autoFocus onChange={e => setName(e.target.value)} placeholder="Long term" />
        <label className="pf-check">
          <input type="checkbox" checked={tracksCash} onChange={e => setTracksCash(e.target.checked)} />
          Track cash — I record deposits and withdrawals
        </label>
        <div className="pf-note" style={{ margin: '-8px 0 14px' }}>
          {tracksCash ? 'The ledger keeps a cash balance, and returns are measured on the money deposited.'
            : 'A ledger of trades only: each buy counts as money in and each sale as money out.'}
        </div>
        <label>Compare with</label>
        <input type="text" value={benchmark} onChange={e => setBenchmark(e.target.value)} placeholder="VOO" />
        <label>Note</label>
        <input type="text" value={note} onChange={e => setNote(e.target.value)} placeholder="Optional" />
        {error && <div className="pf-form-error" role="alert">{error}</div>}
        <div className="modal-actions" style={{ justifyContent: 'space-between' }}>
          {portfolio ? <button type="button" className="btn btn-sm btn-danger" onClick={remove}>Delete</button> : <span />}
          <span style={{ display: 'flex', gap: 8 }}>
            <button type="button" className="btn btn-sm" onClick={onClose}>Cancel</button>
            <button type="button" className="btn btn-sm btn-accent" onClick={submit} disabled={busy || !name.trim()}>{busy ? 'Saving…' : 'Save'}</button>
          </span>
        </div>
      </div>
    </div>
  );
}

function WatchForm({ item, onClose, onSaved }: { item: WatchlistItemDto | null; onClose: () => void; onSaved: () => void }) {
  const [symbol, setSymbol] = useState(item?.instrument?.symbol ?? '');
  const [title, setTitle] = useState(item && !item.instrument ? item.title : '');
  const [reason, setReason] = useState(item?.reason ?? '');
  const [priority, setPriority] = useState(item?.priority?.toString() ?? '');
  const [target, setTarget] = useState(item?.targetPrice?.toString() ?? '');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async () => {
    setBusy(true); setError(null);
    const body = { symbol: symbol.trim().toUpperCase(), title: title.trim() || null, reason: reason.trim(), priority: num(priority) ?? 0, targetPrice: num(target) ?? 0 };
    try {
      if (item) await api.updateWatchlistItem(item.id, body); else await api.addWatchlistItem(body);
      onSaved();
    } catch (e) { setError(apiError(e)); setBusy(false); }
  };

  return (
    <div className="modal-overlay" onClick={onClose}>
      <div className="modal pf-modal" onClick={e => e.stopPropagation()}>
        <h2>{item ? 'Edit watchlist item' : 'Add to watchlist'}</h2>
        <SymbolField value={symbol} onChange={setSymbol} autoFocus={!item} />
        {!symbol.trim() && <>
          <label>Or an idea without a ticker</label>
          <input type="text" value={title} onChange={e => setTitle(e.target.value)} placeholder="A fund, a theme…" />
        </>}
        <label>Why</label>
        <textarea rows={3} value={reason} onChange={e => setReason(e.target.value)} placeholder="What would make this worth buying" />
        <div className="form-row">
          <div><label>Priority (1 = first)</label><input type="number" min={0} value={priority} onChange={e => setPriority(e.target.value)} placeholder="—" /></div>
          <div><label>Target price</label><input type="number" min={0} step="any" value={target} onChange={e => setTarget(e.target.value)} placeholder="—" /></div>
        </div>
        {error && <div className="pf-form-error" role="alert">{error}</div>}
        <div className="modal-actions">
          <button type="button" className="btn btn-sm" onClick={onClose}>Cancel</button>
          <button type="button" className="btn btn-sm btn-accent" onClick={submit} disabled={busy || (!symbol.trim() && !title.trim())}>{busy ? 'Saving…' : 'Save'}</button>
        </div>
      </div>
    </div>
  );
}
