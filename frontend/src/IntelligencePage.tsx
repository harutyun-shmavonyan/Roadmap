import { useEffect, useState } from 'react';
import { api } from './api';
import type { PortfolioDto, PortfolioListItemDto, AllocationSlice } from './types';
import './intelligence.css';

type Src = { title:string; url:string; date:string };
type Dcf = { cashPerShare:number; growth:number; terminal:number; discount:number };
type Idea = {
  symbol:string; action:string; priority:string; change:string; thesis:string; bearCase:string;
  invalidation:string; catalyst:string; horizon:string; sources:Src[]; fundamentals?:string;
  expectations?:string; funding?:string; targetPct?:number; currency?:string; referencePrice?:number;
  priceDate?:string; dcf?:Dcf; value?:{currency:string; bear:number; base:number; bull:number; method:string};
};
type Decision = {id:string; briefId:string; symbol:string; choice:string; note:string; created:string};
type Entry = {id:string; day:string; headline:string; published:string};
type History = {history:Entry[]; events:Decision[]};
type Detail = {brief:{ id:string; portfolioId:string; published:string;
  snapshot:{holdings:{symbol:string; quantity:number; weight:number|null; currency:string; price:number|null; priceDate:string|null}[]};
  report:{day:string; headline:string; summary:string; macro:string; risk:string; warnings:string[]; calls:Idea[]; sources:Src[]};
}; decisions:Decision[]};
type Metrics = { pairs:{a:string;b:string;r:number;count:number}[]; candidates:number;
  measured:{id:string;day:string;symbol:string;action:string;bench:string;first:string;last:string;days:number;stock:number;index:number;edge:number}[] };
const tabs = ['Briefing','Holdings','Opportunities','Risk','Allocation','Journal','Performance'] as const;
type Tab = typeof tabs[number];
const number = (v?:number|null) => v == null ? '—' : v.toLocaleString('en-US',{ maximumFractionDigits:2 });
const pct = (v?:number|null) => v == null ? '—' : number(v)+'%';
const sign = (v:number) => (v>0?'+':'')+number(v);
const time = (t:string) => new Date(t).toLocaleString('en-GB',{dateStyle:'medium',timeStyle:'short'});
const ymd = () => new Date(Date.now()+4*3600000).toISOString().slice(0,10);
async function call<T>(path:string, body?:unknown):Promise<T> {
  const r = await fetch('/api/research/'+path,{cache:'no-store',...(body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{})});
  if (r.status===401) window.location.reload();
  if (!r.ok) throw new Error('Roadmap could not complete the request ('+r.status+').');
  return r.json();
}
function Sources({items}:{items:Src[]}) {
  return items.length ? <div className="ir-sources">{items.map((s,i)=><a key={i} target="_blank" rel="noopener noreferrer" href={s.url}>{s.title} ↗ <small>{s.date}</small></a>)}</div> : null;
}
function Bars({list}:{list:AllocationSlice[]}) {
  return <>{list.map(s=><div className="ir-bar" key={s.key}><span>{s.label}</span><i><b style={{width:Math.min(100,Math.max(0,s.weight))+'%'}}/></i><strong>{pct(s.weight)}</strong></div>)}</>;
}
function DcfLab({model,price,currency}:{model:Dcf;price?:number|null;currency:string}) {
  const [g,setG]=useState(model.growth), [d,setD]=useState(model.discount);
  function value(growth:number,discount:number) {
    let cash=model.cashPerShare, pv=0, div=1;
    for (let i=0;i<5;i++) { cash*=1+growth/100; div*=1+discount/100; pv+=cash/div; }
    return pv+cash*(100+model.terminal)/(discount-model.terminal)/div;
  }
  let lo=-90,hi=100;
  const bounded=price!=null && value(lo,d)<=price && price<=value(hi,d);
  if (bounded && price!=null) for(let i=0;i<45;i++) {const mid=(lo+hi)/2; if(value(mid,d)<price)lo=mid;else hi=mid;}
  return <section className="ir-panel">
    <div className="ir-spread"><h3>Five-year discounted cash flow</h3><button onClick={()=>{setG(model.growth);setD(model.discount)}}>Reset</button></div>
    <p>Annual free cash flow to equity per share of {number(model.cashPerShare)} {currency} with {pct(model.terminal)} perpetual growth.</p>
    <div className="ir-grid">
      <label>Annual growth · {pct(g)}<input type="range" min={Math.min(-15,model.growth)} max={Math.max(40,model.growth)} step=".1" value={g} onChange={e=>setG(+e.target.value)}/></label>
      <label>Discount rate · {pct(d)}<input type="range" min={Math.max(1,model.terminal+.5)} max={Math.max(25,model.discount)} step=".1" value={d} onChange={e=>setD(+e.target.value)}/></label>
      <div><small>Model value per share</small><h2>{number(value(g,d))} {currency}</h2></div>
      <div><small>Growth implied by the reference price</small><h2>{bounded?pct(lo):'Outside model range'}</h2></div>
    </div>
    <small>Changing assumptions here leaves the original report intact.</small>
  </section>;
}
function Dossier({idea:c,data,save}:{idea:Idea;data:Detail;save:(d:Decision)=>void}) {
  const h=data.brief.snapshot.holdings.find(x=>x.symbol===c.symbol);
  const ref=h?.price??c.referencePrice, v=c.value;
  const [choice,choose]=useState(''),[note,write]=useState(''),[busy,setBusy]=useState(false),[err,error]=useState('');
  const events=data.decisions.filter(d=>d.symbol===c.symbol);
  async function log(){
    setBusy(true);error('');
    try {
      const id=data.brief.id;
      const d=await call<Decision>(data.brief.portfolioId+'/'+id+'/decision/'+encodeURIComponent(c.symbol),{choice,note});
      save(d);choose('');write('');
    }catch{error('Decision could not be confirmed. Refresh before retrying.')}finally{setBusy(false)}
  }
  return <article className="ir-stack">
    <div className="ir-spread"><h2>{c.symbol} <span className={'ir-tag '+c.action}>{c.action}</span></h2><small>{c.horizon} · {data.brief.report.day}</small></div>
    <div className="ir-grid">{[['What changed',c.change],['Investment thesis',c.thesis],['Financial position',c.fundamentals],['Market expectations',c.expectations],
      ['Strongest objection',c.bearCase],['What would invalidate it',c.invalidation],['Next catalyst',c.catalyst],['Funding and alternatives',c.funding]]
      .map(([title,body])=>body?<section className="ir-panel" key={title}><h3>{title}</h3><p>{body}</p></section>:null)}</div>
    {v && <section className="ir-panel"><h3>Valuation · {v.currency} per share</h3>
      <div className="ir-grid">{[['Reference',ref],['Bear',v.bear],['Base',v.base],['Bull',v.bull]].map(([t,n])=>
        <div key={t}><small>{t}</small><h2>{number(n as number)}</h2>{t==='Reference'?<small>{h?.priceDate??c.priceDate}</small>:ref?<small>{sign(((n as number)/ref-1)*100)}%</small>:null}</div>)}</div>
      <p>{v.method}</p></section>}
    {v && c.dcf && <DcfLab model={c.dcf} price={ref} currency={v.currency}/>}
    <Sources items={c.sources}/>
    <section className="ir-panel"><h3>Your decision</h3><small>Journal entry only. This never places a trade or changes your portfolio.</small>
      {events.map(d=><p key={d.id}><b>{d.choice}</b> · {time(d.created)} {d.note}</p>)}
      <div className="ir-spread"><select aria-label="Decision" disabled={busy} value={choice} onChange={e=>choose(e.target.value)}>
        <option value="">Choose a decision</option>{['accept','reject','watch','reassess'].map(x=><option key={x} value={x}>{x[0].toUpperCase()+x.slice(1)}</option>)}</select>
        <input aria-label="Decision note" maxLength={2000} placeholder="Reason (optional)" disabled={busy} value={note} onChange={e=>write(e.target.value)}/>
        <button className="ir-primary" disabled={!choice||busy} onClick={log}>Save decision</button></div>
      {err&&<p role="alert">{err}</p>}</section>
  </article>;
}

function Risk({book,m}:{book:PortfolioDto;m?:Metrics}) {
  const [sector,pick]=useState(''), [shock,move]=useState(-20);
  const slices=book.allocation.bySector;
  const value=sector?slices.find(x=>x.key===sector)?.value:book.summary.marketValue;
  const impact=(value??0)*shock/100;
  return <div className="ir-stack">
    <div className="ir-grid">
      <section className="ir-panel"><h3>Sector exposure</h3><Bars list={slices}/></section>
      <section className="ir-panel"><h3>Currency exposure</h3><Bars list={book.allocation.byCurrency}/></section>
    </div>
    <section className="ir-panel">
      <h3>Stress test</h3><div className="ir-grid">
        <label>Exposure<select value={sector} onChange={e=>pick(e.target.value)}><option value="">All priced holdings</option>
          {slices.map(s=><option key={s.key} value={s.key}>{s.label}</option>)}</select></label>
        <label>Price shock · {sign(shock)}%<input type="range" min="-60" max="40" value={shock} onChange={e=>move(+e.target.value)}/></label>
        <div><small>Estimated value change</small><h2>{sign(impact)} {book.baseCurrency}</h2></div>
        <div><small>After shock</small><h2>{number(book.summary.totalValue+impact)} {book.baseCurrency}</h2></div>
      </div><small>Illustration using the current ledger. Cash, exchange rates and other sectors stay fixed. Missing quotes are excluded.</small>
    </section>
    <section className="ir-panel"><h3>Holdings moving together</h3>
      <small>Local price returns for the largest 20 holdings, using 30–60 shared intervals in the last 120 days. Sorted by absolute correlation.</small>
      {!m?<p>Loading correlations…</p>:!m.pairs.length?<p>Not enough matching price history yet.</p>:
        <div className="ir-pairs">{m.pairs.map(x=><div key={x.a+'/'+x.b}><b>{x.a} / {x.b}</b> <span>{x.r.toFixed(2)}</span><small>{x.count} intervals</small></div>)}</div>}
    </section>
  </div>;
}

function Outcomes({m,events,open}:{m?:Metrics;events:Decision[];open:(id:string,s:string)=>void}) {
  const [days,change]=useState(30),[filter,set]=useState('all');
  if(!m)return <p>Loading comparisons…</p>;
  const results=m.measured.filter(r=>r.days===days && (filter==='all' ||
    events.find(d=>d.symbol===r.symbol && d.briefId===r.id)?.choice===filter));
  const hits=results.filter(r=>r.edge>0).length;
  return <section className="ir-panel">
    <div className="ir-spread"><h3>Recommendation outcomes</h3>
      <select aria-label="Evaluation period" value={days} onChange={e=>change(+e.target.value)}>{[30,90,180,365].map(x=><option key={x} value={x}>{x} days</option>)}</select>
      <select aria-label="Filter by decision" value={filter} onChange={e=>set(e.target.value)}><option value="all">All calls</option><option value="accept">Accepted</option><option value="reject">Rejected</option><option value="watch">Watching</option><option value="reassess">Reassess</option></select></div>
    <div className="ir-grid"><div><small>Scored in selection</small><h2>{results.length}</h2></div>
      <div><small>Favorable calls</small><h2>{results.length?pct(100*hits/results.length):'—'}</h2></div>
      <div><small>Mean advantage</small><h2>{results.length?sign(results.reduce((sum,r)=>sum+r.edge,0)/results.length)+' pp':'—'}</h2></div></div>
    {!results.length && <p>No matching outcomes yet. {m.candidates} directional calls are in the evaluation window.</p>}
    {results.map(r=><button key={r.id+r.symbol} className="ir-row" onClick={()=>open(r.id,r.symbol)}>
      <strong>{r.symbol}</strong><span className={'ir-tag '+r.action}>{r.action}</span><span>{r.first} – {r.last} · {pct(r.stock)} vs {r.bench} {pct(r.index)}</span><b>{sign(r.edge)} pp</b>
    </button>)}
    <small>Up to 300 calls over 400 days. Each comparison starts at the first common close after publication. Both endpoints require same-currency prices within 7 days. Positive means the stock beat its benchmark for buy/add or lagged for trim/exit. Price returns exclude dividends, fees and taxes. Repeated calls can overlap. Decision filters use your latest recorded choices from the last 500 events.</small>
    <a href="#/portfolio">View actual portfolio returns ↗</a>
  </section>;
}

export function IntelligencePage() {
  const [books,setBooks]=useState<PortfolioListItemDto[]>(),[id,setId]=useState(''),[tick,reload]=useState(0),[error,fail]=useState('');
  useEffect(()=>{
    let live=true;
    fail('');
    api.listPortfolios().then(b=>{if(live){setBooks(b);setId(prev=>b.find(x=>x.id===prev)?.id??b[0]?.id??'')}})
      .catch(()=>{if(live)fail('Could not load portfolios.')});
    return ()=>{live=false};
  },[tick]);
  return <div className="ir-root m-shell">
    <div className="ir-top"><h1>Portfolio Intelligence</h1>
      {books&&books.length>0&&<select aria-label="Portfolio" value={id} onChange={e=>setId(e.target.value)}>
        {books.map(b=><option key={b.id} value={b.id}>{b.name}</option>)}</select>}
      <button onClick={()=>reload(tick+1)}>Refresh</button>
    </div>
    {error?<p className="ir-warn" role="alert">{error}</p>:!books?<p>Loading portfolios…</p>:!id?<div className="ir-body"><section className="ir-panel">
      <h2>Start with a portfolio</h2><p>Add holdings in Portfolio to see exposure, research and investment decisions here.</p>
      <a href="#/portfolio">Open Portfolio →</a></section></div>:<Workspace key={id+tick} id={id}/>}
  </div>;
}
function Workspace({id}:{id:string}) {
  const [tab,setTab]=useState<Tab>('Briefing'),[book,setBook]=useState<PortfolioDto>(),[history,setHistory]=useState<History>();
  const [data,setData]=useState<Detail>(),[metrics,setMetrics]=useState<Metrics>(),[metricError,warn]=useState('');
  const [focus,setFocus]=useState(''),[selected,select]=useState(''),[err,fail]=useState(''),[loading,setLoading]=useState(false);
  const [more,setMore]=useState(false),[paging,setPaging]=useState(false);
  useEffect(()=>{
    let live=true;
    Promise.all([api.getPortfolio(id),call<History>(id+'/')]).then(([p,h])=>{
      if(live){setBook(p);setHistory(h);setMore(h.history.length===50);select(h.history[0]?.id??'')}
    }).catch(()=>{if(live)fail('Could not load research. Refresh to retry.')});
    call<Metrics>(id+'/metrics').then(m=>{if(live)setMetrics(m)}).catch(()=>{if(live)warn('Price comparisons unavailable. Refresh to retry.')});
    return ()=>{live=false};
  },[id]);
  useEffect(()=>{
    if (!selected) return;
    let live=true; setLoading(true);fail('');
    call<Detail>(id+'/'+selected).then(d=>{if(live)setData(d)}).catch(()=>{if(live)fail('Could not open this report. Refresh to retry.')})
      .finally(()=>{if(live)setLoading(false)});
    return ()=>{live=false};
  },[id,selected]);
  useEffect(()=>{document.querySelector('.ir-root')?.scrollTo(0,0)},[focus,tab,selected]);
  if(err)return <p role="alert" className="ir-warn">{err}</p>;
  if(!book||!history)return <div className="ir-body">Loading research…</div>;
  const latest=history.history[0]?.id, detail=data?.brief.id===selected?data:undefined;
  const report=detail?.brief.report, snapshot=detail?.brief.snapshot.holdings??[];
  const historical=!!selected && selected!==latest;
  const coverage=book.positions.length;
  const changed=!!report&&(snapshot.length!==coverage || snapshot.some(h=>!book.positions.some(p=>p.instrument.symbol===h.symbol&&p.quantity===h.quantity)));
  const order:Record<string,number>={high:0,normal:1,low:2};
  const calls=[...(report?.calls??[])].sort((a,b)=>order[a.priority]-order[b.priority]);
  const ideas=calls.filter(c=>!snapshot.some(h=>h.symbol===c.symbol));
  const idea=calls.find(c=>c.symbol===focus);
  function open(reportId:string,symbol=''){select(reportId);setFocus(symbol);setTab('Briefing')}
  function saved(d:Decision){
    setData(old=>old?.brief.id===d.briefId?{...old,decisions:[d,...old.decisions]}:old);
    setHistory(old=>old&&{...old,events:[d,...old.events]});
  }
  function row(c:Idea){
    const decision=detail?.decisions.find(d=>d.symbol===c.symbol);
    return <button key={c.symbol} className="ir-row" onClick={()=>setFocus(c.symbol)}>
      <strong>{c.symbol}</strong><span className={'ir-tag '+c.action}>{c.action}</span><span>{c.change}</span>
      <small>{decision?.choice??c.priority+' priority'} ›</small></button>;
  }
  const pending=loading||!!selected&&!detail;
  return <>
    <nav className="ir-nav" aria-label="Investment research">{tabs.map(t=><button key={t} aria-current={tab===t?'page':undefined}
      onClick={()=>{setTab(t);setFocus('');select(latest??'')}}>{t}</button>)}</nav>
    <div className="ir-body">
    {book.summary.unpriced.length>0&&<div className="ir-warn">Missing quotes for {book.summary.unpriced.join(', ')}. Weights only cover priced assets.</div>}
    {metricError && (tab==='Risk'||tab==='Performance') && <p role="alert">{metricError}</p>}
    {pending?<p>Loading report…</p>:idea&&detail?<><button className="ir-back" onClick={()=>setFocus('')}>← Back to {tab.toLowerCase()}</button>
      <Dossier key={selected+focus} idea={idea} data={detail} save={saved}/></>:<>
    {tab==='Briefing'&&<>
      {historical&&<div className="ir-warn">Archived report · {report?.day} <button onClick={()=>open(latest)}>Return to latest</button></div>}
      {report&&!historical&&(changed||report.day!==ymd())&&<div className="ir-warn">{changed?'Your holdings have changed since publication.':'This report is from '+report.day+'.'} Review the current ledger before acting.</div>}
      <section className="ir-hero">
        <div><small>{report?'Research brief  /  '+report.day:'Portfolio overview  /  '+book.baseCurrency}</small>
          <h2>{report?.headline??(coverage?'Your portfolio at a glance':'No positions yet')}</h2>
          <p>{report?.summary??(coverage?'Your holdings and exposure are available now. The first published review will appear here.':'Add holdings in Portfolio to start tracking exposure.')}</p>
          {report&&<small>Published {time(detail!.brief.published)} · Research only</small>}
        </div>
        <aside>{report?<><small>High priority</small><strong>{calls.filter(c=>c.priority==='high').length}</strong><span>{snapshot.length} holdings · {ideas.length} new ideas</span></>:
          <><small>Priced investments</small><strong>{number(book.summary.marketValue)}</strong><span>{coverage} holdings · {book.summary.pricesAsOf??'Awaiting prices'}</span></>}</aside>
      </section>
      {report?<>{report.warnings.map((w,i)=><div key={i} className="ir-warn">{w}</div>)}
        <section className="ir-panel"><h3>Decisions and watch points</h3>{calls.length?calls.map(row):<p>No actionable developments.</p>}</section>
        <div className="ir-grid"><section className="ir-panel"><h3>Market context</h3><p>{report.macro}</p></section>
        <section className="ir-panel"><h3>Risks to monitor</h3><p>{report.risk}</p></section></div>
        <Sources items={report.sources}/></>:<div className="ir-grid">
          <section className="ir-panel"><h3>Largest positions</h3><Bars list={book.allocation.byHolding.slice(0,5)}/><button onClick={()=>setTab('Holdings')}>All holdings →</button></section>
          <section className="ir-panel"><h3>Sector exposure</h3><Bars list={book.allocation.bySector.slice(0,5)}/><button onClick={()=>setTab('Risk')}>Stress test →</button></section></div>}
    </>}

    {tab==='Holdings'&&<section className="ir-panel"><div className="ir-spread"><h3>Current holdings</h3><a href="#/portfolio">Portfolio ledger ↗</a></div>
      <small>Latest available quotes · Weight in invested assets · Research from {report?.day??'no published report yet'}</small>
      {!coverage&&<p>No open positions.</p>}
      {book.positions.map(p=>{
        const i=p.instrument, c=calls.find(v=>v.symbol===i.symbol&&!ideas.includes(v));
        return <button key={i.symbol} className="ir-row" disabled={!c} onClick={()=>setFocus(i.symbol)}>
          <strong>{i.symbol}</strong><span className={'ir-tag '+(c?.action??'')}>{c?.action??'Pending'}</span>
          <span>{i.name}<small>{number(i.lastPrice)} {i.currency} · {i.lastPriceDate??'No quote'}</small></span>
          <b>{pct(p.weight)} {c?'›':''}</b></button>})}
    </section>}
    {tab==='Opportunities'&&<section className="ir-panel"><h3>New ideas {report?'· '+report.day:''}</h3>
      <small>Companies outside the portfolio at publication. Open an idea to inspect the evidence and downside.</small>
      {ideas.length?ideas.map(row):<p>{report?'No new candidate passed this review.':'Awaiting a published review.'}</p>}
    </section>}
    {tab==='Risk'&&<>{report&&<section className="ir-panel"><h3>Research view · {report.day}</h3><p>{report.risk}</p></section>}<Risk book={book} m={metrics}/></>}
    {tab==='Allocation'&&<section className="ir-panel"><h3>Capital allocation</h3>
      <p>Current weights exclude cash. Targets are proposals from the latest report. A dash means no target was supplied.</p>
      {changed&&<div className="ir-warn">The portfolio changed after publication. Target comparisons are hidden.</div>}
      <div className="ir-grid"><div><small>Invested</small><h2>{number(book.summary.marketValue)} {book.baseCurrency}</h2></div>
      <div><small>Cash</small><h2>{book.summary.cash==null?'Untracked':number(book.summary.cash)+' '+book.baseCurrency}</h2></div></div>
      <Bars list={book.allocation.byHolding}/>
      {calls.map(c=><button key={c.symbol} className="ir-row" onClick={()=>setFocus(c.symbol)}>
        <strong>{c.symbol}</strong><span className={'ir-tag '+c.action}>{c.action}</span><span>{c.funding||c.change}</span>
        <b>{changed?'—':pct(snapshot.find(x=>x.symbol===c.symbol)?.weight??(ideas.includes(c)?0:null))+' → '+pct(c.targetPct)}</b></button>)}
    </section>}
    {tab==='Journal'&&<div className="ir-grid">
      <section className="ir-panel"><h3>Published reports</h3>{history.history.length===0&&<p>No reports yet.</p>}
        {history.history.map(h=><button className="ir-log" key={h.id} onClick={()=>open(h.id)}><small>{time(h.published)}</small><b>{h.headline} ›</b></button>)}
        {more&&<button disabled={paging} onClick={async()=>{setPaging(true);try{
          const next=await call<History>(id+'/?skip='+history.history.length);
          setHistory({...history,history:[...history.history,...next.history]});setMore(next.history.length===50);
        }catch{fail('Cannot load more reports. Refresh to retry.')}finally{setPaging(false)}}}>Older reports</button>}
      </section>
      <section className="ir-panel"><h3>Decision history</h3>{!history.events.length&&<p>Open a company report to record your first decision.</p>}
        {history.events.map(d=><button key={d.id} className="ir-log" onClick={()=>open(d.briefId,d.symbol)}>
          <small>{time(d.created)}</small><b>{d.symbol} · {d.choice} ›</b><span>{d.note}</span></button>)}
      </section></div>}
    {tab==='Performance'&&<Outcomes m={metrics} events={history.events} open={open}/>}
    </>}
    </div>
  </>;
}
