import {useEffect, useState, type ReactNode} from 'react';
import './opportunities.css';

type Source={title:string;url:string;date:string};
type Summary={id:string;cutoff:string;published:string;status:string;summary:string;count:number};
type Check={pass:string;key:string;finding:string;source?:Source;status:string};
type Card={symbol:string;listing:string;name:string;kind:string;call:string;currency:string;
  price?:number;quoted?:string;low?:number;high?:number;why:string;risk:string;next:string;
  thesis:string;pricing:string;history:string;historyStatus:string;challenge:string;alternative:string;
  invalidation:string;sources:Source[];valuation?:string;review?:string;exception?:string};
type Change={symbol:string;listing:string;kind:string;source:string;priorCall?:string;
  priorCurrency?:string;priorPrice?:number;priorLow?:number;priorHigh?:number};
type Detail={run:Summary & {snapshotKey:string;previous?:string;cards:Card[];checks:Check[];leads:string[];gap?:string}; changes:Change[]};
type Page={runs:Summary[];more:boolean};
const time=(d:string)=>new Date(d).toLocaleString('en-GB',{day:'numeric',month:'short',year:'numeric',hour:'2-digit',minute:'2-digit',timeZone:'Asia/Yerevan'});
const money=(p:number,currency:string)=>new Intl.NumberFormat('en-US',{style:'currency',currency,maximumFractionDigits:4,minimumFractionDigits:2}).format(p);
function range(low:number|undefined,high:number|undefined,currency:string) {
  if(!high)return 'Pending';
  return low ? money(low,currency)+'–'+money(high,currency) : 'Up to '+money(high,currency);
}
function Link({item}:{item:Source}) {
  return <a href={item.url} target="_blank" rel="noopener noreferrer">{item.title} ↗ <span>{item.date}</span></a>;
}
function StockCard({c,d,archived}:{c:Card;d?:Change;archived:boolean}) {
  const [open,set]=useState(false);
  const status=c.call==='Consider buying'?'buy':c.call==='Watch'?'watch':'review';
  const curr=d?.priorCurrency??c.currency;
  const delta=d?.kind==='Decision changed'?d.priorCall+' → '+c.call:d?.kind;
  const rows=[
    ['The investment case',c.thesis],['What’s priced in?',c.pricing],['How the range was set',c.valuation],
    ['What happened before?',c.history],['Why this stock or ETF?',c.alternative],
    ['What could prove us wrong?',c.challenge],['Independent review',c.review],['Limits of the comparison',c.exception],
    ['When to walk away',c.invalidation]];
  const id='why-'+c.symbol+'-'+c.listing;
  return <article className={'opp-card '+(open?'opp-open':'')}>
    <button className="opp-face" aria-expanded={open} aria-controls={id} onClick={()=>set(!open)}>
      <span className="opp-heading"><span><strong>{c.name}</strong> <span className="opp-symbol">{c.symbol}{c.kind==='ETF'?' · ETF':''}</span></span>
        <span className={'opp-call '+(archived?'archived':status)}>{archived?'Then · ':''}{c.call}</span></span>
      <span className="opp-prices"><span><span>Price{c.quoted?' · '+new Date(c.quoted).toLocaleDateString('en-GB',{day:'numeric',month:'short',timeZone:'America/New_York'}):''}</span><b>{c.price?money(c.price,c.currency):'Unavailable'}</b></span>
        <span><span>Buy range</span><b>{range(c.low,c.high,c.currency)}</b></span></span>
      <span className="opp-why">{d && d.kind!=='Unchanged'&&<b>{delta} · </b>}{c.why}</span>
      <span className="opp-risk"><span><b>Risk</b> {c.risk} <b>Next</b> {c.next}</span><span className="opp-expand">{open?'Hide reasoning':'Why?'} <span aria-hidden>{open?'−':'+'}</span></span></span>
    </button>
    <div id={id} hidden={!open} className="opp-research">
      <small>{c.listing} · {c.currency}{c.quoted?' · Quote '+time(c.quoted)+' Yerevan':''}</small>
      {d?.priorCall&&<p className="opp-prior">Previous review · {d.priorCall} · {d.priorPrice?money(d.priorPrice,curr):'Price unavailable'} · Range {range(d.priorLow,d.priorHigh,curr)}</p>}
      {rows.map(([label,body])=>body&&<div key={label}><h3>{label}</h3><p>{body}</p></div>)}
      <div className="opp-links"><h3>Evidence</h3>{c.sources.map((s,i)=><Link key={i} item={s}/>)}</div>
    </div>
  </article>;
}
const passes:Record<string,string>={global_changes:'Economy & policy',supply:'Supply chains',market:'Market moves',companies:'Company filings',follow_up:'Earlier ideas',exploration:'New areas'};
function Results({data,archived,go}:{data:Detail;archived:boolean;go:(id:string)=>void}) {
  const {run,changes}=data;
  const items=run.cards.map(c=>({c,d:changes.find(d=>d.symbol===c.symbol&&d.listing===c.listing)}));
  const show=(xs:typeof items)=>xs.map(({c,d})=><StockCard c={c} d={d} key={c.symbol+':'+c.listing} archived={archived}/>);
  const changed=items.filter(x=>x.d?.kind!=='Unchanged'&&x.c.call!=='Dropped');
  const others=items.filter(x=>x.d?.kind==='Unchanged'||x.c.call==='Dropped');
  const missing=changes.filter(x=>x.kind==='Unreviewed');
  return <>
    <div className="opp-summary">
      <small>{archived?'Historical snapshot':'Latest run'} · {time(run.cutoff)} Yerevan</small>
      <h2>{run.summary}</h2>
      <div className="opp-byline"><span>{run.status==='complete'?'Complete':run.status==='failed'?'Run failed':'Partial coverage'}</span>
        {run.previous?<button onClick={()=>go(run.previous!)}>Open previous run →</button>:<span>First run</span>}</div>
      {run.gap&&<p className="opp-gap">{run.gap}</p>}
    </div>
    {show(changed)}
    {!items.length&&<p>{run.status==='failed'?'No current recommendations. Earlier reviews are still available.':'No new security cards in this run.'}</p>}
    {others.length>0&&<details className="opp-more"><summary>Unchanged or dropped · {others.length}</summary>{show(others)}</details>}
    {missing.length>0&&<details className="opp-more"><summary>Not reviewed this time · {missing.length}</summary>
      <small>Open the last verified snapshot. These are historical calls.</small>
      {missing.map(d=><button key={d.symbol+':'+d.listing} onClick={()=>go(d.source)}>{d.symbol} · {d.listing} ↗</button>)}</details>}
    {run.leads.length>0&&<details className="opp-more"><summary>Leads to follow · {run.leads.length}</summary>
      <ul>{run.leads.map((s,i)=><li key={i}>{s}</li>)}</ul></details>}
    {!!run.checks.length&&<details className="opp-more"><summary>Research behind this run · {run.checks.filter(x=>x.status!=='blocked').length} checks</summary>
      {Object.entries(passes).map(([key,label])=><div key={key} className="opp-check"><h3>{label}</h3>
        {run.checks.filter(c=>c.pass===key).map(c=><div key={c.key}><p>{c.status==='blocked'?'Unavailable · ':''}{c.finding}</p>
         {c.source&&<Link item={c.source}/>}</div>)}</div>)}</details>}
  </>;
}
export function Opportunities({book,runId,legacy,snapshot,today}:{book:string;runId?:string;legacy:ReactNode;snapshot?:string;today:string}) {
  const [list,setList]=useState<Page>(),[detail,setDetail]=useState<Detail>(),[problem,fail]=useState(''),[retry,setRetry]=useState(0);
  const [paging,setPaging]=useState(false);
  const path='/api/research/'+encodeURIComponent(book)+'/opportunities';
  const go=(id:string)=>{window.location.hash='#/intelligence/opportunities/'+book+'/'+id};
  const selected=runId||list?.runs[0]?.id;
  useEffect(()=>{
    const ctl=new AbortController();
    fail('');
    fetch(path,{signal:ctl.signal,cache:'no-store'}).then(r=>{if(!r.ok)throw Error();return r.json()})
      .then(x=>{if(!ctl.signal.aborted)setList(x)})
      .catch(()=>{if(!ctl.signal.aborted)fail('Run history is unavailable.')});
    return ()=>ctl.abort();
  },[path,retry]);
  useEffect(()=>{
    if(!selected)return;
    const ctl=new AbortController();
    fail('');setDetail(undefined);
    fetch(path+'/'+encodeURIComponent(selected),{signal:ctl.signal,cache:'no-store'}).then(r=>{if(!r.ok)throw Error();return r.json()})
      .then(x=>{if(!ctl.signal.aborted)setDetail(x)})
      .catch(()=>{if(!ctl.signal.aborted)fail('This run could not be opened.')});
    return ()=>ctl.abort();
  },[selected,path,retry]);
  async function earlier(){
    if(!list)return;
    setPaging(true);
    try {
      const r=await fetch(path+'?offset='+list.runs.length,{cache:'no-store'});
      if(!r.ok)throw Error();
      const next:Page=await r.json();
      setList({runs:[...list.runs,...next.runs.filter(n=>!list.runs.some(x=>n.id===x.id))],more:next.more});
    }catch{fail('Older runs could not be loaded.')}finally{setPaging(false)}
  }
  const latest=list?.runs[0];
  const active=detail?.run.id===selected?detail:undefined;
  const past=!!active&&(latest?.id!==selected || !snapshot || active.run.snapshotKey!==snapshot ||
    new Date(Date.parse(active.run.cutoff)+14400000).toISOString().slice(0,10)!==today);
  return <div className="opp-page">
    {problem&&<div className="ir-warn" role="alert">{problem} <button onClick={()=>setRetry(retry+1)}>Retry</button></div>}
    {!list&&!problem&&<p>Loading runs…</p>}
    {list&&latest&&<>
      <div className="opp-toolbar"><h2>Opportunities</h2>
        <label>Run <select aria-label="Research run" value={selected} onChange={e=>go(e.target.value)}>
          {selected&&!list.runs.some(r=>r.id===selected)&&<option value={selected}>{active?time(active.run.cutoff):'Earlier run'}</option>}
          {list.runs.map((r,i)=><option value={r.id} key={r.id}>{!i?'Latest · ':''}{time(r.published)} · {r.count} {r.count===1?'idea':'ideas'} · {r.status}</option>)}
        </select></label>
        {selected!==latest.id&&<button onClick={()=>go(latest.id)}>Latest</button>}
      </div>
      <details className="opp-archive"><summary>Browse run history</summary>
        {list.runs.map(r=><button key={r.id} aria-current={r.id===selected} onClick={e=>{go(r.id);e.currentTarget.closest('details')?.removeAttribute('open')}}>
          <small>{time(r.published)} · {r.status}</small>{r.summary}</button>)}
        {list.more&&<button disabled={paging} onClick={earlier}>More runs</button>}
      </details>
      {active?<Results key={active.run.id} data={active} archived={past} go={go}/>:!problem&&<p>Opening run…</p>}
    </>}
    {list&&!latest&&<small>No dedicated runs yet. Existing committee research appears below.</small>}
    {list&&latest?<details className="opp-more"><summary>Earlier committee research</summary><div className="ir-stack">{legacy}</div></details>:list?legacy:null}
  </div>
}
