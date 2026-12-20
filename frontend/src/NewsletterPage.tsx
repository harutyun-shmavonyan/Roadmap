import { useState, useEffect, useCallback, useMemo, useRef, type RefObject } from 'react';
import type { NewsletterSummaryDto, NewsletterRatingDto, NewsletterBand } from './types';
import { api } from './api';

// "2026-09-15" -> "15.09.2026"
function fmtDate(iso: string): string {
  const [y, m, d] = iso.split('-');
  return d && m && y ? `${d}.${m}.${y}` : iso;
}
// "2026-09-15T18:20:00Z" -> "18:20"
function fmtTime(iso: string): string {
  const t = Date.parse(iso);
  return Number.isNaN(t) ? '' : new Date(t).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
}
// How stale the edition on screen is, in plain words.
function published(iso: string): string {
  const t = Date.parse(`${iso}T12:00:00Z`);
  if (Number.isNaN(t)) return iso;
  const days = Math.round((Date.now() - t) / 86_400_000);
  return days <= 0 ? 'today' : days === 1 ? 'yesterday' : `${days} days ago`;
}

// Injected into the edition before it is framed. Editions are written by the newsletter agent as
// standalone pages, so they may set a viewport-height layout; neutralising that is what lets the
// frame auto-size to the content instead of ratcheting taller forever. The reporter is how a
// sandboxed, opaque-origin document tells this page how tall it is — measured from the root's
// box rather than scrollHeight, which never drops below the frame's own height and so could only
// ever grow (an edition that hides sections, like a category filter, must be able to shrink it).
//
// Because the frame is as tall as its content it never scrolls, so two things are relayed:
// - in-page links (`href="#…"`) ask this page to scroll the pane to their target;
// - this page tells the edition which slice of it is on screen (`--nl-top`, `--nl-vh` on its
//   root, `data-nl-framed` set), and the edition's Details modal — `position: fixed`, which in a
//   full-height frame would centre on the middle of the whole document — is pinned to that slice.
const FRAME_SHIM =
  `<style>html,body{height:auto !important;min-height:0 !important}` +
  `[data-nl-framed] .modal{position:absolute !important;top:var(--nl-top,0px) !important;bottom:auto !important;height:var(--nl-vh,100vh) !important}` +
  `[data-nl-framed] .mbox{max-height:calc(var(--nl-vh,100vh) * 0.88) !important}</style>` +
  `<script>(function(){var de=document.documentElement;de.setAttribute('data-nl-framed','');` +
  `function p(){try{parent.postMessage({__nlHeight:Math.ceil(de.getBoundingClientRect().height)},'*')}catch(e){}}` +
  `addEventListener('load',p);addEventListener('resize',p);document.addEventListener('load',p,true);` +
  `if(window.ResizeObserver){try{new ResizeObserver(p).observe(de)}catch(e){}}` +
  `p();setTimeout(p,60);setTimeout(p,300);setTimeout(p,1200);` +
  `document.addEventListener('click',function(e){var a=e.target&&e.target.closest&&e.target.closest('a[href^="#"]');if(!a)return;` +
  `var el=document.getElementById(decodeURIComponent(a.getAttribute('href').slice(1)));if(!el)return;e.preventDefault();` +
  `try{parent.postMessage({__nlScrollTo:el.getBoundingClientRect().top+(window.scrollY||0)},'*')}catch(x){}});` +
  `addEventListener('message',function(e){var v=e.data&&e.data.__nlViewport;if(!v||e.source!==parent)return;` +
  `de.style.setProperty('--nl-top',v.top+'px');de.style.setProperty('--nl-vh',v.height+'px')});})();<\/script>`;

// Rating buttons, added to every story card of any edition (old ones too) by this shim rather than by the
// renderer, so nothing has to be re-published. The frame is sandboxed and cannot call the API, so a click is
// posted here (`__nlRate`) and this page saves it; the stored ratings come back as `__nlRatings`. The bands are
// the newsletter agent's own (NewsletterRatingLogic.Bands) and the agent reads every rating before it scores.
// `nlKey` mirrors NewsletterRatingLogic.KeyOf — the identity of a story across editions.
const RATE_SHIM =
  `<style>.nlr{display:flex;flex-wrap:wrap;align-items:center;gap:6px;margin-top:10px;padding-top:9px;border-top:1px dashed var(--card-border)}` +
  `.nlr-l{font-size:11.5px;font-weight:600;color:var(--text-muted);margin-right:2px}` +
  `.nlr-b{font:inherit;font-size:12px;font-weight:700;padding:3px 10px;min-height:28px;border-radius:999px;border:1px solid var(--card-border);` +
  `background:transparent;color:var(--text-muted);cursor:pointer}.nlr-b.act{border-color:transparent}` +
  `.nlr-b.b9{background:#0f7a42;color:#fff}.nlr-b.b8{background:var(--b8-bg);color:var(--b8-fg)}` +
  `.nlr-b.b7{background:var(--b7-bg);color:var(--b7-fg)}.nlr-b.b6{background:var(--b6-bg);color:var(--b6-fg)}` +
  `.nlr-b.nlr-cut.act{background:var(--warn);color:#fff}` +
  `.nlr-n{flex:1 1 220px;min-width:0;font:inherit;font-size:12.5px;padding:5px 9px;border-radius:8px;border:1px solid var(--card-border);` +
  `background:var(--card-bg);color:var(--text)}</style>` +
  `<script>(function(){` +
  `var B=[['must','90+','b9','Must read'],['high','80s','b8','High value'],['scan','70s','b7','Worth a scan'],` +
  `['context','60s','b6','Context only'],['cut','Cut','nlr-cut','Should not be in the newsletter']];` +
  `var byKey={},byUrl={};` +
  `function nlKey(u){try{var x=new URL(u);var h=x.hostname.toLowerCase().replace(/^www\\./,'');` +
  `var q=x.search.replace(/^\\?/,'').split('&').filter(function(p){return p&&!/^utm_/i.test(p)}).join('&');` +
  `return x.protocol.toLowerCase()+'//'+h+(x.port?':'+x.port:'')+x.pathname.replace(/\\/+$/,'')+(q?'?'+q:'')}catch(e){return String(u||'').trim().toLowerCase()}}` +
  `function info(a){var t=a.querySelector('a.title');if(!t)return null;var b=a.querySelector('.badge'),sec=a.closest('section.cat'),` +
  `m=a.querySelector('.meta'),s=a.querySelector('.summary-text'),meta=m?m.textContent:'',parts=meta.split('\\u00b7');` +
  `return{url:t.getAttribute('href'),title:t.textContent.trim(),category:sec&&sec.id?sec.id.replace(/^c-/,''):'',` +
  `source:(parts.length>1?parts.slice(0,-1).join('\\u00b7'):meta).trim(),storyDate:parts.length>1?parts[parts.length-1].trim():'',` +
  `summary:s?s.textContent.trim():'',modelScore:b?parseInt(b.textContent,10):null}}` +
  `function cur(bar){return byKey[bar.getAttribute('data-k')]||byUrl[bar.__i.url]}` +
  `function send(m){try{parent.postMessage({__nlRate:m},'*')}catch(e){}}` +
  `function paint(){Array.prototype.forEach.call(document.querySelectorAll('.nlr'),function(bar){var r=cur(bar);` +
  `Array.prototype.forEach.call(bar.querySelectorAll('.nlr-b'),function(btn){var k=btn.getAttribute('data-band');` +
  `var b=B.filter(function(x){return x[0]===k})[0];btn.className='nlr-b'+(r&&r.band===k?' '+b[2]+' act':'');` +
  `btn.setAttribute('aria-pressed',r&&r.band===k?'true':'false')});` +
  `var n=bar.querySelector('.nlr-n');n.style.display=r?'':'none';if(document.activeElement!==n)n.value=r&&r.note||''})}` +
  `Array.prototype.forEach.call(document.querySelectorAll('article.entry'),function(a){var i=info(a),c=a.querySelector('.content');` +
  `if(!i||!c||a.querySelector('.nlr'))return;var bar=document.createElement('div');bar.className='nlr';bar.__i=i;` +
  `bar.setAttribute('data-k',nlKey(i.url));bar.innerHTML='<span class="nlr-l">Your rating</span>'+B.map(function(b){` +
  `return '<button type="button" class="nlr-b" data-band="'+b[0]+'" title="'+b[3]+'">'+b[1]+'</button>'}).join('')+` +
  `'<input class="nlr-n" type="text" maxlength="2000" placeholder="Why? (optional \\u2014 the agent reads this)">';c.appendChild(bar)});` +
  `document.addEventListener('click',function(e){var btn=e.target&&e.target.closest&&e.target.closest('.nlr-b');if(!btn)return;` +
  `e.preventDefault();var bar=btn.closest('.nlr'),i=bar.__i,k=bar.getAttribute('data-k'),band=btn.getAttribute('data-band'),r=cur(bar);` +
  `if(r&&r.band===band){delete byKey[k];delete byUrl[i.url];send({clear:true,url:i.url})}` +
  `else{byKey[k]={band:band,note:r?r.note:''};send({url:i.url,band:band,info:i})}paint()});` +
  `document.addEventListener('change',function(e){var n=e.target;if(!n||!n.classList||!n.classList.contains('nlr-n'))return;` +
  `var bar=n.closest('.nlr'),r=cur(bar);if(!r)return;r.note=n.value;send({url:bar.__i.url,note:n.value})});` +
  `document.addEventListener('keydown',function(e){var n=e.target;if(e.key==='Enter'&&n&&n.classList&&n.classList.contains('nlr-n'))n.blur()});` +
  `addEventListener('message',function(e){if(e.source!==parent)return;var d=e.data&&e.data.__nlRatings;if(!d||!d.forEach)return;` +
  `byKey={};byUrl={};d.forEach(function(r){var v={band:r.band,note:r.note||''};byKey[r.key]=v;byUrl[r.url]=v});paint()});` +
  `paint();send({ready:true});})();<\/script>`;

function withShim(html: string): string {
  const shim = FRAME_SHIM + RATE_SHIM;
  return /<\/body>/i.test(html) ? html.replace(/<\/body>/i, shim + '</body>') : html + shim;
}

// Open the edition full-screen in a new browser tab via a blob URL. It was fetched with the
// bearer token and stays private — no route of the app is publicly reachable.
function openInNewTab(html: string) {
  const url = URL.createObjectURL(new Blob([html], { type: 'text/html' }));
  window.open(url, '_blank', 'noopener');
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}

type FrameMessage = { __nlHeight?: unknown; __nlScrollTo?: unknown; __nlRate?: unknown };

// What the rating shim posts: `ready` when its buttons are in place, a band (with the card's details) when one is
// picked, `clear` when the active band is clicked again, or a note on its own.
type RateMessage = {
  ready?: boolean; clear?: boolean; url?: string; band?: NewsletterBand; note?: string;
  info?: { title?: string; category?: string; source?: string; storyDate?: string; summary?: string; modelScore?: number | null };
};

// The edition in a sandboxed frame that grows to its content, so the page (not the frame) scrolls.
// `pane` is that scrolling page and `bar` its sticky header, which a scrolled-to target and the
// visible slice reported to the edition both have to clear.
function EditionFrame({ html, pane, bar, issueDate, onRatings }: {
  html: string; pane: RefObject<HTMLDivElement>; bar: RefObject<HTMLDivElement>;
  issueDate: string; onRatings: (all: NewsletterRatingDto[]) => void;
}) {
  const frame = useRef<HTMLIFrameElement>(null);
  const [height, setHeight] = useState(600);
  const srcDoc = useMemo(() => withShim(html), [html]);

  // The stored ratings, sent into the frame so its buttons show them; re-sent after every save, so a
  // failed save puts the buttons back the way the server has them.
  const pushRatings = useCallback(async () => {
    try {
      const all = await api.getNewsletterRatings();
      onRatings(all);
      frame.current?.contentWindow?.postMessage({ __nlRatings: all.map(r => ({ key: r.key, url: r.url, band: r.band, note: r.note })) }, '*');
    } catch { /* the buttons keep what was clicked; the next load corrects them */ }
  }, [onRatings]);

  const rate = useCallback(async (m: RateMessage) => {
    if (m.ready) { await pushRatings(); return; }
    if (!m.url) return;
    try {
      if (m.clear) await api.deleteNewsletterRating(m.url);
      else if (m.band) {
        const i = m.info ?? {};
        await api.rateNewsletterStory({
          url: m.url, band: m.band, title: i.title, category: i.category, source: i.source, storyDate: i.storyDate,
          summary: i.summary, modelScore: typeof i.modelScore === 'number' && isFinite(i.modelScore) ? i.modelScore : null,
          issueDate,
        });
      } else if (typeof m.note === 'string') await api.rateNewsletterStory({ url: m.url, note: m.note });
    } catch (err) {
      console.error('Saving the rating failed', err);
    }
    await pushRatings();
  }, [issueDate, pushRatings]);

  useEffect(() => {
    const onMsg = (e: MessageEvent) => {
      if (!frame.current || e.source !== frame.current.contentWindow) return;
      const d: FrameMessage = e.data && typeof e.data === 'object' ? e.data : {};
      if (d.__nlRate && typeof d.__nlRate === 'object') void rate(d.__nlRate as RateMessage);
      const h = d.__nlHeight;
      if (typeof h === 'number' && isFinite(h) && h > 0) {
        // Ignore jitter within the slack we add, so our height and the reported one can't chase
        // each other upward.
        const next = Math.ceil(h) + 4;
        setHeight(prev => (Math.abs(next - prev) > 4 ? next : prev));
      }
      const y = d.__nlScrollTo;
      const p = pane.current;
      if (typeof y === 'number' && isFinite(y) && p) {
        const top = frame.current.getBoundingClientRect().top - p.getBoundingClientRect().top
          + p.scrollTop + y - (bar.current?.offsetHeight ?? 0) - 8;
        p.scrollTo({ top: Math.max(0, top), behavior: 'smooth' });
      }
    };
    window.addEventListener('message', onMsg);
    return () => window.removeEventListener('message', onMsg);
  }, [pane, bar, rate]);

  // Tell the edition which slice of it is on screen, on every scroll, resize and reload.
  useEffect(() => {
    const p = pane.current, f = frame.current;
    if (!p || !f) return;
    let raf = 0;
    const post = () => {
      raf = 0;
      if (!f.contentWindow) return;
      const fr = f.getBoundingClientRect(), pr = p.getBoundingClientRect();
      const top = Math.max(0, pr.top + (bar.current?.offsetHeight ?? 0) - fr.top);
      const bottom = Math.min(fr.height, pr.bottom - fr.top);
      f.contentWindow.postMessage({ __nlViewport: { top: Math.round(top), height: Math.max(0, Math.round(bottom - top)) } }, '*');
    };
    const queue = () => { if (!raf) raf = requestAnimationFrame(post); };
    p.addEventListener('scroll', queue, { passive: true });
    window.addEventListener('resize', queue);
    f.addEventListener('load', queue);
    queue();
    return () => {
      p.removeEventListener('scroll', queue);
      window.removeEventListener('resize', queue);
      f.removeEventListener('load', queue);
      if (raf) cancelAnimationFrame(raf);
    };
  }, [pane, bar, srcDoc, height]);

  return (
    <iframe
      ref={frame}
      title="Newsletter edition"
      srcDoc={srcDoc}
      sandbox="allow-scripts allow-popups allow-popups-to-escape-sandbox"
      style={{ width: '100%', height, border: 'none', display: 'block', background: 'transparent' }}
    />
  );
}

/**
 * The newsletter is today's news, so the tab shows exactly one edition: the most recent one, with
 * the window it covers stated above it. Earlier editions are still kept server-side for a
 * fortnight — the agent's cursor is anchored on the newest edition ticked read — they are simply
 * not something to browse.
 */
export function NewsletterPage() {
  const [issue, setIssue] = useState<NewsletterSummaryDto | null>(null);
  const [html, setHtml] = useState<{ id: string; body: string } | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [rated, setRated] = useState<NewsletterRatingDto[] | null>(null);
  const pane = useRef<HTMLDivElement>(null);
  const bar = useRef<HTMLDivElement>(null);

  const load = useCallback(async () => {
    const rows = await api.getNewsletters();
    // The list comes back newest first; everything behind the head is history the tab doesn't show.
    setIssue(rows[0] ?? null);
  }, []);

  useEffect(() => { setLoading(true); load().finally(() => setLoading(false)); }, [load]);

  useEffect(() => {
    if (!issue) { setHtml(null); return; }
    let alive = true;
    const id = issue.id;
    api.getNewsletterHtml(id)
      .then(body => { if (alive) setHtml({ id, body }); })
      .catch(() => { if (alive) setHtml(null); });
    return () => { alive = false; };
  }, [issue?.id]);

  const shownHtml = issue && html?.id === issue.id ? html.body : null;

  const toggleRead = async () => {
    if (!issue) return;
    setBusy(true);
    try {
      await (issue.isRead ? api.markNewsletterUnread(issue.id) : api.markNewsletterRead(issue.id));
      await load();
    } finally { setBusy(false); }
  };

  if (loading) return <div style={{ padding: 24, color: 'var(--text-muted)' }}>Loading...</div>;

  if (!issue) {
    return (
      <div style={{ padding: 32, maxWidth: 560, color: 'var(--text-muted)', fontSize: 14, lineHeight: 1.7 }}>
        <div style={{ fontSize: 16, fontWeight: 600, color: 'var(--text-primary)', marginBottom: 8 }}>📰 No edition yet</div>
        The newsletter agent publishes one here. It asks the app where you stopped reading and covers
        the news from there.
      </div>
    );
  }

  return (
    <div ref={pane} style={{ height: '100%', overflowY: 'auto', WebkitOverflowScrolling: 'touch' }}>
      {/* What this edition is and, above all, which stretch of news it considered. */}
      <div ref={bar} style={{ position: 'sticky', top: 0, zIndex: 5, background: 'var(--bg-primary)',
        borderBottom: '1px solid var(--border-subtle)', padding: '12px 16px',
        display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
        <div style={{ minWidth: 0, flex: 1 }}>
          <div style={{ fontSize: 16, fontWeight: 700, color: 'var(--text-primary)', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
            {issue.title}
          </div>
          <div style={{ fontSize: 12.5, color: 'var(--text-muted)', marginTop: 3, display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' }}>
            <span>
              Covering news from <b style={{ color: 'var(--text-secondary)' }}>{fmtDate(issue.coveredFrom)}</b>
              {' → '}
              <b style={{ color: 'var(--text-secondary)' }}>{fmtDate(issue.issueDate)} {fmtTime(issue.coveredUntil)}</b>
            </span>
            <span>·</span>
            <span>published {published(issue.issueDate)}</span>
            {issue.itemCount > 0 && <><span>·</span><span>{issue.itemCount} stories</span></>}
            {issue.isRead && issue.readOn && <><span>·</span><span style={{ color: 'var(--accent)', fontWeight: 600 }}>✓ Read {fmtDate(issue.readOn)}</span></>}
            {rated && rated.length > 0 && <><span>·</span>
              <span title="Stories you rated with the buttons under each card. The newsletter agent reads all of them before it scores the next edition.">
                {rated.length} rated for calibration</span></>}
          </div>
        </div>
        <button className="btn btn-sm" disabled={!shownHtml} onClick={() => shownHtml && openInNewTab(shownHtml)}
          title="Open this edition full-screen in a new browser tab">Open in new tab ↗</button>
        <button className={`btn btn-sm ${issue.isRead ? '' : 'btn-accent'}`} disabled={busy} onClick={toggleRead}
          title={issue.isRead ? 'Send the next edition back over this ground' : 'Ticking this is where the next edition starts from'}>
          {issue.isRead ? 'Mark as unread' : '✓ Mark as read'}
        </button>
      </div>

      {shownHtml ? (
        <EditionFrame html={shownHtml} pane={pane} bar={bar} issueDate={issue.issueDate} onRatings={setRated} />
      ) : (
        <div style={{ padding: 24, color: 'var(--text-muted)', fontSize: 14 }}>Rendering…</div>
      )}
    </div>
  );
}
