#!/usr/bin/env python3
"""Real REST + MCP regression tests against an isolated, disposable Postgres database.
Usage: BASE=http://127.0.0.1:5056 python3 .github/reading-test/run.py
The app must be running with AUTH_PASSWORD=reading-test and MCP_OPEN=true.
Never run this against production: the suite creates and revises fixture editions.
"""
import json, os, urllib.request, urllib.error, uuid, datetime
BASE = os.environ.get('BASE', 'http://127.0.0.1:5056')
assert BASE.startswith(('http://127.0.0.1:', 'http://localhost:')), 'Local test server required'
token = None

def req(method, path, data=None, expected=200):
    headers = {'Content-Type':'application/json'}
    if token: headers['Authorization'] = 'Bearer ' + token
    r = urllib.request.Request(BASE+path, data=json.dumps(data).encode() if data is not None else None, headers=headers, method=method)
    try:
        with urllib.request.urlopen(r) as f: status, body = f.status, f.read()
    except urllib.error.HTTPError as e: status, body = e.code, e.read()
    assert status == expected, (method, path, status, expected, body[:1000])
    return json.loads(body) if body else None

def mcp(name, args={}):
    r=urllib.request.Request(BASE+'/mcp', data=json.dumps({'jsonrpc':'2.0','id':1,'method':'tools/call','params':{'name':name,'arguments':args}}).encode(), headers={'Content-Type':'application/json','Accept':'application/json, text/event-stream'})
    with urllib.request.urlopen(r) as f: body=f.read().decode()
    data=json.loads(body if body.lstrip().startswith('{') else next(line[5:] for line in body.splitlines() if line.startswith('data:')))
    assert 'error' not in data, data
    return json.loads(data['result']['content'][0]['text'])

def ok(message): print('PASS', message, flush=True)
req('GET','/api/reading/editions',expected=401)
token=req('POST','/api/auth/login',{'password':'reading-test'})['token']
ok('REST requires authentication')
start=req('GET','/api/reading/context')
contract=mcp('get_reading_contract')
article=contract['evaluation']; article['evaluationKey']='test-'+uuid.uuid4().hex
article.update(url='https://example.org/reading-test?utm_source=feed', title='Test original', section='exploration', explorationKind='distant')
original=req('POST','/api/reading/evaluations',article)
retry=req('POST','/api/reading/evaluations',article)
assert original['id']==retry['id']
assert original['article']['url']=='https://example.org/reading-test'
ok('idempotent evaluation and canonical URL')
wrong={**article,'access':'excerpt','evaluationKey':uuid.uuid4().hex}
req('POST','/api/reading/evaluations',wrong,400)
wrong={**article,'scores':{**article['scores'],'evidence':{'value':2,'reason':'Unsupported'}},'evaluationKey':uuid.uuid4().hex}
req('POST','/api/reading/evaluations',wrong,400)
req('POST','/api/reading/evaluations',{**article,'title':'Changed'},400)
req('POST','/api/reading/evaluations',{**article,'url':'javascript:alert(1)'},400)
req('POST','/api/reading/evaluations',{**article,'evaluationKey':uuid.uuid4().hex,'category':None},400)
req('POST','/api/reading/evaluations',{**article,'evaluationKey':uuid.uuid4().hex,'score':None},400)
req('POST','/api/reading/evaluations',{**article,'evaluationKey':uuid.uuid4().hex,'category':'sports'},400)
req('POST','/api/reading/evaluations',{**article,'evaluationKey':uuid.uuid4().hex,'score':101},400)
req('POST','/api/reading/evaluations',{**article,'evaluationKey':uuid.uuid4().hex,'url':'https://example.org/uncategorized','category':'other'})
ok('rejects weak evidence, excerpt originals, mutable keys, unsafe URLs and a missing or unknown category/score')
now=datetime.datetime.now(datetime.timezone.utc)
day=(now+datetime.timedelta(hours=4)).date().isoformat()
edition={'issueDate':day,'title':'Morning Read fixture','coveredFrom':start['since'],'coveredUntil':now.isoformat(),'evaluationIds':[original['id']],'editorNote':'Test fixture only'}
published=req('POST','/api/reading/editions',edition)
e=published['edition']
assert not e['isRead']
assert req('GET','/api/reading/context')['anchor']=='cold-start'
assert req('GET','/api/reading/context')['since']==start['since']
ok('publishing does not advance cold-start checkpoint')
req('POST',f"/api/reading/editions/{e['id']}/read",{'isRead':True,'expectedRevision':e['revision']})
assert req('GET','/api/reading/context')['anchor']=='last-read'
assert req('POST','/api/reading/editions',edition)['edition']['isRead']
ok('only marking read advances checkpoint; exact publish retry preserves read')
feedback=req('PATCH',f"/api/reading/evaluations/{original['id']}/feedback",{'worthTime':'no','understanding':'known'})
req('PATCH',f"/api/reading/evaluations/{original['id']}/feedback",{'note':'Empty after reading'})
revision_article={**article,'evaluationKey':uuid.uuid4().hex,'whyRead':'New assessment'}
revision=mcp('save_reading_evaluation',{'evaluation_json':json.dumps(revision_article)})
replacement={**edition,'evaluationIds':[revision['id']],'expectedRevision':e['revision']}
r=req('POST','/api/reading/editions',replacement)
assert r['edition']['revision']==2 and not r['edition']['isRead']
assert r['feedback'][0]['response']['worthTime']=='no'
assert r['feedback'][0]['response']['note']=='Empty after reading'
req('POST',f"/api/reading/editions/{e['id']}/read",{'isRead':True,'expectedRevision':1},400)
req('POST','/api/reading/editions',{**replacement,'title':'Stale edit'},400)
ok('feedback survives revisions; stale read and replacement rejected')
discard={**article,'evaluationKey':uuid.uuid4().hex,'url':'https://example.org/rejected','decision':'discard'}
d=mcp('save_reading_evaluation',{'evaluation_json':json.dumps(discard)})
mcp('save_reading_evaluation',{'evaluation_json':json.dumps({**discard,'evaluationKey':uuid.uuid4().hex,'url':'https://example.org/rejected-2','category':None,'score':None})})
req('POST','/api/reading/editions',{**replacement,'evaluationIds':[d['id']],'expectedRevision':2},400)
req('POST','/api/reading/editions',{**replacement,'evaluationIds':[original['id'],revision['id']],'expectedRevision':2},400)
ok('discarded and duplicate source articles cannot enter an edition')
recap=[{'category':'science','kind':'discovery','headline':'A test discovery','summary':'One sentence.','sources':[{'title':'Src','url':'https://example.org/s'}],'date':'2026-11-15','importance':3},
       {'category':'world','kind':'event','headline':'A test event','summary':'Another sentence.'}]
req('POST','/api/reading/editions',{**replacement,'recap':[{**recap[0],'category':'sports'}],'expectedRevision':2},400)
req('POST','/api/reading/editions',{**replacement,'recap':[{**recap[0],'kind':'rumour'}],'expectedRevision':2},400)
req('POST','/api/reading/editions',{**replacement,'recap':[{**recap[0],'importance':5}],'expectedRevision':2},400)
req('POST','/api/reading/editions',{**replacement,'recap':[{**recap[0],'sources':[{'title':'x','url':'javascript:alert(1)'}]}],'expectedRevision':2},400)
withrecap=req('POST','/api/reading/editions',{**replacement,'recap':recap,'expectedRevision':2})
assert withrecap['edition']['revision']==3 and withrecap['edition']['recapCount']==2 and withrecap['recap'][0]['headline']=='A test discovery'
assert mcp('get_reading_edition',{'edition_id':withrecap['edition']['id']})['recap'][1]['kind']=='event'
ok('recap is validated, stored and returned (REST and MCP)')
empty=req('POST','/api/reading/editions',{**replacement,'evaluationIds':[],'expectedRevision':3})
assert empty['edition']['itemCount']==0
settings=req('PUT','/api/reading/settings',{'dailyMinutes':25,'explorationPercent':25,'preferences':'Broad topics'})
assert req('GET','/api/reading/context')['settings']==settings
assert mcp('get_reading_context')['settings']==settings
history=mcp('list_reading_evaluations',{'offset':0,'limit':2})
assert len(history['items'])==2 and history['total']>=3
assert len(req('GET','/api/reading/history?offset=2&limit=2')['items'])>=1
ok('empty editions, persistent preferences, pagination and MCP/REST parity')
req('GET','/api/newsletters')
ok('existing newsletter API remains available')
print('All reading integration checks passed.')

# Same disposable app. Test the research workflow with synthetic fixtures only.
book=req('POST','/api/portfolio/portfolios',{'name':'Research fixture','baseCurrency':'USD','tracksCash':False})
pid=book['id']
root='/api/research/'+pid
req('PUT','/api/portfolio/instruments/TESTX',dict(name='Fixture',type='stock',currency='USD',priceSource='manual',price=50,priceDate=day))
req('POST','/api/portfolio/portfolios/'+pid+'/transactions',dict(symbol='TESTX',type='buy',quantity=2,price=50,date=day))
ctx=mcp('get_investment_context',{'portfolio_id':pid})
assert ctx['snapshot']['holdings'][0]['symbol']=='TESTX', ctx
assert pid in [x['id'] for x in mcp('get_investment_context')['portfolios']]
model=mcp('get_equity_valuation',{'cash_per_share':5,'growth':0,'discount':10,'terminal':0,'price':50})
assert model['fairValue']==50 and abs(model['impliedGrowthPct'])<0.01,model
brief=mcp('get_investment_contract')['example']
brief.update(headline='Research fixture published',snapshotKey=ctx['snapshot']['key'])
def publish(x):
    return mcp('publish_investment_brief',dict(portfolio_id=pid,report_json=json.dumps(x)))
assert 'error' in publish(brief)
held={**brief['calls'][0],'symbol':'TESTX','referencePrice':None,'priceDate':None,'action':'hold'}
brief['calls'].append(held)
assert 'error' in publish({**brief,'snapshotKey':'obsolete'})
assert 'error' in publish({**brief,'sources':[dict(title='X',date=day,url='javascript:alert(1)')]})
saved=publish(brief)
assert not saved['reused'],saved
assert publish(brief)['reused']
assert 'error' in publish({**brief,'headline':'changed'})
bid=saved['id']
assert req('GET',root+'/')['history'][0]['id']==bid
assert req('GET',root+'/'+bid)['brief']['report']['headline']==brief['headline']
req('POST',root+'/'+bid+'/decision/TESTX',{'choice':'trade'},400)
req('POST',root+'/'+bid+'/decision/TESTX',{'choice':'watch','note':'Fixture'})
assert mcp('get_investment_history',dict(portfolio_id=pid,brief_id=bid))['decisions'][0]['choice']=='watch'
assert len(req('GET','/api/portfolio/portfolios/'+pid+'/transactions'))==1
assert mcp('get_investment_metrics',dict(portfolio_id=pid))['candidates']==0
ok('investment context, coverage, safe sources, immutable reports, DCF, decisions and unchanged portfolio ledger')


# Reject a complete-looking but unsupported research packet, then prove recovery.
def desk(section='summary'):
    return mcp('get_research_desk',dict(portfolio_id=pid,section=section))
q=desk()
assert len(q['queue'][0]['missing'])==3,q
today=q['day']
links=[dict(title='Fixture report',date=today,url='https://www.sec.gov/fixture/'+x) for x in ('one','two')]
item=dict(symbol='TESTX',finding='An illustrative 15% revenue increase with 10% margin in this synthetic quarter for the integration suite.',
          risk='Simulated demand may fall after inventory normalizes.',test='Look for a 10% reversal in the next result.',sources=links)
def submit(job,data,rev='test1'):
    return mcp('submit_research_work',dict(portfolio_id=pid,work_json=json.dumps(dict(snapshotKey=q['snapshotKey'],day=today,job=job,revision=rev,items=[data]))))
def decide(action,revision="test",omit=False,closed=None):
    payload=dict(snapshotKey=q['snapshotKey'],day=today,revision=revision,headline='Research fixture published',summary='Test',macro='Test',risk='Test',warnings=[],sources=links,
        decisions=[dict(symbol='TESTX',action=action,reason='A fixture with a tested case and no evidence for a larger position.',horizon='1 year',priority='normal',funding='Retain available cash against the fixture case.'),
        dict(symbol='EXAMPLE',action='watch',reason='Insufficient evidence for opening an investment.',horizon='1 year',priority='normal',funding='Retain available cash.')])
    if omit: payload['decisions'].pop()
    if closed is not None: payload['closedIdeas']=closed
    return mcp('publish_committee_review',dict(portfolio_id=pid,review_json=json.dumps(payload)))
assert 'error' in decide('hold')
assert 'error' in submit('fundamentals',item)
fund={**item,'capital':'This synthetic balance sheet carries no financial debt.','quality':'Simulated gross margin measured against historical margin.','catalyst':'Next quarterly earnings release.'}
assert 'error' in submit('fundamentals',{**fund,'sources':links[:1]})
assert 'error' in submit('fundamentals',{**fund,'sources':[links[0],{**links[1],'date':'2099-01-01'}]})
assert submit('fundamentals',fund)['created']==1
assert submit('fundamentals',fund)['created']==0
assert 'error' in submit('fundamentals',{**fund,'finding':'Rewritten history should never be accepted with the same key.'})
v={**item,'method':'earnings','currency':'USD','drivers':[2,4,6],'multipliers':[8,10,12],'unit':'EPS','confidence':'medium'}
assert 'error' in submit('valuation',{**v,'drivers':[8,4,1]})
assert 'error' in submit('valuation',{**v,'currency':'EUR'})
assert submit('valuation',v)['created']==1
assert 'error' in decide('hold')
assert submit('challenge',{**item,'reviewer':'self'})['created']==1
assert 'error' in decide('add')
assert not desk()['queue'][0]['missing']
assert desk()['queue'][0]['values']==[16,40,72]
assert req('GET',root+'/analysis')['possible']==0
# Verify the committee can resolve a real case in a separate run without changing ledger data.
assert 'error' in decide('hold') # external watch still needs evidence
assert submit('news',{**item,'symbol':'BOOK','affected':['TESTX']})['created']==1
assert len(desk()['queue'][0]['missing'])==3
assert submit('news',{**item,'symbol':'BOOK'},'test2')['created']==1
assert len(desk()['queue'][0]['missing'])==3
assert len(req('GET','/api/portfolio/portfolios/'+pid+'/transactions'))==1
ok('validated depth, stale events, independent review, valuation reconciliation, append-only retries and ledger isolation')


# Release the event only after re-research, then prove publication and archive behavior.
for stage,packet in [('fundamentals',fund),('valuation',v),('challenge',{**item,'reviewer':'separate'})]:
    assert submit(stage,packet,'fresh')['created']==1
external={**v,'symbol':'EXAMPLE','method':'dcf','price':50,'priceDate':today,'drivers':[30,50,80],'multipliers':[1,1,1],
          'dcf':dict(cashPerShare=5,growth=0,discount=10,terminal=0)}
assert 'error' in submit('valuation',{**external,'drivers':[30,60,80]})
assert submit('valuation',external)['created']==1
report=decide('hold')
assert 'id' in report, report
assert decide('hold')['reused']
assert req('GET',root+'/')['history'][0]['id']==report['id']
assert len(req('GET',root+'/')['history'])==1
assert req('GET',root+'/'+bid)['decisions'][0]['choice']=='watch'
assert req('GET',root+'/'+report['id'])['brief']['report']['calls'][0]['value']['base']==40
assert len(req('GET','/api/portfolio/portfolios/'+pid+'/transactions'))==1
ok('validated successful committee, retained archive and reconciled forward and DCF models')


# Omission must preserve the original source without counting it as a fresh watch.
omitted=decide('hold','omit',True)
carry=req('GET',root+'/'+omitted['id'])
assert carry['continuing'][0]['briefId']==report['id']
assert carry['continuing'][0]['call']['symbol']=='EXAMPLE'
assert len(carry['brief']['report']['calls'])==1
assert desk()['openIdeas'][0]['briefId']==report['id']
closure=dict(symbol='EXAMPLE',reason='Fixture results confirm the original thesis failed.',sources=links)
assert 'error' in decide('hold','close',True,[{**closure,'sources':[]}])
assert 'error' in decide('hold','close',False,[closure])
closed=decide('hold','close',True,[closure])
assert decide('hold','close',True,[closure])['reused']
assert req('GET',root+'/'+closed['id'])['continuing']==[]
assert desk()['openIdeas']==[]
assert req('GET',root+'/'+report['id'])['brief']['report']['calls'][1]['symbol']=='EXAMPLE'
assert 'id' in decide('hold','renew')
assert len(desk()['openIdeas'])==1
ok('verified carry-forward, evidence-based closure, history and fresh re-entry')
