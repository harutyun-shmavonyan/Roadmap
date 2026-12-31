import { useEffect, useState } from 'react';
import { api } from './api';
import type { PortfolioDto, PortfolioListItemDto, AllocationSlice } from './types';
import './intelligence.css';
import { Opportunities } from './Opportunities';
import { sizeEntry, type EntryBand, type Size } from './entryPlan';
import { Budget, EntryReadout, ReleaseNotice, useBudget } from './EntryControls';

type Src = { title:string; url:string; date:string };
type Dcf = { cashPerShare:number; growth:number; terminal:number; discount:number };
type Idea = {
  entry?:EntryBand|null; closeWhen?:string|null; closeOn?:string|null;
  symbol:string; action:string; priority:string; change:string; thesis:string; bearCase:string;
  invalidation:string; catalyst:string; horizon:string; sources:Src[]; fundamentals?:string;
  expectations?:string; funding?:string; targetPct?:number; currency?:string; referencePrice?:number;
  priceDate?:string; dcf?:Dcf; value?:{currency:string; bear:number; base:number; bull:number; method:string};
};
type Decision = {id:string; briefId:string; symbol:string; choice:string; note:string; created:string};
type Entry = {id:string; day:string; headline:string; published:string};
type History = {history:Entry[]; events:Decision[]};
type Detail = {continuing?:{briefId:string;day:string;call:Idea}[];brief:{ id:string; portfolioId:string; published:string;
  snapshot:{key?:string;holdings:{symbol:string; quantity:number; weight:number|null; currency:string; price:number|null; priceDate:string|null}[]};
  report:{day:string; headline:string; summary:string; macro:string; risk:string; warnings:string[]; calls:Idea[]; closedIdeas?:{symbol:string;reason:string;sources:Src[]}[]|null; sources:Src[]};
}; decisions:Decision[]};
type ResearchItem={job:string;symbol:string;day:string;revision:string;note:{finding:string;risk:string;test:string;sources:Src[];reviewer?:string;method?:string;confidence?:string;capital?:string;quality?:string;catalyst?:string;status?:string;unit?:string;currency?:string;drivers?:number[];multipliers?:number[];constituents?:Record<string,number>}};
type Desk={ideaGaps?:{symbol:string;missing:string[];status:string}[];snapshotKey?:string;day:string;queue:{symbol:string;missing:string[];due:string;updated?:string;values:number[];method?:string;weight?:number}[];jobs:{job:string;day?:string;due:string;gaps:number;items:number}[];rows:ResearchItem[];latest?:{day:string;id?:string}};
type Metrics = {possible:number;funds:{symbol:string;covered:number}[];overlap:Record<string,number>;books:number;combined:{symbol:string;weight:number}[];actual:{realized:number;unrealized:number;dividends:number;fees:number;totalGain:number;xirr?:number};unscored:string[]; pairs:{a:string;b:string;r:number;count:number}[]; candidates:number;
  measured:{id:string;day:string;symbol:string;action:string;bench:string;first:string;last:string;total:boolean;drawdown:number;confidence:string;days:number;stock:number;index:number;edge:number}[] };
const tabs = ['Today','Opportunities','Track Record'] as const;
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
function Dossier({idea:c,data,save,size,today}:{today:string;size:Size;idea:Idea;data:Detail;save:(d:Decision)=>void}) {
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
    {(c.action==='buy'||c.action==='add'||c.action==='watch')&&<section className="ir-panel">
      <h3>{c.action==='watch'?'Watch conditions':'Entry and position size'}</h3>
      <EntryReadout watch={c.action==='watch'} reportDay={data.brief.report.day} today={today} closeOn={c.closeOn} closeWhen={c.closeWhen} entry={c.entry} size={size} currency={v?.currency} full/>
      {!c.entry&&<small>This report gives no entry price. Bear, base and bull values describe possible outcomes.</small>}
      <p><b>Reassess if</b> · {c.invalidation}</p>
    </section>}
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
      <small>{m?.pairs.length??0} of {m?.possible??0} pairs. Local price returns for all holdings, using 30–60 shared intervals in the last 120 days. Sorted by absolute correlation.</small>
      {!m?<p>Loading correlations…</p>:!m.pairs.length?<p>Not enough matching price history yet.</p>:
        <div className="ir-pairs">{m.pairs.map(x=><div key={x.a+'/'+x.b}><b>{x.a} / {x.b}</b> <span>{x.r.toFixed(2)}</span><small>{x.count} intervals</small></div>)}</div>}
    </section>
  </div>;
}

function Outcomes({m,events,open}:{m?:Metrics;events:Decision[];open:(id:string,s:string)=>void}) {
  const [days,change]=useState(30),[filter,set]=useState('all');
  if(!m)return <p>Loading comparisons…</p>;
  const watched=m.measured.filter(r=>r.action==='watch'&&r.days===days);
  const results=m.measured.filter(r=>r.action!=='watch'&&r.days===days && (filter==='all' ||
    events.find(d=>d.symbol===r.symbol && d.briefId===r.id)?.choice===filter));
  const hits=results.filter(r=>r.edge>0).length;
  return <section className="ir-panel">
    <div className="ir-spread"><h3>Recommendation outcomes</h3>
      <select aria-label="Evaluation period" value={days} onChange={e=>change(+e.target.value)}>{[30,90,180,365].map(x=><option key={x} value={x}>{x} days</option>)}</select>
      <select aria-label="Filter by decision" value={filter} onChange={e=>set(e.target.value)}><option value="all">All calls</option><option value="accept">Accepted</option><option value="reject">Rejected</option><option value="watch">Watching</option><option value="reassess">Reassess</option></select></div>
    <div className="ir-grid"><div><small>Scored in selection</small><h2>{results.length}</h2></div>
      <div><small>Favorable calls</small><h2>{results.length?pct(100*hits/results.length):'—'}</h2></div>
      <div><small>Mean advantage</small><h2>{results.length?sign(results.reduce((sum,r)=>sum+r.edge,0)/results.length)+' pp':'—'}</h2></div></div>
    {!results.length && <p>No matching outcomes yet. {m.candidates} calls including watch ideas are in the evaluation window.</p>}
    {results.map(r=><button key={r.id+r.symbol} className="ir-row" onClick={()=>open(r.id,r.symbol)}>
      <strong>{r.symbol}</strong><span className={'ir-tag '+r.action}>{r.action}</span><span>{r.first} – {r.last} · {pct(r.stock)} vs {r.bench} {pct(r.index)}<small>{r.total?'With distributions':'Price only'} · {r.confidence} · price drawdown {pct(r.drawdown)}</small></span><b>{sign(r.edge)} pp</b>
    </button>)}
    <small>400 days of calls. Each comparison starts at the first common close after publication. Both endpoints require same-currency prices within 7 days. Positive means the stock beat its benchmark for buy/add or lagged for trim/exit. Dividends are included as cash only when both series have verified coverage. Excludes fees and tax. Repeated calls can overlap. Decision filters use your latest recorded choices from the last 500 events.</small>
    {!!results.length&&<><h3>Outcome by confidence</h3><div className="ir-grid">{['high','medium','low','unrated'].map(tier=>{
      const group=results.filter(x=>(['high','medium','low'].includes(x.confidence)?x.confidence:'unrated')===tier);
      if(!group.length)return null;
      const hit=group.filter(x=>x.edge>0).length, avg=group.reduce((a,x)=>a+x.edge,0)/group.length;
      return <div key={tier}><small>{tier} · {group.length} comparisons</small><h3>{hit} favorable · {sign(avg)} pp</h3><small>{group.length<20?'Small sample':'Descriptive only'}</small></div>;
    })}</div></>}
    <h3>Watch outcomes · {watched.length}</h3><p>{watched.map(r=>r.symbol+' '+sign(r.edge)+' pp').join(' · ')||'No mature watch comparisons'}</p>
    <small>Missing price series · {m.unscored.join(', ')||'None identified'}</small>
    <h3>Actual ledger results</h3><p>Realized {number(m.actual.realized)} · Unrealized {number(m.actual.unrealized)} · Dividends {number(m.actual.dividends)} · Fees {number(m.actual.fees)} · Total gain {number(m.actual.totalGain)}</p>
    <a href="#/portfolio">View actual portfolio returns ↗</a>
  </section>;
}

export function IntelligencePage({route=[]}:{route?:string[]}) {
  const onRuns=route[0]==='opportunities';
  const linked=onRuns?route[1]:undefined;
  const [books,setBooks]=useState<PortfolioListItemDto[]>(),[id,setId]=useState(''),[tick,reload]=useState(0),[error,fail]=useState('');
  useEffect(()=>{
    let live=true;
    fail('');
    api.listPortfolios().then(b=>{if(live){setBooks(b);setId(prev=>b.find(x=>x.id===linked)?.id??b.find(x=>x.id===prev)?.id??b[0]?.id??'')}})
      .catch(()=>{if(live)fail('Could not load portfolios.')});
    return ()=>{live=false};
  },[tick,linked]);
  return <div className="ir-root m-shell">
    <ReleaseNotice/>
    <div className="ir-top"><h1>Portfolio Intelligence</h1>
      {books&&books.length>0&&<select aria-label="Portfolio" value={id} onChange={e=>{setId(e.target.value);if(onRuns)window.location.hash='#/intelligence/opportunities/'+e.target.value}}>
        {books.map(b=><option key={b.id} value={b.id}>{b.name}</option>)}</select>}
      <button onClick={()=>reload(tick+1)}>Refresh data</button>
    </div>
    {error?<p className="ir-warn" role="alert">{error}</p>:!books?<p>Loading portfolios…</p>:!id?<div className="ir-body"><section className="ir-panel">
      <h2>Start with a portfolio</h2><p>Add holdings in Portfolio to see exposure, research and investment decisions here.</p>
      <a href="#/portfolio">Open Portfolio →</a></section></div>:<Workspace key={id+tick} id={id} onRuns={onRuns} runId={linked===id?route[2]:undefined}/>}
  </div>;
}
function CompareCapital({book,ideas,queue}:{book:PortfolioDto;ideas:Idea[];queue:Desk['queue']}){
  const [amount,setAmount]=useState(1000),[cap,setCap]=useState(''),[loss,setLoss]=useState(''),[choice,choose]=useState('');
  const budget=Number.isFinite(amount)&&amount>0?amount:0;
  const priced=book.summary.marketValue, after=priced+budget;
  const rows=ideas.flatMap(c=>{
    if(!c.value||c.value.currency!==book.baseCurrency)return [];
    const p=book.positions.find(x=>x.instrument.symbol===c.symbol);
    const q=queue.find(x=>x.symbol===c.symbol);
    const price=p?.instrument.lastPrice??c.referencePrice, date=p?.instrument.lastPriceDate??c.priceDate;
    if(!price||!date||q?.missing.length||!after)return [];
    const w=((p?.marketValue??0)+budget)/after*100;
    const cases=[c.value.bear,c.value.base,c.value.bull].map(v=>budget*(v/price-1));
    const breaches=[cap!==''&&w>Number(cap)?'weight':'',loss!==''&&-cases[0]>Number(loss)?'loss':''].filter(Boolean);
    return [{symbol:c.symbol,price,date,w,cases,breaches}];
  });
  const selected=rows.find(r=>r.symbol===choice)??rows[0];
  return <section className="ir-panel"><h3>Compare new capital · {book.baseCurrency}</h3>
    <small>What if you added cash to one position? These are local illustrations. The limits below are optional and never place orders or update your mandate.</small>
    <div className="ir-grid">
    <label>New money<input aria-label="New money" type="number" min={0} value={amount||''} onChange={e=>setAmount(Number(e.target.value))}/></label>
    <label>Position limit (%)<input type="number" min={0} max={100} placeholder="Unset" value={cap} onChange={e=>setCap(e.target.value)}/></label>
    <label>Loss limit on new money<input type="number" min={0} placeholder="Unset" value={loss} onChange={e=>setLoss(e.target.value)}/></label>
    </div>
    <div className="ir-spread"><label>Scenario <select value={selected?.symbol??''} onChange={e=>choose(e.target.value)}>{rows.map(r=><option key={r.symbol} value={r.symbol}>{r.symbol}{r.breaches.length?' · exceeds limit':''}</option>)}</select></label>
    <span>Cash alternative · {number(budget)} before interest</span></div>
    {selected&&budget>0?<><p>{selected.symbol} at {number(selected.price)} as of {selected.date} · direct weight after contribution {pct(selected.w)}</p>
    <div className="ir-grid">{selected.cases.map((v,i)=><div key={i}><small>{['Bear','Base','Bull'][i]} · gain or loss</small><h2>{sign(v)}</h2></div>)}</div>
    {!!selected.breaches.length&&<div className="ir-warn">Exceeds your {selected.breaches.join(' and ')} limit.</div>}
    <small>Within any entered limits · {rows.filter(r=>!r.breaches.length).map(r=>r.symbol).join(', ')||'None'}. Scenarios use different horizons. Includes current same-currency models only. Excludes fund overlap, fees, tax and current cash.</small></>:<small>No comparable model or positive contribution available.</small>}
  </section>;
}

function Evidence({item:r}:{item:ResearchItem}){
  const n=r.note;
  return <details className="ir-panel ir-proof">
    <summary><strong>{r.symbol==='BOOK'?r.job:r.symbol+' · '+r.job}</strong> <span>{n.status||n.method||n.reviewer||'reviewed'} · {r.day}</span></summary>
    <p>{n.finding}</p>{n.quality&&<p>{n.quality}</p>}{n.capital&&<p>{n.capital}</p>}
    {n.drivers?.length===3 && <div className="ir-grid">{n.drivers.map((d,i)=><div key={i}><small>{['Bear','Base','Bull'][i]} · {n.currency}</small><h3>{number(d*n.multipliers![i])}</h3><small>{d} × {n.multipliers![i]} · {n.unit}</small></div>)}</div>}
    {n.constituents&&<p>{Object.entries(n.constituents).map(([k,v])=>k+' '+pct(v)).join(' · ')}</p>}
    <p><b>Downside</b> · {n.risk}</p><p><b>Test</b> · {n.test}</p>
    {n.catalyst&&<p>{n.catalyst}</p>}
    <small>{r.revision} · {n.confidence?n.confidence+' confidence':'Evidence'}</small><Sources items={n.sources}/>
  </details>
}
function Workspace({id,onRuns,runId}:{id:string;onRuns:boolean;runId?:string}) {
  const [today,setToday]=useState(ymd);
  useEffect(()=>{
    const update=()=>setToday(ymd());
    const timer=window.setInterval(update,60000);
    document.addEventListener('visibilitychange',update);
    return ()=>{window.clearInterval(timer);document.removeEventListener('visibilitychange',update)};
  },[]);
  const [desk,deskSet]=useState<Desk>(),[problem,deskFail]=useState('');
  const [tab,setTab]=useState<Tab>(onRuns?'Opportunities':'Today'),[book,setBook]=useState<PortfolioDto>(),[history,setHistory]=useState<History>();
  const [data,setData]=useState<Detail>(),[metrics,setMetrics]=useState<Metrics>(),[metricError,warn]=useState('');
  const [fromHistory,setFromHistory]=useState(false);
  const [focus,setFocus]=useState(''),[selected,select]=useState(''),[err,fail]=useState(''),[loading,setLoading]=useState(false);
  const [more,setMore]=useState(false),[paging,setPaging]=useState(false);
  useEffect(()=>{
    let live=true;
    Promise.all([api.getPortfolio(id),call<History>(id+'/')]).then(([p,h])=>{
      if(live){setBook(p);setHistory(h);setMore(h.history.length===50);select(h.history[0]?.id??'')}
    }).catch(()=>{if(live)fail('Could not load research. Refresh to retry.')});
    call<Desk>(id+'/desk').then(d=>{if(live)deskSet(d)}).catch(()=>{if(live)deskFail('Research coverage unavailable. Refresh to retry.')});
    call<Metrics>(id+'/analysis').then(m=>{if(live)setMetrics(m)}).catch(()=>{if(live)warn('Price comparisons unavailable. Refresh to retry.')});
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
  const budget=useBudget(id+":"+selected);
  useEffect(()=>{
    if(onRuns){setTab('Opportunities');setFocus('');setFromHistory(false);}
    else setTab(t=>t==='Opportunities'?'Today':t);
  },[onRuns,runId]);
  if(err)return <p role="alert" className="ir-warn">{err}</p>;
  if(!book||!history)return <div className="ir-body">Loading research…</div>;
  const latest=history.history[0]?.id, detail=data?.brief.id===selected?data:undefined;
  const report=detail?.brief.report, snapshot=detail?.brief.snapshot.holdings??[];
  const historical=fromHistory||!!selected && selected!==latest;
  const coverage=book.positions.length;
  const changed=!!report&&(
    (!!desk?.snapshotKey && detail?.brief.snapshot.key!==desk.snapshotKey) ||
    snapshot.length!==coverage ||
    snapshot.some(h=>!book.positions.some(p=>p.instrument.symbol===h.symbol&&p.quantity===h.quantity))
  );
  const order:Record<string,number>={high:0,normal:1,low:2};
  const held=new Set(book.positions.map(p=>p.instrument.symbol));
  const visible=(c:Idea)=>historical||!['buy','watch'].includes(c.action)||
    (!held.has(c.symbol)&&(!c.closeOn||c.closeOn>today));
  const calls=[...(report?.calls??[])].filter(visible).sort((a,b)=>order[a.priority]-order[b.priority]);
  const buys=calls.filter(c=>c.action==='buy');
  const watches=calls.filter(c=>c.action==='watch');
  const continuing=historical?[]:(detail?.continuing??[]).filter(i=>visible(i.call)&&!calls.some(c=>c.symbol===i.call.symbol));
  const ideas=[...buys,...watches,...continuing.map(i=>i.call)];
  const idea=calls.find(c=>c.symbol===focus);
  function navigate(t:Tab){
    setFromHistory(false);setTab(t);setFocus('');select(latest??'');
    if(t==='Opportunities')window.location.hash='#/intelligence/opportunities/'+id;
    else if(onRuns)window.location.hash='#/intelligence';
  }
  function open(reportId:string,symbol=''){setFromHistory(true);select(reportId);setFocus(symbol);setTab('Today')}
  function saved(d:Decision){
    setData(old=>old?.brief.id===d.briefId?{...old,decisions:[d,...old.decisions]}:old);
    setHistory(old=>old&&{...old,events:[d,...old.events]});
  }
  const purchases=calls.filter(c=>c.action==='buy'||c.action==='add');
  function plan(c:Idea) {
    const gap=c.action==='buy'?desk?.ideaGaps?.find(q=>q.symbol===c.symbol):desk?.queue.find(q=>q.symbol===c.symbol);
    const blocked=historical?'Archived · no current size':stale?'Sizing paused · refresh research':changed?'Portfolio changed · reassess':
      !desk||desk.day!==today?'Refresh research coverage':
      desk.latest?.id&&desk.latest.id!==selected?'New report available · refresh':
      c.action==='watch'?'Watch only · no purchase proposed':
      !c.entry?'No entry plan in the original report':
      !gap||gap.missing.length||('status' in gap&&gap.status!=='shortlist')?'Research incomplete · reassess':
      due.some(j=>['news','monitor','risk','allocation'].includes(j.job))?'Risk checks due · reassess':undefined;
    return sizeEntry(c,{book:book!,limits:budget.limits,count:purchases.length,today,blocked});
  }
  function row(c:Idea){
    const source=continuing.find(i=>i.call===c);
    const decision=(source?history?.events:detail?.decisions)?.find(d=>d.symbol===c.symbol&&d.briefId===(source?.briefId??selected));
    const paused=c.action==='buy'&&(source||outdated)&&!historical;
    const label=paused?'review':c.action;
    return <button key={c.symbol} className="ir-row" onClick={()=>{if(source)select(source.briefId);setFocus(c.symbol)}}>
      <strong>{c.symbol}</strong><span className={'ir-tag '+label}>{label}</span><span>
        {report&&(c.action==='buy'||c.action==='add'||c.action==='watch')&&
          <EntryReadout watch={c.action==='watch'} reportDay={source?.day??report.day} today={today}
            trigger={c.action==='add'?undefined:c.invalidation} closeOn={c.closeOn} closeWhen={c.closeWhen}
            entry={c.entry} size={paused?{status:'Previous Buy · fresh review required'}:plan(c)} currency={c.value?.currency}/>}
        {c.change}
      </span>
      <small>{decision?.choice??c.priority+' priority'} ›</small></button>;
  }
  const work=desk?.rows??[], queue=desk?.queue??[];
  const complete=queue.filter(x=>!x.missing.length);
  const eligible=queue.filter(x=>x.values.length===3 && !x.missing.includes('valuation'));
  const proposals=calls.filter(x=>['buy','trim','exit','add'].includes(x.action));
  const notes=(...jobs:string[])=>work.filter(x=>jobs.includes(x.job)).map(r=><Evidence key={r.job+r.symbol} item={r}/>);
  const attention=calls.filter(c=>c.action==='review');
  const holds=calls.filter(c=>c.action==='hold');
  const due=desk?.jobs.filter(x=>x.due<=today||!x.day||x.gaps>0)??[];
  const stale=!!report&&report.day!==today;
  const outdated=stale||changed||historical;
  const currentBuyCount=outdated?0:buys.length;
  const watchCount=ideas.filter(c=>c.action==='watch').length;
  const needsReview=ideas.length-currentBuyCount-watchCount;
  const pending=loading||!!selected&&!detail;
  const controls=!outdated && purchases.some(c=>c.entry) &&
    <Budget book={book} count={purchases.length} {...budget}/>;
  const valuations=<details className="ir-panel ir-proof">
    <summary><strong>Compare valuations</strong><span>Holdings and ideas</span></summary>
       <section className="ir-panel"><h3>Per-share scenarios · {eligible.length} current holding models</h3>
       <small>Expand a model for the drivers, assumptions and source dates. Ranges are sensitivities. Funds use exposure analysis. An unresolved case has no price target.</small></section>
       {report&&<section className="ir-panel"><h3>Reference · Bear / Base / Bull · Base vs reference · {report.day}</h3>
       <small>Reference close, scenarios per share and change to the central case. Select a company for its assumptions.</small>
       {calls.map(c=>{
        const price=snapshot.find(p=>p.symbol===c.symbol)?.price??c.referencePrice;
        if(!price||!c.value)return null;
        const v=c.value;
        return <button key={c.symbol} className="ir-row" onClick={()=>setFocus(c.symbol)}><strong>{c.symbol}</strong><span>{number(price)} {v.currency}</span>
        <span>{number(v.bear)} · <b>{number(v.base)}</b> · {number(v.bull)}</span><b>{sign((v.base/price-1)*100)}%</b></button>;
       })}</section>}
       <h3>Latest model inputs</h3>
       {!work.some(r=>r.job==='valuation')&&<small>No model inputs available.</small>}
       {notes('valuation')}
  </details>;
  return <>
    <nav className="ir-nav" aria-label="Investment research">{tabs.map(t=><button key={t} aria-current={tab===t?'page':undefined}
      onClick={()=>navigate(t)}>{t}</button>)}</nav>
    <div className="ir-body">
    {tab==='Opportunities'&&historical&&idea&&<div className="ir-warn">Archived report · {report?.day}</div>}
    {tab!=='Opportunities'&&<>
    {problem&&<p role="alert">{problem}</p>}
    {book.summary.unpriced.length>0&&<div className="ir-warn">Missing quotes for {book.summary.unpriced.join(', ')}. Weights only cover priced assets.</div>}
    {metricError && (tab==='Track Record') && <p role="alert">{metricError}</p>}
    {desk&&!historical&&<details className="ir-panel ir-proof ir-health">
      <summary><strong>Research coverage</strong><span>{complete.length}/{queue.length} holdings reviewed</span>
        {!!due.length&&<b>{due.length} {due.length===1?'job':'jobs'} due or incomplete</b>}</summary>
      {desk.day!==today&&<p className="ir-warn">Coverage as of {desk.day}. Refresh for today’s status.</p>}
       <section className="ir-panel"><div className="ir-spread"><h3>Holdings reviewed · {complete.length} / {queue.length}</h3><small>Next review in Yerevan time</small></div>
       <div className="ir-meter"><i style={{width:(100*complete.length/Math.max(1,queue.length))+'%'}}/></div>
       <small>Fundamentals, valuation or fund assessment, and skeptical review. Overdue work returns to the queue. Open a symbol for evidence.</small>
       {queue.map(q=><details className="ir-queue" key={q.symbol}><summary><strong>{q.symbol}</strong><span>{q.missing.length?'Due · '+q.missing.join(', '):'Current · '+q.method}</span><small>{q.due}</small></summary>
       <small>Last activity · {q.updated||'None'} · {pct(q.weight)} of invested assets</small>
       {work.filter(r=>r.symbol===q.symbol).map(r=><Evidence item={r} key={r.job}/>)}</details>)}
       </section>
       <section className="ir-panel"><h3>Research jobs</h3><small>Last submission, open gaps and next check. A submission can be partial.</small>
       <div className="ir-grid">{desk.jobs.map(x=><div key={x.job}><strong>{x.job}</strong><small>{x.day||'Pending'} · {x.items} records</small><b>{x.gaps?x.gaps+' gaps':x.due<=today?'Due':'Next '+x.due}</b></div>)}<div><strong>committee</strong><small>{desk.latest?.day||'Pending'}</small></div></div></section>
       {notes('news','monitor','risk','audit','allocation','quarterly')}
    </details>}
    {historical?<div className="ir-warn ir-spread"><strong>Archived report · {report?.day}</strong>
      <button onClick={()=>navigate('Track Record')}>Back to Track Record</button>
      <button onClick={()=>navigate('Today')}>Return to latest</button></div>:
      tab!=='Track Record'&&outdated&&<div className="ir-warn" role="status">
        {stale&&<>Last report · {report?.day}. Refresh to check for today’s report (Yerevan). </>}
        {changed&&<>Your portfolio changed after publication. </>}
        Treat these calls as historical until a fresh review is published.
      </div>}
    </>}
    {pending&&tab!=='Opportunities'?<p>Loading report…</p>:idea&&detail?<><button className="ir-back" onClick={()=>historical&&tab==='Opportunities'?navigate(tab):setFocus('')}>← Back to {historical&&tab!=='Opportunities'?'report':tab}</button>
      {(idea.action==='buy'||idea.action==='add')&&controls}
      <Dossier today={today} size={plan(idea)} key={selected+focus} idea={idea} data={detail} save={saved}/>{!historical&&work.filter(x=>x.symbol===focus).map(r=><Evidence item={r} key={r.job}/>)}</>:<>
    {tab==='Today'&&<>
      <section className="ir-hero">
        <div><small>{report?'Research brief  /  '+report.day:'Portfolio overview  /  '+book.baseCurrency}</small>
          <h2>{report?.headline??(coverage?'Your portfolio at a glance':'No positions yet')}</h2>
          <p>{report?.summary??(coverage?'Your holdings and exposure are available now. The first published review will appear here.':'Add holdings in Portfolio to start tracking exposure.')}</p>
          {report&&<small>Published {time(detail!.brief.published)} · Research only</small>}
        </div>
        <aside>{report?<><small>{outdated?'Previous proposals':'Proposed changes'}</small><strong>{proposals.length}</strong><span>{attention.length} to review · {watches.length} to watch</span></>:
          <><small>Priced investments</small><strong>{number(book.summary.marketValue)}</strong><span>{coverage} holdings · {book.summary.pricesAsOf??'Awaiting prices'}</span></>}</aside>
      </section>
      {report?<>{report.warnings.map((w,i)=><div key={i} className="ir-warn">{w.replace('See Coverage','See Research coverage').replace(/^1 holdings need /,"1 holding needs ")}</div>)}
        {!!report.closedIdeas?.length&&<section className="ir-panel"><h3>Closed opportunities</h3>
          {report.closedIdeas.map(c=><div key={c.symbol}><p><strong>{c.symbol}</strong> · {c.reason}</p><Sources items={c.sources}/></div>)}</section>}
        {controls}
        {outdated&&!historical&&<small>Previous report · All entry plans are inactive.</small>}
        <section className="ir-panel">
          <h3>{outdated?'Previously proposed changes':'Proposed changes'} · {proposals.length}</h3>
          {proposals.length?proposals.map(row):<p>No trades proposed in this report. Share counts appear only for supported Buy or Add calls.</p>}
          {!!attention.length&&<><h3>Needs review · {attention.length}</h3>{attention.map(row)}</>}
          {!!watches.length&&<><h3>Watch · {watches.length}</h3>{watches.map(row)}</>}
          {!!holds.length&&<details key={selected} className="ir-proof" open={holds.some(c=>c.priority==='high')}>
            <summary><strong>Hold · {holds.length}</strong></summary>{holds.map(row)}
          </details>}
        </section>
        <div className="ir-grid"><section className="ir-panel"><h3>Market context</h3><p>{report.macro}</p></section>
        <section className="ir-panel"><h3>Risks to monitor</h3><p>{report.risk}</p></section></div>
        <Sources items={report.sources}/></>:<div className="ir-grid">
          <section className="ir-panel"><h3>Largest positions</h3><Bars list={book.allocation.byHolding.slice(0,5)}/><a href="#/portfolio">All holdings →</a></section>
          <section className="ir-panel"><h3>Sector exposure</h3><Bars list={book.allocation.bySector.slice(0,5)}/><a href="#/portfolio">Open Portfolio →</a></section></div>}
    </>}
    {tab==='Opportunities'&&<Opportunities book={id} snapshot={desk?.snapshotKey} today={today} runId={runId} legacy={<>
      {outdated&&<small role="status">Earlier committee calls · Refresh research before acting.</small>}
      {currentBuyCount>0&&controls}
      <section className="ir-panel">
        <h3>Open ideas · {ideas.length}</h3>
        {report&&ideas.length>0&&<div className="ir-idea-summary">
          <strong>Buy · {currentBuyCount}</strong><strong>Watch · {watchCount}</strong>
          {needsReview>0&&<strong>Review · {needsReview}</strong>}
          {watchCount>0&&<small>{!currentBuyCount&&'No active buys. '}A watch range is a reason to reassess. It never triggers a purchase.</small>}
        </div>}
        {report&&<small>Ideas stay open until a review confirms the thesis has failed, a stated deadline passes or you own the stock. A new call updates the card.</small>}
        {ideas.length?ideas.map(row):<p>{report?'No open ideas.':'Awaiting a published review.'}</p>}
      </section>
      {valuations}
      <details className="ir-panel ir-proof"><summary><strong>Industry radar</strong><span>Industry research, screening and news</span></summary>
       <section className="ir-panel"><h3>Structural changes and market screening</h3><small>Markets covered, supply constraints, second-order effects and exclusions. Expand to inspect the case.</small></section>
       {notes('industry','discovery','news')}
        {!work.some(r=>['industry','discovery','news'].includes(r.job))&&<small>No industry reports available.</small>}
      </details>
    </>}/>}
    {tab==='Track Record'&&<>
    <details className="ir-panel ir-proof"><summary><strong>Risk and exposure</strong><span>Stress test, correlations and fund overlap</span></summary>
    {report&&<section className="ir-panel"><h3>Research view · {report.day}</h3><p>{report.risk}</p></section>}<Risk book={book} m={metrics}/>{metrics&&<section className="ir-panel"><h3>Known fund overlap</h3><small>Partial constituent coverage · {metrics.funds.map(f=>f.symbol+" "+pct(f.covered)).join(" · ")||"Pending"}</small><p>{Object.entries(metrics.overlap).map(([k,v])=>k+" +"+number(v)+" pp").join(" · ")||"No verified overlaps yet"}</p></section>}{notes("risk")}
    </details>
    <details className="ir-panel ir-proof"><summary><strong>Allocation</strong><span>Cash, weights and contributions</span></summary>
    <section className="ir-panel"><h3>Capital allocation</h3>
      {!outdated&&report&&desk&&<CompareCapital book={book} ideas={calls} queue={queue}/>}
      <p>Current weights exclude cash. {outdated?'Target comparisons are hidden until the report is current.':'A dash means no target was supplied.'}</p>

      <div className="ir-grid"><div><small>Invested</small><h2>{number(book.summary.marketValue)} {book.baseCurrency}</h2></div>
      <div><small>Cash</small><h2>{book.summary.cash==null?'Untracked':number(book.summary.cash)+' '+book.baseCurrency}</h2></div></div>
      <Bars list={book.allocation.byHolding}/>
      {metrics&&<><h3>Combined invested exposure · {metrics.books} same-currency accounts</h3><small>Priced positions only. Excludes cash.</small><p>{metrics.combined.map(x=>x.symbol+' '+pct(x.weight)).join(' · ')}</p></>}
      {notes('allocation')}
      {calls.map(c=><button key={c.symbol} className="ir-row" onClick={()=>setFocus(c.symbol)}>
        <strong>{c.symbol}</strong><span className={'ir-tag '+c.action}>{c.action}</span><span>{c.funding||c.change}</span>
        <b>{outdated?'—':pct(snapshot.find(x=>x.symbol===c.symbol)?.weight??(ideas.includes(c)?0:null))+' → '+pct(c.targetPct)}</b></button>)}
    </section>
    </details>

      {!metricError&&<Outcomes m={metrics} events={history.events} open={open}/>}
    <div className="ir-grid">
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
      </section></div>
      {notes('audit')}
    </>}
    </>}
    </div>
  </>;
}
