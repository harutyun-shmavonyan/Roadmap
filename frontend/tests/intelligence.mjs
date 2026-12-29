// Run after npm run build with node tests/intelligence.mjs. No server or account needed.
import { chromium } from 'playwright';
import { strict as assert } from 'node:assert';
import { resolve } from 'node:path';

const day = new Date(Date.now()+4*3600000).toISOString().slice(0,10);
const past = '2024-01-01';
const calls = ['buy','add','trim','exit','hold','review','watch'].map((action,i)=>({
  symbol:'TEST'+i, action, priority:'normal', change:'Case '+i, sources:[],
  thesis:'Example thesis', referencePrice:100, priceDate:day, horizon:'12 months',
  value:{currency:'USD',bear:80,base:120,bull:150,method:'Model'}
}));
const holdings = calls.slice(1,-1).map(({symbol})=>({symbol,quantity:1,price:100,priceDate:day,weight:20}));
const book = {id:'p',name:'Test',baseCurrency:'USD',summary:{unpriced:[],marketValue:500,totalValue:500},
  positions:holdings.map(h=>({...h,instrument:{symbol:h.symbol,name:'Company',currency:'USD',lastPrice:100,lastPriceDate:day}})),
  allocation:{byHolding:[],bySector:[],byCurrency:[]}};
const desk = {day,snapshotKey:'s',jobs:[{job:'news',day,due:day,gaps:1,items:1}],
  rows:[{symbol:'BOOK',day,job:'industry',note:{finding:'Test industry',sources:[]}}],
  queue:holdings.map(h=>({...h,missing:[],values:[80,120,150],method:'model'}))};
const history = ['latest','archive'].map((id,i)=>({id,day:i?past:day,headline:id,published:day}));
const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH});
try {
  for (const width of [390,1280]) {
    const page=await browser.newPage({viewport:{width,height:850}});
    page.setDefaultTimeout(4000);
    const errors=[];
    page.on('pageerror',e=>errors.push(e.message));
    let mode='current';
    await page.route('**/*',route=>{
      const {origin,pathname}=new URL(route.request().url());
      if(origin!=='http://local.test')return route.abort();
      if(pathname==='/'||pathname.startsWith('/assets/'))
        return route.fulfill({path:resolve('dist',pathname==='/'?'index.html':pathname.slice(1))});
      const json={
        '/api/auth/state':{authenticated:true},'/api/roadmaps':[],
        '/api/portfolio/portfolios':[book],'/api/portfolio/portfolios/p':book,
        '/api/research/p/':{history:mode==='empty'?[]:history,events:[]},'/api/research/p/desk':desk,
        '/api/research/p/analysis':{pairs:[],funds:[],overlap:{},combined:[],measured:[],unscored:[],actual:{},candidates:0},
      }[pathname];
      if(json)return route.fulfill({json});
      const id=pathname.split('/').pop();
      if(['archive','latest'].includes(id))return route.fulfill({json:{brief:{id,published:day,
        snapshot:{holdings,key:mode==='changed'?'old':'s'},
        report:{headline:id,summary:'Portfolio summary',macro:'Macro update',risk:'Exposure review',day:id==='archive'||mode==='late'?past:day,warnings:[],sources:[],calls}},decisions:[]}});
      return route.abort();
    });
    const root=page.locator('.ir-root');
    const tab=name=>root.locator('.ir-nav').getByText(name,{exact:true}).click();
    const show=label=>root.getByText(label,{exact:true}).first().waitFor({state:'visible'});
    const expand=label=>root.locator('summary').filter({hasText:label}).first().click();
    const layout=async()=>assert.deepEqual(await root.locator('.ir-nav,.ir-body').evaluateAll(ns=>ns.map(n=>n.scrollWidth<=n.clientWidth+1)),[true,true]);
    await page.goto('http://local.test/#/intelligence');
    await show('Proposed changes · 4');
    assert.deepEqual(await root.locator('.ir-nav button').allTextContents(),['Today','Portfolio','Opportunities','Track Record']);
    assert.equal(await root.getByText('Case 4',{exact:true}).isVisible(),false);
    await expand('Hold · 1'); await show('Case 4'); await show('Needs review · 1'); await show('Watch · 1');
    await layout(); await expand('Research coverage'); await show('Research jobs'); await expand('Research coverage');
    await tab('Portfolio'); await show('Current holdings'); await expand('Risk and exposure'); await show('Stress test');
    await expand('Allocation'); await show('Capital allocation'); await expand('Compare valuations'); await show('Latest model inputs'); await layout();
    await tab('Opportunities'); await show('New ideas · 2'); await expand('Industry radar'); await show('Structural changes and market screening');
    await expand('Compare valuations'); await show('Latest model inputs'); await layout();
    await root.getByText('Case 0',{exact:true}).click(); await show('Entry and position size'); await show('Valuation · USD per share');
    await root.getByText('← Back to Opportunities').click();
    await tab('Track Record'); await show('Recommendation outcomes'); await show('Decision history');
    await root.locator('.ir-log').filter({hasText:'archive'}).click(); await show('Archived report · '+past);
    await root.getByText('Case 0',{exact:true}).click(); await show('Archived report · '+past);
    await root.getByText('Back to Track Record').click(); await show('Published reports');
    calls[4].priority='high';
    await page.reload();await show('Case 4');calls[4].priority='normal';
    for(mode of ['late','changed','empty']){
      await page.reload();await root.locator('.ir-hero').waitFor(); await tab('Opportunities');
      if(mode==='empty')await show('Awaiting a published review.');
      else {await show('Previous ideas · 2');await root.getByRole('status').waitFor();}
    }
    assert.deepEqual(errors,[]); console.log('Passed at '+width+'px'); await page.close();
  }
} finally { await browser.close(); }
