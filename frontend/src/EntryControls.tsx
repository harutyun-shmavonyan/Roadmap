import { useEffect, useState } from 'react';
import type { PortfolioDto } from './types';
import { available, emptyLimits, type Limits, type EntryBand, type Size } from './entryPlan';

const fmt=(n:number)=>n.toLocaleString('en-US',{maximumFractionDigits:4});
export function useBudget(key:string) {
  const [state,set]=useState({key,limits:emptyLimits});
  // Don't carry new money over to a different report or account.
  const limits=state.key===key?state.limits:emptyLimits;
  return {limits,update:(next:Limits)=>set({key,limits:next})};
}

export function Budget({book,count,limits,update}:{book:PortfolioDto;count:number;limits:Limits;update:(l:Limits)=>void}) {
  const cash=available(book,limits);
  const tracked=book.summary.cash;
  const currency=book.baseCurrency;
  function field(label:string,key:keyof Limits,placeholder:string) {
    return <label>{label}<input type="number" inputMode="decimal" step="any" min={0} max={key==='weight'?100:undefined}
      value={limits[key]} placeholder={placeholder} onChange={e=>update({...limits,[key]:e.target.value})}/></label>;
  }
  return <section className="ir-panel ir-budget">
    <div className="ir-spread">
      <div><h3>How much can you invest?</h3>
      <small>{tracked==null?'Enter new money available for this report.':'Ledger cash · '+fmt(tracked)+' '+currency+'. You can set a smaller budget.'}</small></div>
      {field('Available cash ('+currency+')','budget',tracked==null?'Enter amount':String(tracked))}
    </div>
    {tracked!=null&&Number(limits.budget)>tracked&&<small>Budget capped at available ledger cash.</small>}
    <small>{cash!=null&&count>0&&<>Up to {fmt(Math.floor(cash*100/count)/100)} {currency} per proposal. </>}
      {count>1&&<>Cash is split equally across {count} Buy/Add proposals. Unused portions stay in cash. </>}
      Whole shares at the highest entry price, before fees. This estimate places no orders.</small>
    <details className="ir-proof"><summary><strong>Optional limits</strong><span>Concentration and downside</span></summary>
      <div className="ir-grid">{field('Maximum in one stock (%)','weight','No limit')}
        {field('Bear-case loss on new shares ('+currency+')','loss','No limit')}</div>
      <small>Weight includes shares already owned and available cash. Loss uses the bear valuation for each new purchase. Actual losses can be greater. Inputs stay on this page until refresh.</small>
    </details>
  </section>;
}

const rangePrice=new Intl.NumberFormat('en-US',{minimumFractionDigits:2,maximumFractionDigits:4});
const displayDay=new Intl.DateTimeFormat('en-GB',{day:'numeric',month:'short',year:'numeric',timeZone:'UTC'});

type EntryProps={
  entry?:EntryBand|null; size:Size; currency?:string; watch:boolean;
  reportDay:string; today:string; full?:boolean; closeWhen?:string|null; closeOn?:string|null; trigger?:string;
};
export function EntryReadout({entry,size,currency,watch,reportDay,today,closeWhen,closeOn,trigger,full=false}:EntryProps) {
  const {shares,cost,loss,weight,quote,date}=size;
  return <span className="ir-entry">
    <span className="ir-entry-fields">
      <span><small>{watch?'Watch range':'Buy range'}</small>
        {entry?<b>{rangePrice.format(entry.low)}–{rangePrice.format(entry.high)} {currency}</b>:<strong>No range set</strong>}
      </span>
      <span><small>Last reviewed</small>
        <time dateTime={reportDay}>{displayDay.format(new Date(reportDay+'T00:00:00Z'))}</time>
      </span>
    </span>
    {closeOn&&<span>{closeOn<=today?'Closed':'Closes'} · <time dateTime={closeOn+'T00:00:00+04:00'}>{displayDay.format(new Date(closeOn+'T00:00:00Z'))} · 00:00 Yerevan</time></span>}
    {closeWhen?<span><strong>Close if confirmed</strong> · {closeWhen}</span>:
      trigger&&<span><strong>Review trigger</strong> · {trigger}</span>}
    {(!watch||full)&&<span>{size.status}{shares!=null&&<> · <b>{shares} {shares===1?'share':'shares'}</b> · {fmt(cost!)} {currency}</>}</span>}
    {full&&entry&&<>
      {watch?<span>If the price reaches this range, reassess the investment. A purchase requires a separate Buy recommendation.</span>:
        <span>Maximum entry · {fmt(entry.high)} {currency}{quote!=null&&<> · Reference {fmt(quote)} on {date}</>}</span>}
      {shares!=null&&<span>Estimated loss at bear value · {fmt(loss!)} {currency}
        {weight!=null&&<> · Direct weight after purchase {fmt(Math.round(weight*100)/100)}%</>}</span>}
      <span>{entry.rationale}</span>
      {!watch&&<span>Check the current price before acting. Below the range, reassess the thesis. Above it, wait.</span>}
    </>}
  </span>;
}

// An open standalone app keeps running its original JS across deployments.
// Compare the module URL without executing the fetched page or dropping unsaved work.
export function ReleaseNotice() {
  const [ready,setReady]=useState(false);
  useEffect(()=>{
    const selector='script[type="module"][src]';
    const current=document.querySelector(selector)?.getAttribute('src');
    if(!current?.startsWith('/assets/'))return;
    const controller=new AbortController();
    async function check(){
      if (document.hidden) return;
      try {
        const r=await fetch('/',{cache:'no-store',signal:controller.signal,redirect:'error'});
        if(!r.ok)return;
        const next=new DOMParser().parseFromString(await r.text(),'text/html').querySelector(selector)?.getAttribute('src');
        if(next?.startsWith('/assets/')&&next!==current)setReady(true);
      } catch { /* Keep the loaded page available while offline. */ }
    }
    void check();
    const timer=window.setInterval(check,300000);
    document.addEventListener('visibilitychange',check);
    return ()=>{controller.abort();window.clearInterval(timer);document.removeEventListener('visibilitychange',check)};
  },[]);
  return ready?<div className="ir-spread ir-warn" role="status">An update is available. Save any notes first.
    <button onClick={()=>window.location.reload()}>Reload app</button></div>:null;
}
