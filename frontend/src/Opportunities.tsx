import {useEffect, useState, type ReactNode} from 'react';
import './opportunities.css';

type Source={title:string;url:string;date:string};
type Read=Source & {type:string;finding?:string};
type Case={key:string;area:string;reason:string;disposition:string;test?:string;due?:string;outcome?:string;result?:string;benchmark?:string};
type Audit={sources:Read[];cases:Case[];scope:string;stop:string;fallback?:string;gaps:string[];
  waves:{purpose:string;conclusion:string;kind:string}[]};
type Counts={listings:number;countries:number;headlines:number;paired:number;cashScreened:number;feeds:number;publishedFeeds:number;observed:string};
type Live={counts:Counts;due:number;met:number;missed:number;unavailable:string[];upcoming:{key:string;run:string;due?:string}[]};
type Summary={id:string;cutoff:string;published:string;status:string;summary:string;count:number};
type Check={pass:string;key:string;finding:string;source?:Source;status:string};
type Card={symbol:string;listing:string;name:string;kind:string;call:string;currency:string;
  price?:number;quoted?:string;low?:number;high?:number;why:string;risk:string;next:string;
  thesis:string;pricing:string;history:string;historyStatus:string;challenge:string;alternative:string;
  invalidation:string;sources:Source[];valuation?:string;review?:string;exception?:string;fit?:string;fitReason?:string;
  model?:{bear:number;cautious:number;base:number;bull:number;cushionPct:number};
  study?:{rule:string;broad:string;sector:string;limitations:string;episodes:{entry:string;end:string;total:number;broad:number;sector:number;drawdown:number}[]}};
type Change={symbol:string;listing:string;kind:string;source:string;priorCall?:string;
  priorCurrency?:string;priorPrice?:number;priorLow?:number;priorHigh?:number};
type Detail={run:Summary & {snapshotKey:string;previous?:string;cards:Card[];checks:Check[];leads:string[];gap?:string;version?:number;
  audit?:Audit;record?:{sourceReview?:{ledger?:Record<string,Read>}}};coverage?:Counts; changes:Change[]};
type Page={runs:Summary[];more:boolean};
const time=(d:string)=>new Date(d).toLocaleString('en-GB',{day:'numeric',month:'short',year:'numeric',hour:'2-digit',minute:'2-digit',timeZone:'Asia/Yerevan'});
const money=(p:number,currency:string)=>new Intl.NumberFormat('en-US',{style:'currency',currency,maximumFractionDigits:4,minimumFractionDigits:2}).format(p);
function range(low:number|undefined,high:number|undefined,currency:string) {
  if(!high)return 'Pending';
  return low ? money(low,currency)+'–'+money(high,currency) : 'Up to '+money(high,currency);
}
function Link({item}:{item:Source}) {
  if(typeof item.url!=='string'||!item.url.startsWith('https://'))return null;
  return <a href={item.url} target="_blank" rel="noopener noreferrer">{item.title} ↗ <span>{item.date}</span></a>;
}
function StockCard({c,d,archived,forecast}:{c:Card;d?:Change;archived:boolean;forecast?:Case}) {
  const [open,set]=useState(false);
  const status=c.call==='Consider buying'?'buy':c.call==='Watch'?'watch':'review';
  const curr=d?.priorCurrency??c.currency;
  const label=(call:string|undefined)=>c.fit && call==='Consider buying'?'Attractive':call;
  const fit=c.fit==='fits'?'Fits portfolio':c.fit==='blocked'?'Portfolio constraint':'Portfolio fit unknown';
  const delta=d?.kind==='Decision changed'?label(d.priorCall)+' → '+label(c.call):d?.kind;
  const rows=[
    ['The investment case',c.thesis],['Portfolio fit',c.fitReason],
    [forecast?.due?'Review by '+forecast.due:'Next review',forecast?.test],
    ['Stress to upside',c.model&&[c.model.bear,c.model.cautious,c.model.base,c.model.bull].map(p=>money(p,c.currency)).join(' · ')+' with a '+c.model.cushionPct+'% safety margin.'],['What’s priced in?',c.pricing],['How the range was set',c.valuation],
    ['What happened before?',c.history],['Why this stock or ETF?',c.alternative],
    ['What could prove us wrong?',c.challenge],['Independent review',c.review],['Limits of the comparison',c.exception],
    ['When to walk away',c.invalidation]];
  const id='why-'+c.symbol+'-'+c.listing;
  return <article className={'opp-card '+(open?'opp-open':'')}>
    <button className="opp-face" aria-expanded={open} aria-controls={id} onClick={()=>set(!open)}>
      <span className="opp-heading"><span><strong>{c.name}</strong> <span className="opp-symbol">{c.symbol}{c.kind==='ETF'?' · ETF':''}</span></span>
        <span className={'opp-call '+(archived?'archived':status)}>{archived?'Then · ':''}{label(c.call)}</span></span>
      {c.fit && status==='buy'&&<span className="opp-risk">Research only · {fit}</span>}
      <span className="opp-prices"><span><span>Price{c.quoted?' · '+new Date(c.quoted).toLocaleDateString('en-GB',{day:'numeric',month:'short',timeZone:'America/New_York'}):''}</span><b>{c.price?money(c.price,c.currency):'Unavailable'}</b></span>
        <span><span>Buy range</span><b>{range(c.low,c.high,c.currency)}</b></span></span>
      <span className="opp-why">{d && d.kind!=='Unchanged'&&<b>{delta} · </b>}{c.why}</span>
      <span className="opp-risk"><span><b>Risk</b> {c.risk} <b>Next</b> {c.next}</span><span className="opp-expand">{open?'Hide reasoning':'Why?'} <span aria-hidden>{open?'−':'+'}</span></span></span>
    </button>
    <div id={id} hidden={!open} className="opp-research">
      <small>{c.listing} · {c.currency}{c.quoted?' · Quote '+time(c.quoted)+' Yerevan':''}</small>
      {d?.priorCall&&<p className="opp-prior">Previous review · {d.priorCall} · {d.priorPrice?money(d.priorPrice,curr):'Price unavailable'} · Range {range(d.priorLow,d.priorHigh,curr)}</p>}
      {rows.map(([label,body])=>body&&<div key={label}><h3>{label}</h3><p>{body}</p></div>)}
      {c.study&&<details><summary>Historical comparisons · {c.study.episodes.length}</summary>
        <p>{c.study.rule} · {c.study.limitations}</p>
        {c.study.episodes.map(e=><p key={e.entry}>{e.entry} to {e.end} · Return {e.total}% · {c.study?.broad} {e.broad}% · {c.study?.sector} {e.sector}% · Drawdown {e.drawdown}%</p>)}
      </details>}
      <div className="opp-links"><h3>Evidence</h3>{c.sources.map((s,i)=><Link key={i} item={s}/>)}</div>
    </div>
  </article>;
}
const passes:Record<string,string>={global_changes:'Economy & policy',supply:'Supply chains',market:'Market moves',companies:'Company filings',follow_up:'Earlier ideas',exploration:'New areas',bargains:'Overlooked value'};
function Results({data,archived,go}:{data:Detail;archived:boolean;go:(id:string)=>void}) {
  const {run,changes}=data;
  const {audit}=run;
  const reads=audit?.sources??Object.values(run.record?.sourceReview?.ledger??{}).filter(x=>x&&typeof x.title==='string'&&typeof x.url==='string');
  const docs=reads.filter(x=>x.type==='document'||x.type==='documents').length;
  const articles=reads.filter(x=>x.type==='article'||x.type==='articles').length;
  const datasets=reads.filter(x=>x.type==='data'||x.type==='marketData').length;
  const items=run.cards.map(c=>({c,d:changes.find(d=>d.symbol===c.symbol&&d.listing===c.listing)}));
  const show=(xs:typeof items)=>xs.map(({c,d})=><StockCard c={c} d={d} key={c.symbol+':'+c.listing} forecast={audit?.cases.find(x=>x.key===c.listing+':'+c.symbol)} archived={archived}/>);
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
    {reads.length>0&&<details className="opp-more"><summary>Sources read · {docs} document{docs===1?'':'s'} · {articles} article{articles===1?'':'s'} · {datasets} dataset{datasets===1?'':'s'}</summary>
      {reads.map((s,i)=><div className="opp-links" key={i}><Link item={s}/>{s.finding&&<small>{s.finding}</small>}</div>)}
    </details>}
    {audit&&<details className="opp-more"><summary>What was investigated · {audit.cases.length} cases</summary>
      <p>{audit.scope}</p>
      {data.coverage&&<small>Automatic screen at publication · {data.coverage.listings.toLocaleString()} listings · {data.coverage.headlines} headlines</small>}
      {audit.waves.map((w,i)=><p key={i}><b>{w.purpose}</b> {w.conclusion}</p>)}
      {audit.cases.map(x=><div key={x.key}><b>{x.key} · {x.disposition}</b><p>{x.reason}</p>
        {x.result&&<p>{x.outcome} · {x.result}</p>}
        {x.due&&<small>{x.due} · {x.test} · {x.benchmark}</small>}</div>)}
      {audit.gaps.map((g,i)=><p key={i}>{g}</p>)}
      {audit.fallback&&<p>{audit.fallback}</p>}<p><b>Why the search ended</b> {audit.stop}</p>
    </details>}
    {!!run.checks.length&&<details className="opp-more"><summary>Research behind this run · {run.checks.filter(x=>x.status!=='blocked').length} checks</summary>
      {Object.entries(passes).map(([key,label])=><div key={key} className="opp-check"><h3>{label}</h3>
        {run.checks.filter(c=>c.pass===key).map(c=><div key={c.key}><p>{c.status==='blocked'?'Unavailable · ':''}{c.finding}</p>
         {c.source&&<Link item={c.source}/>}</div>)}</div>)}</details>}
  </>;
}
export function Opportunities({book,runId,legacy,snapshot,today}:{book:string;runId?:string;legacy:ReactNode;snapshot?:string;today:string}) {
  const [list,setList]=useState<Page>(),[detail,setDetail]=useState<Detail>(),[problem,fail]=useState(''),[retry,setRetry]=useState(0);
  const [live,setLive]=useState<Live|null>();
  const [paging,setPaging]=useState(false);
  const path='/api/research/'+encodeURIComponent(book)+'/opportunities';
  const go=(id:string)=>{window.location.hash='#/intelligence/opportunities/'+book+'/'+id};
  useEffect(()=>{
    const ctl=new AbortController();
    setLive(undefined);
    fetch(path+'/intake',{signal:ctl.signal,cache:'no-store'}).then(r=>{if(!r.ok)throw Error();return r.json()})
      .then(x=>{if(!ctl.signal.aborted)setLive(x.counts?x:null)})
      .catch(()=>{if(!ctl.signal.aborted)setLive(null)});
    return ()=>ctl.abort();
  },[path,retry]);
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
    active.run.version!==4 && new Date(Date.parse(active.run.cutoff)+14400000).toISOString().slice(0,10)!==today);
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
    {list&&(!latest||latest.id===selected)&&live&&<details className="opp-more">
      <summary>Live screening · {live.counts.listings.toLocaleString()} listings · {live.counts.headlines} headlines · {live.due} due for review</summary>
      <small>Checked {time(live.counts.observed)} Yerevan. These automatic counts are separate from the research above.</small>
      <p>{live.counts.countries} countries · {live.counts.cashScreened} cash-flow estimates · {live.counts.paired} matched price changes</p>
      {!live.counts.paired&&<small>Collecting history for four-week price comparisons.</small>}
      <p>{live.counts.feeds} of {live.counts.publishedFeeds} feeds responding</p>
      {live.unavailable.length>0&&<small>Waiting for {live.unavailable.join(', ')}</small>}
      <p>Resolved forecasts · {live.met} met · {live.missed} missed</p>
      {live.upcoming.map(x=><button key={x.key} onClick={()=>go(x.run)}>{x.key} · {x.due??'Earlier idea'} ↗</button>)}
    </details>}
    {live===null&&<small>Live screening is unavailable. <button onClick={()=>setRetry(retry+1)}>Retry</button></small>}
    {list&&!latest&&<small>No dedicated runs yet. Existing committee research appears below.</small>}
    {list&&latest?<details className="opp-more"><summary>Earlier committee research</summary><div className="ir-stack">{legacy}</div></details>:list?legacy:null}
  </div>
}
