import DOMPurify from 'dompurify';

/**
 * Markdown in this app is written by agents — lessons, notes, flashcards, signal write-ups — some
 * of it retold from web pages, and Markdown lets raw HTML through. Rendered into the page as it
 * came, a `<script>` or an `onerror=` in a note would run as the signed-in owner. So everything
 * that goes into `dangerouslySetInnerHTML` passes through here first: tags and attributes that
 * can run code are removed, the rest (tables, images, links, inline SVG) is kept.
 *
 * Articles and newsletters do not come this way: they are whole documents and are shown in a
 * sandboxed frame instead (see sandboxedTab below and the readers' iframes).
 */
export function safeHtml(html: string): string {
  return DOMPurify.sanitize(html, { ADD_ATTR: ['target'] });
}

const escapeAttr = (s: string) => s.replace(/&/g, '&amp;').replace(/"/g, '&quot;');

/**
 * Opens an agent-written HTML document in a new tab without giving it the app's origin.
 *
 * A blob: URL made here belongs to this origin, so a document opened that way could call the API
 * as the signed-in owner. Instead the tab holds a small shell of ours, and the document sits
 * inside it in a sandboxed frame (no `allow-same-origin`): its scripts run, but in an origin of
 * their own with no cookies and no way to read the app. `onMessage`, when given, is code for the
 * shell — the one part that is ours — to act on messages the document posts to its parent.
 */
export function sandboxedTab(html: string, title: string, onMessage = ''): void {
  const shell = '<!doctype html><html><head><meta charset="utf-8">' +
    `<meta name="viewport" content="width=device-width, initial-scale=1"><title>${escapeAttr(title).replace(/</g, '&lt;')}</title>` +
    '<style>html,body{margin:0;height:100%;background:#fff}iframe{display:block;border:0;width:100%;height:100%}</style></head><body>' +
    `<iframe sandbox="allow-scripts allow-popups allow-popups-to-escape-sandbox allow-forms" srcdoc="${escapeAttr(html)}"></iframe>` +
    (onMessage ? `<script>(function(){var f=document.querySelector('iframe');addEventListener('message',function(e){if(e.source!==f.contentWindow)return;${onMessage}});})();<\/script>` : '') +
    '</body></html>';
  const url = URL.createObjectURL(new Blob([shell], { type: 'text/html' }));
  window.open(url, '_blank', 'noopener');
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}
