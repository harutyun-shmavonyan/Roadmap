import type { PortfolioDto } from './types';

export type EntryBand = {low:number; high:number; rationale:string; validThrough:string};
export type Limits = {budget:string; weight:string; loss:string};
export const emptyLimits:Limits = {budget:'',weight:'',loss:''};
type Call = {
  symbol:string; action:string; entry?:EntryBand|null; referencePrice?:number; priceDate?:string;
  value?:{currency:string; bear:number; base:number};
};
type Input = {
  book:PortfolioDto; limits:Limits; count:number; today:string; blocked?:string;
};
export type Size = {
  status:string; shares?:number; cost?:number; loss?:number; weight?:number; quote?:number; date?:string;
};

export function available(book:PortfolioDto, limits:Limits) {
  const cash=book.summary.cash;
  const budget=limits.budget===''?cash:Number(limits.budget);
  if (budget==null || !Number.isFinite(budget) || budget<0) return null;
  return Math.max(0,Math.min(budget,cash??budget));
}

// Split one cash pool across all proposed purchases. A blocked idea's portion
// stays in cash. Test every constraint at the top of the entry band.
export function sizeEntry(c:Call,{book,limits,count,today,blocked}:Input):Size {
  const band=c.entry, v=c.value;
  if (blocked) return {status:blocked};
  if (!band) return {status:'No supported range in this report'};
  if (band.validThrough!==today) return {status:'Expired · await a fresh review'};
  if (c.action!=='buy' && c.action!=='add') return {status:'Watch only · no purchase proposed'};
  if (!v || !(band.low>0 && band.high>band.low && band.high<v.base && band.high>v.bear && v.bear>=0))
    return {status:'Recheck valuation'};
  const p=book.positions.find(x=>x.instrument.symbol===c.symbol);
  if ((c.action==='add')!==!!p) return {status:'Holdings changed · refresh'};
  if (v.currency!==book.baseCurrency || (p && p.instrument.currency!==v.currency))
    return {status:'Currency conversion required'};
  const quote=p?p.instrument.lastPrice:c.referencePrice;
  const date=p?p.instrument.lastPriceDate:c.priceDate;
  const age=date?(Date.parse(today)-Date.parse(date))/86400000:NaN;
  if (!quote || !date || !(age>=0 && age<=5)) return {status:'Quote unavailable or stale'};
  if (quote>band.high) return {quote,date,status:'Above range · wait'};
  if (quote<band.low) return {quote,date,status:'Below range · reassess thesis'};
  const cash=available(book,limits);
  if (cash==null) return {quote,date,status:'Enter available cash to size'};
  const cap=Number(limits.weight), lossLimit=Number(limits.loss);
  if ((limits.weight!=='' && !(cap>0 && cap<=100)) ||
      (limits.loss!=='' && !(lossLimit>=0 && Number.isFinite(lossLimit))))
    return {quote,date,status:'Check your optional limits'};
  const price=band.high;
  const perShareLoss=price-v.bear;
  // For a book without tracked cash, the entered amount is new money.
  const priced=book.summary.unpriced.length===0 && (!p || p.marketValue!=null);
  const existing=(p?.quantity??0)*price;
  const total=book.summary.marketValue-(p?.marketValue??0)+existing+(book.summary.cash??cash);
  if (cap && (!priced || !(total>0))) return {quote,date,status:'Missing prices for weight limit'};
  const allowance=cash/Math.max(1,count);
  const room=cap?Math.max(0,total*cap/100-existing):Infinity;
  const lossRoom=limits.loss===''?Infinity:lossLimit;
  // Normalize sub-cent representation errors for supported four-decimal prices.
  const units=(n:number)=>Math.round(n*10000);
  const floorUnits=(n:number)=>Math.floor(n*10000+1e-7);
  const unitLoss=Math.ceil(perShareLoss*10000-1e-7);
  const shares=Math.max(0,Math.min(Math.floor(floorUnits(allowance)/units(price)),
    Math.floor(floorUnits(room)/units(price)),
    Math.floor(floorUnits(lossRoom)/unitLoss)));
  if (!Number.isSafeInteger(shares)) return {quote,date,status:'Check cash and price inputs'};
  const cost=units(shares*price)/10000;
  const loss=units(shares*perShareLoss)/10000;
  const weight=priced && total>0?(existing+cost)/total*100:undefined;
  const status=shares===0?(room<price?'Position limit reached':lossRoom<perShareLoss?'Loss limit reached':'Insufficient cash for one share')
    :cap && limits.loss!==''?'Fits your limits':'Affordable quantity';
  return {quote,date,shares,cost,loss,weight,status};
}
