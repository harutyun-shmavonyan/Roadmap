import { useCallback, useEffect, useMemo, useState } from 'react';
import type { PortfolioDto, PortfolioListItemDto, PortfolioPerformanceDto, PortfolioSummaryDto, PortfolioRefreshResult } from './types';
import { api } from './api';
import { money, pct, dateLabel, apiError } from './portfolioFormat';
import { PerfChart, PerfLegend, PerfTable, AllocationBars, sliceRange, RANGES, type RangeKey, type PerfMode } from './PortfolioCharts';
import { PositionsView, ClosedView, TransactionsView, WatchlistView, TransactionForm, PortfolioForm, Delta, type TxDraft } from './PortfolioViews';
import './portfolio.css';

/* The Portfolio tab: stocks and ETFs, one ledger per portfolio.

   Everything on screen is computed by the server from the transactions on each read (positions,
   lots, gains, the value series) — this file only chooses what to show. The portfolio in view and
   the sub-view are remembered per device; the range and the chart mode scope the Overview only. */

type View = 'overview' | 'positions' | 'closed' | 'transactions' | 'watchlist';
const VIEWS: { id: View; label: string }[] = [
  { id: 'overview', label: 'Overview' },
  { id: 'positions', label: 'Positions' },
  { id: 'closed', label: 'Closed' },
  { id: 'transactions', label: 'Transactions' },
  { id: 'watchlist', label: 'Watchlist' },
];

const remembered = <T extends string>(key: string, allowed: readonly T[], fallback: T): T => {
  const v = localStorage.getItem(key) as T | null;
  return v && allowed.includes(v) ? v : fallback;
};

export function PortfolioPage() {
  const [list, setList] = useState<PortfolioListItemDto[] | null>(null);
  const [activeId, setActiveId] = useState<string | null>(() => localStorage.getItem('portfolio.active'));
  const [data, setData] = useState<PortfolioDto | null>(null);
  const [perf, setPerf] = useState<PortfolioPerformanceDto | null>(null);
  const [view, setView] = useState<View>(() => remembered('portfolio.view', VIEWS.map(v => v.id), 'overview'));
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [refreshNote, setRefreshNote] = useState<string | null>(null);
  const [txDraft, setTxDraft] = useState<TxDraft | null>(null);
  const [bookForm, setBookForm] = useState<'new' | 'edit' | null>(null);
  const [txKey, setTxKey] = useState(0);
  const [watchCount, setWatchCount] = useState<number | null>(null);
  const [providerOff, setProviderOff] = useState(false);
  const [liveOn, setLiveOn] = useState(false);
  const [sheet, setSheet] = useState<{ missing: string[]; url: string | null }>({ missing: [], url: null });
  // What a refresh says about the price sources, kept so the notices below stay up between refreshes.
  const noteSources = useCallback((r: PortfolioRefreshResult) => {
    setProviderOff(!r.polygonConfigured && !r.liveConfigured);
    setLiveOn(r.liveConfigured);
    setSheet({ missing: r.missingFromSheet ?? [], url: r.priceSheetUrl });
  }, []);

  useEffect(() => { localStorage.setItem('portfolio.view', view); }, [view]);
  useEffect(() => { if (activeId) localStorage.setItem('portfolio.active', activeId); }, [activeId]);

  const load = useCallback(async (preferId?: string | null) => {
    try {
      const all = await api.listPortfolios();
      setList(all);
      const id = all.find(p => p.id === (preferId ?? activeId))?.id ?? all[0]?.id ?? null;
      setActiveId(id);
      if (!id) { setData(null); setPerf(null); return; }
      // The previous render stays up while the new numbers load: no flash, no jump.
      const [d, p] = await Promise.all([api.getPortfolio(id), api.getPortfolioPerformance(id)]);
      setData(d); setPerf(p); setError(null);
    } catch (e) { setError(apiError(e)); }
  }, [activeId]);

  // First paint from what is stored; then ask the server to bring quotes up to date (cheap: it
  // fetches only what is missing) and re-read if anything changed.
  useEffect(() => {
    let live = true;
    (async () => {
      await load();
      try {
        const r = await api.refreshPortfolioPrices();
        if (live) noteSources(r);
        if (live && (r.closesUpdated > 0 || r.liveUpdated > 0)) await load();
      } catch { /* the stored prices are still on screen */ }
    })();
    api.getWatchlist().then(w => { if (live) setWatchCount(w.length); }).catch(() => {});
    return () => { live = false; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // With a live source the tab keeps itself current: once a minute while it is on screen. The
  // server asks the provider only during the session (and once after the close), so this is cheap.
  useEffect(() => {
    if (!liveOn) return;
    const timer = setInterval(async () => {
      if (document.visibilityState !== 'visible') return;
      try {
        const r = await api.refreshPortfolioPrices();
        noteSources(r);
        if (r.liveUpdated > 0 || r.closesUpdated > 0) await load();
      } catch { /* keep what is on screen */ }
    }, 60_000);
    return () => clearInterval(timer);
  }, [liveOn, load, noteSources]);

  const switchTo = (id: string) => { if (id !== activeId) { setData(null); setPerf(null); load(id); } };

  const refresh = async () => {
    setBusy(true); setRefreshNote(null);
    try {
      const r = await api.refreshPortfolioPrices();
      noteSources(r);
      await load();
      const what = r.liveUpdated > 0 ? `${r.liveUpdated} live quotes` : r.closesUpdated > 0 ? `${r.closesUpdated} closes for ${dateLabel(r.closeDate)}` : 'Already up to date';
      setRefreshNote([what, ...r.notes.filter(n => !n.startsWith('Prices are end-of-day'))].join(' · '));
    } catch (e) { setRefreshNote(apiError(e)); }
    finally { setBusy(false); }
  };

  const changed = async () => { setTxKey(k => k + 1); await load(); };

  if (list === null && !error) return <div className="pf-root"><div className="pf-empty">Loading…</div></div>;

  return (
    <div className="pf-root m-shell">
      <div className="pf-header">
        <span className="pf-title">Portfolio</span>
        <div className="pf-books" role="tablist" aria-label="Portfolio">
          {(list ?? []).map(p => (
            <button key={p.id} role="tab" aria-selected={p.id === activeId} className={`pf-book ${p.id === activeId ? 'on' : ''}`}
              onClick={() => switchTo(p.id)}>{p.name}</button>
          ))}
          <button className="pf-book pf-book-add" onClick={() => setBookForm('new')} title="New portfolio">+ New</button>
        </div>
        <div className="pf-header-right">
          {data && <AsOf s={data.summary} />}
          <button className="btn btn-sm" onClick={refresh} disabled={busy} title="Fetch the newest prices">{busy ? 'Refreshing…' : '↻ Refresh'}</button>
          {data && <button className="btn btn-sm" onClick={() => setBookForm('edit')} title="Portfolio settings">Settings</button>}
          {data && <button className="btn btn-accent btn-sm" onClick={() => setTxDraft({ type: 'buy' })}>+ Transaction</button>}
        </div>
      </div>

      <div className="pf-body m-flow">
        <div className="pf-inner">
          {error && <div className="pf-warning">Could not load: {error}</div>}
          {providerOff && (
            <div className="pf-warning">
              Automatic prices are off: the server has no price source (a price sheet, or a Finnhub or Polygon key). What you see is the last price stored for each holding.
            </div>
          )}
          {sheet.missing.length > 0 && (
            <div className="pf-warning">
              Not in the price sheet yet, so without a current price: <b>{sheet.missing.join(', ')}</b>. Add a row for each
              {sheet.url && <> — <a href={sheet.url} target="_blank" rel="noreferrer">open the sheet</a></>}.
            </div>
          )}
          {refreshNote && !providerOff && <div className="pf-note">{refreshNote}</div>}

          {list && list.length === 0 && (
            <div className="pf-empty">
              <b>No portfolio yet</b>
              <span>A portfolio is a ledger of buys and sells; positions, gains and charts are worked out from it.</span>
              <button className="btn btn-accent" onClick={() => setBookForm('new')}>+ New portfolio</button>
            </div>
          )}

          {data && <>
            <Hero data={data} perf={perf} />
            {data.summary.warnings.length > 0 && (
              <div className="pf-warnings">{data.summary.warnings.map((w, i) => <div key={i} className="pf-warning">{w}</div>)}</div>
            )}

            <div className="pf-views">
              <div className="nav-tabs" role="tablist" aria-label="Portfolio view">
                {VIEWS.map(v => (
                  <button key={v.id} role="tab" aria-selected={view === v.id} className={`nav-tab ${view === v.id ? 'active' : ''}`} onClick={() => setView(v.id)}>
                    {v.label}
                    {v.id === 'positions' && <span className="pf-count">{data.positions.length}</span>}
                    {v.id === 'closed' && <span className="pf-count">{data.closed.length}</span>}
                    {v.id === 'watchlist' && watchCount !== null && <span className="pf-count">{watchCount}</span>}
                  </button>
                ))}
              </div>
            </div>

            {view === 'overview' && <Overview data={data} perf={perf} />}
            {view === 'positions' && <PositionsView data={data} onTrade={setTxDraft} onChanged={changed} />}
            {view === 'closed' && <ClosedView data={data} />}
            {view === 'transactions' && <TransactionsView key={txKey} data={data} onEdit={setTxDraft} onChanged={changed} />}
            {view === 'watchlist' && <WatchlistView onBuy={symbol => setTxDraft({ type: 'buy', symbol })} onCount={setWatchCount} />}
          </>}
        </div>
      </div>

      {txDraft && data && (
        <TransactionForm portfolio={data} draft={txDraft} onClose={() => setTxDraft(null)}
          onSaved={async () => { setTxDraft(null); await changed(); }} />
      )}
      {bookForm && (
        <PortfolioForm portfolio={bookForm === 'edit' ? data : null} onClose={() => setBookForm(null)}
          onSaved={async id => { setBookForm(null); setData(null); setPerf(null); await load(id); }} />
      )}
    </div>
  );
}

/** Which day the prices are from, and whether they are a close or live — said plainly, because it changes how to read every number below. */
function AsOf({ s }: { s: PortfolioSummaryDto }) {
  if (!s.pricesAsOf) return <span className="pf-asof">No prices yet</span>;
  if (s.live && s.quotedAt) {
    const t = new Date(s.quotedAt);
    return <span className="pf-asof">Live · <b>{dateLabel(s.pricesAsOf, { year: false })}, {t.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</b></span>;
  }
  return <span className="pf-asof" title="End-of-day prices: the last official close. Live quotes need a live price source.">Close of <b>{dateLabel(s.pricesAsOf)}</b></span>;
}

function Hero({ data, perf }: { data: PortfolioDto; perf: PortfolioPerformanceDto | null }) {
  const s = data.summary;
  const cur = s.baseCurrency;
  const year = perf?.stats.find(x => x.range === '1Y') ?? perf?.stats.find(x => x.range === 'ALL');
  return (
    <div className="pf-hero">
      <div className="pf-hero-main">
        <div className="pf-hero-label">{data.tracksCash ? 'Total value (holdings + cash)' : 'Market value'}</div>
        <div className="pf-hero-value">{money(s.totalValue, cur, { cents: false })}</div>
        {s.dayChange !== null && (
          <div className="pf-hero-sub">
            <Delta value={s.dayChange} percent={s.dayChangePct} currency={cur} chip />
            <span>{s.live ? 'today' : `on ${dateLabel(s.pricesAsOf, { year: false })}`}</span>
          </div>
        )}
      </div>
      <div className="pf-tiles">
        <Tile label="Total gain" value={<Delta value={s.totalGain} currency={cur} />} sub="realised + unrealised" />
        <Tile label="Unrealised" value={<Delta value={s.unrealized} currency={cur} />} sub={`${pct(s.unrealizedPct)} on ${money(s.costBasis, cur, { compact: true })} cost`} />
        <Tile label="Realised" value={<Delta value={s.realized} currency={cur} />} sub={`${data.closed.length} closed lot${data.closed.length === 1 ? '' : 's'}`} />
        {year && year.returnPct !== null && (
          <Tile label={`Return, ${year.range === 'ALL' ? 'all time' : 'last 12 months'}`} value={<Delta percentOnly percent={year.returnPct} />}
            sub={year.benchmarkPct !== null && perf?.benchmark ? `${perf.benchmark} ${pct(year.benchmarkPct)} · time-weighted` : 'time-weighted'} />
        )}
        {s.xirr !== null && <Tile label="Annual return on money" value={<Delta percentOnly percent={s.xirr} />} sub="money-weighted (XIRR)" />}
        {s.cash !== null && <Tile label="Cash" value={money(s.cash, cur)} sub={`${money(s.marketValue, cur, { compact: true })} in holdings`} />}
      </div>
    </div>
  );
}

function Tile({ label, value, sub }: { label: string; value: React.ReactNode; sub?: string }) {
  return (
    <div className="pf-tile">
      <div className="pf-tile-label">{label}</div>
      <div className="pf-tile-value">{value}</div>
      {sub && <div className="pf-tile-sub">{sub}</div>}
    </div>
  );
}

function Overview({ data, perf }: { data: PortfolioDto; perf: PortfolioPerformanceDto | null }) {
  const cur = data.summary.baseCurrency;
  const [range, setRange] = useState<RangeKey>(() => remembered('portfolio.range', RANGES, '1Y'));
  const [mode, setMode] = useState<PerfMode>(() => remembered('portfolio.mode', ['value', 'return'] as const, 'value'));
  const [asTable, setAsTable] = useState(false);
  const [allocBy, setAllocBy] = useState<'byHolding' | 'byType' | 'bySector'>('byHolding');
  useEffect(() => { localStorage.setItem('portfolio.range', range); }, [range]);
  useEffect(() => { localStorage.setItem('portfolio.mode', mode); }, [mode]);

  const rows = useMemo(() => perf ? sliceRange(perf.points, range) : [], [perf, range]);
  const last = rows[rows.length - 1];
  const first = rows[0];
  const estimated = rows.some(r => r.estimated);
  const hasBench = rows.some(r => r.bench !== null);
  // The benchmark may have prices for only the later part of the range. Then the honest comparison
  // is over the days both exist: its own return since then, beside the portfolio's over the same days.
  const benchIdx = rows.findIndex(r => r.bench !== null);
  const sinceBench = benchIdx > 0 && last ? {
    from: rows[benchIdx].date,
    portfolio: ((1 + last.ret / 100) / (1 + rows[benchIdx].ret / 100) - 1) * 100,
    bench: ((1 + (last.bench ?? 0) / 100) / (1 + rows[benchIdx].ret / 100) - 1) * 100,
  } : null;

  const movers = useMemo(() => data.positions.filter(p => p.dayChangePct !== null)
    .sort((a, b) => Math.abs(b.dayChangePct!) - Math.abs(a.dayChangePct!)).slice(0, 6), [data]);
  const byGain = useMemo(() => data.positions.filter(p => p.gain !== null).sort((a, b) => b.gain! - a.gain!), [data]);
  const leaders = byGain.slice(0, 3);
  const laggards = byGain.slice(-3).reverse().filter(p => !leaders.includes(p));

  return <>
    <div className="pf-filters">
      <div className="pf-seg" role="group" aria-label="Range">
        {RANGES.map(r => <button key={r} className={range === r ? 'on' : ''} aria-pressed={range === r} onClick={() => setRange(r)}>{r === 'ALL' ? 'All' : r}</button>)}
      </div>
      <div className="pf-seg" role="group" aria-label="Measure">
        <button className={mode === 'value' ? 'on' : ''} aria-pressed={mode === 'value'} onClick={() => setMode('value')}>Value</button>
        <button className={mode === 'return' ? 'on' : ''} aria-pressed={mode === 'return'} onClick={() => setMode('return')}>Return %</button>
      </div>
      <div className="pf-seg" role="group" aria-label="Show as">
        <button className={!asTable ? 'on' : ''} aria-pressed={!asTable} onClick={() => setAsTable(false)}>Chart</button>
        <button className={asTable ? 'on' : ''} aria-pressed={asTable} onClick={() => setAsTable(true)}>Table</button>
      </div>
    </div>

    <div className="pf-card">
      <div className="pf-card-head">
        <span className="pf-card-title">{mode === 'value' ? 'Value and money put in' : `Return${perf?.benchmark ? ` against ${perf.benchmark}` : ''}`}</span>
        {first && last && <span className="pf-card-sub">{dateLabel(first.date)} – {dateLabel(last.date)}</span>}
      </div>
      {!perf ? <div className="pf-chart pf-chart-empty">Loading…</div> : rows.length < 2 ? <div className="pf-chart pf-chart-empty">Nothing to draw yet — record a first transaction.</div> : <>
        <div className="pf-perf-stats">
          <span><b>{pct(last.ret)}</b>return (time-weighted)</span>
          {hasBench && !sinceBench && <span><b>{pct(last.bench)}</b>{perf.benchmark}</span>}
          <span><b>{money(last.gain - first.gain, cur, { sign: true })}</b>gain in the period</span>
          {sinceBench && (
            <span>Since {dateLabel(sinceBench.from)}, where {perf.benchmark} prices begin: <b>{pct(sinceBench.portfolio)}</b>portfolio <b style={{ marginLeft: 8 }}>{pct(sinceBench.bench)}</b>{perf.benchmark}</span>
          )}
        </div>
        {asTable ? <PerfTable rows={rows} currency={cur} benchmark={perf.benchmark} /> : <>
          <PerfLegend mode={mode} benchmark={perf.benchmark} hasBench={hasBench} estimated={estimated} />
          <PerfChart rows={rows} mode={mode} currency={cur} benchmark={perf.benchmark} />
        </>}
        {estimated && (
          <div className="pf-note" style={{ marginTop: 8 }}>
            Stored daily prices begin {perf.pricedFrom ? dateLabel(perf.pricedFrom) : 'later'}. Before that the value is drawn between the prices you
            traded at, so the shape is approximate and the return over that stretch is rough.
          </div>
        )}
        {mode === 'return' && hasBench && (
          <div className="pf-note" style={{ marginTop: 6 }}>
            Time-weighted return ignores when money went in or out, which is what makes it comparable with {perf.benchmark}.
            Both are price returns: dividends are in neither unless you record them.
          </div>
        )}
      </>}
    </div>

    <div className="pf-grid2">
      <div className="pf-card">
        <div className="pf-card-head">
          <span className="pf-card-title">Allocation</span>
          <div className="pf-seg" role="group" aria-label="Group by">
            <button className={allocBy === 'byHolding' ? 'on' : ''} onClick={() => setAllocBy('byHolding')}>Holdings</button>
            <button className={allocBy === 'byType' ? 'on' : ''} onClick={() => setAllocBy('byType')}>Stock / ETF</button>
            <button className={allocBy === 'bySector' ? 'on' : ''} onClick={() => setAllocBy('bySector')}>Industry</button>
          </div>
        </div>
        <AllocationBars slices={data.allocation[allocBy]} currency={cur} />
        {allocBy === 'byHolding' && data.allocation.byHolding.length >= 3 && (
          <div className="pf-note" style={{ marginTop: 10 }}>
            Top 3 are {data.allocation.byHolding.slice(0, 3).reduce((a, s) => a + s.weight, 0).toFixed(0)}% of the portfolio
            {data.allocation.byHolding.length >= 10 ? `, top 10 are ${data.allocation.byHolding.slice(0, 10).reduce((a, s) => a + s.weight, 0).toFixed(0)}%` : ''}.
          </div>
        )}
      </div>

      <div style={{ display: 'grid', gap: 16 }}>
        <div className="pf-card">
          <div className="pf-card-head">
            <span className="pf-card-title">Biggest moves</span>
            <span className="pf-card-sub">{data.summary.live ? 'today' : `on ${dateLabel(data.summary.pricesAsOf, { year: false })}`}</span>
          </div>
          {movers.length === 0 ? <div className="pf-note">No day change to show yet.</div> : (
            <div className="pf-movers">
              {movers.map(p => (
                <div key={p.instrument.id} className="pf-mover">
                  <b>{p.instrument.symbol}</b><span>{p.instrument.name}</span>
                  <Delta percentOnly percent={p.dayChangePct} />
                  <span className="pf-num" style={{ minWidth: 70 }}>{money(p.dayChange, cur, { sign: true })}</span>
                </div>
              ))}
            </div>
          )}
        </div>

        <div className="pf-card">
          <div className="pf-card-head"><span className="pf-card-title">Carrying the portfolio, and dragging it</span><span className="pf-card-sub">unrealised</span></div>
          <div className="pf-movers">
            {[...leaders, ...laggards].map(p => (
              <div key={p.instrument.id} className="pf-mover">
                <b>{p.instrument.symbol}</b><span>{p.instrument.name}</span>
                <Delta percentOnly percent={p.gainPct} />
                <span className="pf-num" style={{ minWidth: 70 }}>{money(p.gain, cur, { sign: true })}</span>
              </div>
            ))}
          </div>
        </div>

        {data.byYear.length > 0 && (
          <div className="pf-card">
            <div className="pf-card-head"><span className="pf-card-title">By year</span></div>
            <div className="pf-table-wrap">
              <table className="pf-table">
                <thead><tr><th>Year</th><th>Bought</th><th>Sold</th><th>Realised</th>{data.byYear.some(y => y.dividends !== 0) && <th>Dividends</th>}</tr></thead>
                <tbody>
                  {data.byYear.map(y => (
                    <tr key={y.year}>
                      <td>{y.year}</td><td>{money(y.bought, cur, { cents: false })}</td><td>{money(y.sold, cur, { cents: false })}</td>
                      <td><Delta value={y.realized} currency={cur} /></td>
                      {data.byYear.some(x => x.dividends !== 0) && <td>{money(y.dividends, cur)}</td>}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        )}
      </div>
    </div>
  </>;
}
