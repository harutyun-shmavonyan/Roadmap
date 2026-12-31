// Run after npm run build with node tests/intelligence.mjs. No server or account needed.
import { chromium } from 'playwright';
import { strict as assert } from 'node:assert';
import { resolve } from 'node:path';

const day = new Date(Date.now()+4*3600000).toISOString().slice(0,10);
const past = '2024-01-01';
const calls = ['buy','add','trim','exit','hold','review','watch'].map((action,i)=>({
  symbol:'TEST'+i, action, priority:'normal', change:'Case '+i, sources:[],
  thesis:'Example thesis', referencePrice:100, priceDate:day, horizon:'12 months',
  entry:['buy','add','watch'].includes(action)?{low:90,high:110,validThrough:day,rationale:'Research explaining both bounds and the downside.'}:null,
  invalidation:'Sales fall',value:{currency:'USD',bear:80,base:120,bull:150,method:'Model'}
}));
const holdings = calls.slice(1,-1).map(({symbol})=>({symbol,quantity:1,price:100,priceDate:day,weight:20}));
const book = {id:'p',name:'Test',baseCurrency:'USD',summary:{unpriced:[],marketValue:500,totalValue:500},
  positions:holdings.map(h=>({...h,marketValue:100,instrument:{symbol:h.symbol,name:'Company',currency:'USD',lastPrice:100,lastPriceDate:day}})),
  allocation:{byHolding:[],bySector:[],byCurrency:[]}};
const desk = {day,snapshotKey:'s',jobs:[{job:'news',day,due:'2099-01-01',gaps:0,items:1}],
  ideaGaps:[{symbol:'TEST0',status:'shortlist',missing:[]}],
  rows:[{symbol:'BOOK',day,job:'industry',note:{finding:'Test industry',sources:[]}}],
  queue:holdings.map(h=>({...h,missing:[],values:[80,120,150],method:'model'}))};
const history = ['latest','archive'].map((id,i)=>({id,day:i?past:day,headline:id,published:day}));
const browser = await chromium.launch({executablePath:process.env.CHROMIUM_PATH});
try {
  for (const width of [428,1280]) {
    const page=await browser.newPage({viewport:{width,height:926},colorScheme:width===428?'dark':'light',timezoneId:'America/Los_Angeles'});
    page.setDefaultTimeout(9000);
    const errors=[];
    page.on('pageerror',e=>errors.push(e.message));
    let mode='current';
    const onlyWatch=Array.from({length:7},(_,i)=>({...calls[6],symbol:'WATCH'+i,
      change:'Review the next earnings release and confirm whether operating margins and free cash flow have improved.',
      closeWhen:i===0?'Revenue falls for two quarters.':null,
      entry:i<2?{...calls[6].entry,low:90.1}:null}));
    const expiration=new Date(Date.parse(day+'T00:00:00Z')+86400000).toISOString().slice(0,10)+'T00:00:00+04:00';
    const stamp=day+'T06:00:00Z';
    const current={id:'r2',status:'complete',cutoff:stamp,published:stamp,count:1,summary:'Orders rose. The price entered the range.'};
    const prior={...current,id:'r1',summary:'Previously above the range.'};
    const testCard={name:'Luma Pumps',symbol:'LMP',listing:'XNAS',kind:'Stock',call:'Watch',price:86,currency:'USD',quoted:stamp,
      low:81,high:90,why:'Customers renewed existing orders.',risk:'Order cancellations.',next:'May order book.',thesis:'Equipment demand may rise.',
      challenge:'Lead times are shorter.',history:'Two prior cycles.',pricing:'Margins may fall.',alternative:'ETF is diversified.',
      invalidation:'Contracts expire.',valuation:'Discounted scenario values.',sources:[{title:'Issuer report',url:'https://example.org',date:day}]};
    const continuing=[calls[0],calls[6]].map(call=>({briefId:'archive',day:past,call}));
    await page.route('**/*',route=>{
      const {origin,pathname}=new URL(route.request().url());
      if(origin!=='http://local.test')return route.abort();
      if(mode==='release'&&pathname==='/')return route.fulfill({contentType:'text/html',body:'<script type="module" src="/assets/index-other.js"></script>'});
      if(pathname==='/'||pathname.startsWith('/assets/'))
        return route.fulfill({path:resolve(process.env.TEST_DIST||'dist',pathname==='/'?'index.html':pathname.slice(1))});
      const json={
        '/api/auth/state':{authenticated:true},'/api/roadmaps':[],
        '/api/portfolio/portfolios':[book],'/api/portfolio/portfolios/p':book,
        '/api/research/p/':{history:mode==='empty'?[]:history,events:[]},'/api/research/p/desk':desk,'/api/research/p/opportunities':{runs:mode==='runs'?[current,prior]:[],more:false},
        '/api/research/p/opportunities/intake':{counts:{listings:6152,headlines:201,countries:51,observed:stamp,feeds:25,publishedFeeds:29,cashScreened:440,paired:0},due:2,met:1,missed:2,unavailable:['test'],upcoming:[]},
        '/api/research/p/opportunities/r2':{run:{...current,version:4,previous:'r1',snapshotKey:'s',
          audit:{scope:'Filtered industrials',stop:'Investigated all material leads.',gaps:[],waves:[],
            cases:[{key:'XNAS:LMP',disposition:'card',reason:'Expansion',test:'Confirm shipments',due:'2030-01-01'}],
            sources:['document','article','data'].map(type=>({...testCard.sources[0],type,finding:'Read '+type}))},
          cards:[{...testCard,fit:'unassessed',fitReason:'Funding unknown',call:'Consider buying'}],checks:[],leads:[]},changes:[{symbol:'LMP',listing:'XNAS',kind:'Price crossed range',priorPrice:94,priorCall:'Watch'}]},
        '/api/research/p/opportunities/r1':{run:{...prior,snapshotKey:'s',record:{sourceReview:{ledger:{legacy:{...testCard.sources[0],type:'documents'}}}},cards:[{...testCard,price:94}],checks:[],leads:[]},changes:[]},
        '/api/research/p/analysis':{pairs:[],funds:[],overlap:{},combined:[],measured:[],unscored:[],actual:{},candidates:0},
      }[pathname];
      if(json)return route.fulfill({json});
      const id=pathname.split('/').pop();
      if(['archive','latest'].includes(id))return route.fulfill({json:{continuing:mode==='carry'&&id==='latest'?continuing:[],brief:{id,published:day,
        snapshot:{holdings,key:mode==='changed'?'old':'s'},
        report:{headline:id,summary:'Portfolio summary',macro:'Macro update',risk:'Exposure review',day:id==='archive'||mode==='late'?past:day,warnings:[],sources:[],calls:mode==='carry'&&id==='latest'?calls.slice(1,-1):mode==='watchOnly'?[...calls.slice(1,-1),...onlyWatch]:calls}},decisions:[]}});
      return route.abort();
    });
    const root=page.locator('.ir-root');
    const tab=name=>root.locator('.ir-nav').getByText(name,{exact:true}).click();
    const show=label=>root.getByText(label,{exact:true}).first().waitFor({state:'visible'});
    const expand=label=>root.locator('summary').filter({hasText:label}).first().click();
    const layout=async()=>assert.deepEqual(await root.locator('.ir-nav,.ir-body').evaluateAll(ns=>ns.map(n=>n.scrollWidth<=n.clientWidth+1)),[true,true]);
    await page.goto('http://local.test/#/intelligence');
    await show('Proposed changes · 4');
    assert.deepEqual(await root.locator('.ir-nav button').allTextContents(),['Today','Opportunities','Track Record']);
    const first=root.locator('button.ir-row:visible').filter({hasText:'TEST0'}).first();
    const qty=async (pattern)=>assert.match(await first.innerText(),pattern);
    await qty(/Enter available cash/);
    await root.getByLabel('Available cash (USD)').fill('1000');
    await qty(/4 shares.*440 USD/);
    await expand('Optional limits');
    await root.getByLabel('Maximum in one stock').fill('15');
    await root.getByLabel('Bear-case loss on new shares').fill('40');
    await qty(/1 share .*110 USD/);
    await root.getByLabel('Bear-case loss on new shares').fill('0');
    await qty(/0 shares/);
    await root.getByLabel('Bear-case loss on new shares').fill('90');
    await qty(/2 shares/);
    assert.equal(await root.getByText('Case 4',{exact:true}).isVisible(),false);
    await expand('Hold · 1'); await show('Case 4'); await show('Needs review · 1'); await show('Watch · 1');
    await layout(); await expand('Research coverage'); await show('Research jobs'); await expand('Research coverage');
    await tab('Track Record'); await expand('Risk and exposure'); await show('Stress test');
    await expand('Allocation'); await show('Capital allocation'); await layout();
    await tab('Opportunities'); await show('Open ideas · 2'); await expand('Industry radar'); await show('Structural changes and market screening');
    await expand('Compare valuations'); await show('Latest model inputs'); await layout();
    await qty(/2 shares/);
    await show('Buy · 1');await show('Watch · 1');
    await first.getByText('Buy range',{exact:true}).waitFor();
    await first.click(); await show('Entry and position size'); await show('Valuation · USD per share');
    await show('Estimated loss at bear value · 60 USD · Direct weight after purchase 14.67%');
    await root.getByText('← Back to Opportunities').click();
    await tab('Track Record'); await show('Recommendation outcomes'); await show('Decision history');
    await root.locator('.ir-log').filter({hasText:'archive'}).click(); await show('Archived report · '+past);
    await qty(/Archived · no current size/);
    await first.click(); await show('Archived report · '+past);
    await root.getByText('Back to Track Record').click(); await show('Published reports');
    calls[4].priority='high';
    await page.reload();await show('Case 4');calls[4].priority='normal';
    book.summary.cash=300;
    await page.reload();await show('Proposed changes · 4');await qty(/1 share .*110 USD/);
    await root.getByLabel('Available cash (USD)').fill('10000');await qty(/1 share .*110 USD/);
    calls[0].referencePrice=120;
    await page.reload();await show('Proposed changes · 4');await qty(/Above range/);
    calls[0].referencePrice=89;
    await page.reload();await show('Proposed changes · 4');await qty(/Below range/);
    calls[0].referencePrice=100;
    calls[0].priceDate=past;
    await page.reload();await show('Proposed changes · 4');await qty(/stale/);
    calls[0].priceDate=day;
    desk.ideaGaps[0].missing=['challenge'];
    await page.reload();await show('Proposed changes · 4');await qty(/Research incomplete/);
    desk.ideaGaps[0].missing=[];
    const entry=calls[0].entry; delete calls[0].entry;
    await page.reload();await show('Proposed changes · 4');await qty(/No entry plan in the original report/);
    calls[0].entry=entry;delete book.summary.cash;
    for(mode of ['late','changed','empty']){
      await tab('Today');await page.reload();await root.locator('.ir-hero').waitFor(); await tab('Opportunities');
      if(mode==='empty')await show('Awaiting a published review.');
      else {await show('Open ideas · 2');await show('Buy · 0');await show('Review · 1');await root.getByRole('status').waitFor();}
    }
    mode='carry';
    await tab('Today');await page.reload();await show('Proposed changes · 3');await tab('Opportunities');
    await show('Open ideas · 2');await show('Buy · 0');await show('Watch · 1');await show('Review · 1');
    await show('Previous Buy · fresh review required');
    assert.equal(await root.locator('.ir-budget').count(),0);
    await root.locator('button.ir-row:visible').filter({hasText:'TEST6'}).click();
    await show('Archived report · '+past);await show('Watch conditions');
    await root.getByText('← Back to Opportunities').click();await show('Open ideas · 2');
    mode='watchOnly';
    await tab('Today');await page.reload();await show('Watch · 7');await tab('Opportunities');
    await show('Buy · 0');await show('Watch · 7');await layout();
    const visibleRows=root.locator('button.ir-row:visible');
    assert.equal(await visibleRows.count(),7);
    assert.equal(await visibleRows.getByText('Watch range',{exact:true}).count(),7);
    assert.equal(await visibleRows.getByText('90.10–110.00 USD',{exact:true}).count(),2);
    assert.equal(await visibleRows.getByText('No range set',{exact:true}).count(),5);
    assert.equal(await visibleRows.getByText('Last reviewed',{exact:true}).count(),7);
    assert.deepEqual(await visibleRows.locator('time').evaluateAll(nodes=>nodes.map(n=>n.dateTime)),Array(7).fill(day));
    await show('Close if confirmed');
    assert.equal(await root.locator('.ir-budget').count(),0);
    await visibleRows.nth(2).click();await show('Watch conditions');await show('No range set');await show('Last reviewed');
    await root.getByText('← Back to Opportunities').click();
    await visibleRows.first().click();await show('Watch only · no purchase proposed');
    assert.equal(await root.getByText(/Maximum entry/).count(),0);
    await root.getByText('← Back to Opportunities').click();
    await page.clock.setFixedTime(new Date(expiration));
    await page.evaluate(()=>document.dispatchEvent(new Event('visibilitychange')));
    await root.getByRole('status').waitFor();await show('Open ideas · 7');
    assert.equal(await visibleRows.count(),7);
    assert.equal(await visibleRows.getByText(/Expir/).count(),0);
    assert.equal(await visibleRows.getByText('90.10–110.00 USD',{exact:true}).count(),2);
    onlyWatch[2].closeOn=expiration.slice(0,10);
    onlyWatch[3].closeOn='2099-06-01';
    await tab('Today');await page.reload();await show('Watch · 6');await tab('Opportunities');
    await show('Open ideas · 6');
    assert.equal(await visibleRows.getByText('WATCH2',{exact:true}).count(),0);
    assert.equal(await visibleRows.locator('time[datetime="2099-06-01T00:00:00+04:00"]').count(),1);
    await layout();
    await tab('Track Record');await root.locator('.ir-log').filter({hasText:'latest'}).click();
    await show('Archived report · '+day);await show('WATCH2');
    mode='runs';
    await tab('Opportunities');
    await show(current.summary);
    await show('Attractive');await show('Research only · Portfolio fit unknown');
    await show('Sources read · 1 document · 1 article · 1 dataset');
    await root.locator('summary').filter({hasText:'What was investigated'}).click();
    await show('Why the search ended Investigated all material leads.');
    await root.locator('summary').filter({hasText:'Live screening'}).click();
    await show('25 of 29 feeds responding');
    await root.locator('.opp-face').first().click();
    await show('What could prove us wrong?'); await show('Two prior cycles.');await show('Lead times are shorter.');
    await layout();
    if(process.env.CAPTURE) await page.screenshot({path:process.env.CAPTURE+'/'+width+'.png'});
    await root.getByLabel('Research run').selectOption('r1');
    await show(prior.summary);await show('$94.00');await show('Sources read · 1 document · 0 articles · 0 datasets');
    assert.equal(await root.locator('summary').filter({hasText:'Live screening'}).count(),0);
    await page.reload();await show(prior.summary);await show('$94.00');
    await root.getByRole('button',{name:'Latest',exact:true}).click();
    await show(current.summary);await show('$86.00');
    await layout();
    mode='release';
    await page.evaluate(()=>document.dispatchEvent(new Event('visibilitychange')));
    await show('Reload app');
    assert.deepEqual(errors,[]); console.log('Passed at '+width+'px'); await page.close();
  }
} finally { await browser.close(); }
