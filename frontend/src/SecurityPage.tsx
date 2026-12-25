import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { security, type AuditEvent, type PasswordStrength, type SecurityKey, type SecurityOverview } from './api';
import './security.css';

/* Security: who can get into Roadmap and how. Everything here is the owner's to change and
   nobody else's — the endpoints behind it answer a signed-in browser only, never an API key or a
   connector, so no credential can create or widen another. */

// ── small helpers ──

function ago(iso: string | null): string {
  if (!iso) return 'never';
  const s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
  if (s < 90) return 'just now';
  if (s < 3600) return `${Math.round(s / 60)} min ago`;
  if (s < 86400 * 2) return `${Math.round(s / 3600)} h ago`;
  if (s < 86400 * 60) return `${Math.round(s / 86400)} days ago`;
  return new Date(iso).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' });
}

function day(iso: string | null): string {
  return iso ? new Date(iso).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' }) : '';
}

function when(iso: string): string {
  return new Date(iso).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
}

/** "Chrome on macOS" from a user-agent string; the raw string stays available as a title. */
function device(ua: string | null): string {
  if (!ua) return 'Unknown device';
  const browser = /Edg\//.test(ua) ? 'Edge' : /OPR\//.test(ua) ? 'Opera' : /Firefox\//.test(ua) ? 'Firefox'
    : /Chrome\//.test(ua) ? 'Chrome' : /Safari\//.test(ua) ? 'Safari' : /curl|python|node/i.test(ua) ? 'A script' : 'A browser';
  const os = /iPhone|iPad/.test(ua) ? 'iOS' : /Android/.test(ua) ? 'Android' : /Mac OS X/.test(ua) ? 'macOS'
    : /Windows/.test(ua) ? 'Windows' : /Linux/.test(ua) ? 'Linux' : '';
  return os ? `${browser} on ${os}` : browser;
}

const ACCESS_LABEL: Record<string, string> = { read: 'Read only', write: 'Read and write', admin: 'Full access' };

const AUDIT_LABEL: Record<string, string> = {
  sign_in: 'Signed in', sign_in_failed: 'Sign-in failed', password_changed: 'Password changed',
  two_factor_enabled: 'Two-step sign-in turned on', two_factor_disabled: 'Two-step sign-in turned off',
  recovery_codes_replaced: 'Recovery codes replaced', session_revoked: 'Session signed out',
  app_authorized: 'App connected', app_revoked: 'App removed', key_created: 'API key created', key_revoked: 'API key revoked',
  legacy_on: 'Old credentials turned on', legacy_off: 'Old credentials turned off', google_linked: 'Google account linked',
  mcp_tool: 'Tool call', recovery: 'Recovery applied',
};

async function copy(text: string): Promise<boolean> {
  try { await navigator.clipboard.writeText(text); return true; } catch { return false; }
}

function Card({ title, children, aside }: { title: string; children: ReactNode; aside?: ReactNode }) {
  return (
    <section className="sec-card">
      <div className="sec-card-head"><h2>{title}</h2>{aside}</div>
      {children}
    </section>
  );
}

function Pill({ tone, children }: { tone: 'ok' | 'warn' | 'off'; children: ReactNode }) {
  return <span className={`sec-pill sec-pill-${tone}`}>{children}</span>;
}

// ── password strength bar ──

const STRENGTH_TONE = ['bad', 'bad', 'mid', 'good', 'good'];

function StrengthBar({ strength, typed }: { strength: PasswordStrength | null; typed: boolean }) {
  if (!typed) return <p className="sec-hint">At least 12 characters. A few unrelated words is stronger, and easier to type, than symbols.</p>;
  if (!strength) return <div className="sec-strength" aria-hidden="true"><div className="sec-meter">{[0, 1, 2, 3].map(i => <span key={i} />)}</div></div>;
  const tone = strength.acceptable ? STRENGTH_TONE[strength.score] : strength.score >= 3 ? 'mid' : STRENGTH_TONE[strength.score];
  // Four segments for five scores: 0 lights none.
  return (
    <div className="sec-strength" role="status" aria-live="polite">
      <div className={`sec-meter sec-meter-${tone}`} aria-hidden="true">
        {[1, 2, 3, 4].map(i => <span key={i} className={i <= strength.score ? 'on' : ''} />)}
      </div>
      <div className="sec-strength-line">
        <strong className={`sec-tone-${tone}`}>{strength.label}</strong>
        {strength.crackTime && <span> · would take {strength.crackTime} to guess</span>}
      </div>
      {strength.problem && <div className="sec-strength-problem">{strength.problem}</div>}
      {strength.warning && <div className="sec-hint">{strength.warning}</div>}
      {!strength.acceptable && strength.suggestions.slice(0, 2).map(s => <div className="sec-hint" key={s}>{s}</div>)}
    </div>
  );
}

function PasswordForm({ o, onDone }: { o: SecurityOverview; onDone: () => void }) {
  const reset = o.password.resetReady; // came back from "Forgot password?" through Google
  const [open, setOpen] = useState(reset);
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [show, setShow] = useState(false);
  const [strength, setStrength] = useState<PasswordStrength | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [saved, setSaved] = useState(false);
  const seq = useRef(0);

  // The estimate comes from the server, which is also what enforces it: one rule, not a
  // browser's opinion beside it. Debounced, and a late answer never overwrites a newer one.
  useEffect(() => {
    if (!next) { setStrength(null); return; }
    const n = ++seq.current;
    const t = setTimeout(async () => {
      const r = await security.strength(next);
      if (n === seq.current && r.ok) setStrength(r.data);
    }, 180);
    return () => clearTimeout(t);
  }, [next]);

  const needsCurrent = !reset && (o.password.set || o.password.fromEnvironment);
  const submit = async () => {
    setBusy(true); setError(null);
    // The same box takes the current password or, with two-step sign-in on, an authenticator code.
    const proof = reset ? { reset: true } : /^\d{6}$/.test(current.trim()) && o.twoFactor.enabled ? { code: current.trim() } : { current };
    const r = await security.setPassword({ ...proof, password: next });
    setBusy(false);
    if (!r.ok) { setError(r.error); return; }
    setCurrent(''); setNext(''); setOpen(false); setSaved(true); onDone();
  };

  if (!open) return (
    <div className="sec-row-actions">
      <button className="btn btn-sm" onClick={() => { setOpen(true); setSaved(false); }}>{o.password.set ? 'Change password' : 'Set a password'}</button>
      {saved && <span className="sec-saved" role="status">Password saved. Other browsers were signed out.</span>}
    </div>
  );
  return (
    <form className="sec-form" onSubmit={e => { e.preventDefault(); void submit(); }}>
      {reset && <p className="sec-hint">Confirmed with Google. Choose a new password; the old one stops working.</p>}
      {needsCurrent && <>
        <label htmlFor="sec-current">Current password{o.twoFactor.enabled ? ' (or a code from your authenticator app)' : ''}</label>
        <input id="sec-current" className="sec-input" type="password" autoComplete="current-password" value={current}
          onChange={e => setCurrent(e.target.value)} autoFocus />
        {o.google.configured && <a className="sec-hint" href="/auth/google/start?reset=1">Forgot it? Confirm with Google instead</a>}
      </>}
      <label htmlFor="sec-new">New password</label>
      <div className="sec-input-row">
        <input id="sec-new" className="sec-input" type={show ? 'text' : 'password'} autoComplete="new-password" value={next}
          onChange={e => setNext(e.target.value)} autoFocus={!needsCurrent} />
        <button type="button" className="btn btn-sm" onClick={() => setShow(s => !s)} aria-pressed={show}>{show ? 'Hide' : 'Show'}</button>
      </div>
      <StrengthBar strength={strength} typed={next.length > 0} />
      {error && <div className="sec-error" role="alert">{error}</div>}
      <div className="sec-row-actions">
        <button className="btn btn-accent btn-sm" type="submit" disabled={busy || !strength?.acceptable || (needsCurrent && !current)}>
          {busy ? 'Saving…' : 'Save password'}
        </button>
        <button className="btn btn-sm" type="button" onClick={() => { setOpen(false); setError(null); setNext(''); setCurrent(''); }}>Cancel</button>
      </div>
    </form>
  );
}

// ── two-step sign-in ──

function QrCode({ text }: { text: string }) {
  const [cells, setCells] = useState<boolean[][] | null>(null);
  useEffect(() => {
    let live = true;
    // Loaded only when someone sets up two-step sign-in.
    void import('qrcode-generator').then(m => {
      const qr = m.default(0, 'M');
      qr.addData(text); qr.make();
      const n = qr.getModuleCount();
      const grid = Array.from({ length: n }, (_, r) => Array.from({ length: n }, (_, c) => qr.isDark(r, c)));
      if (live) setCells(grid);
    });
    return () => { live = false; };
  }, [text]);
  if (!cells) return <div className="sec-qr" aria-hidden="true" />;
  const n = cells.length, q = 4; // quiet zone, in modules
  return (
    <svg className="sec-qr" viewBox={`0 0 ${n + q * 2} ${n + q * 2}`} role="img" aria-label="QR code for your authenticator app" shapeRendering="crispEdges">
      <rect width="100%" height="100%" fill="#fff" />
      {cells.flatMap((row, r) => row.map((dark, c) => dark ? <rect key={`${r}-${c}`} x={c + q} y={r + q} width="1" height="1" fill="#000" /> : null))}
    </svg>
  );
}

function RecoveryCodes({ codes, onClose }: { codes: string[]; onClose: () => void }) {
  const [copied, setCopied] = useState(false);
  const download = () => {
    const body = `Roadmap recovery codes — ${new Date().toISOString().slice(0, 10)}\nEach works once, in place of an authenticator code.\n\n${codes.join('\n')}\n`;
    const url = URL.createObjectURL(new Blob([body], { type: 'text/plain' }));
    const a = document.createElement('a'); a.href = url; a.download = 'roadmap-recovery-codes.txt';
    document.body.appendChild(a); a.click(); a.remove(); URL.revokeObjectURL(url);
  };
  return (
    <div className="sec-reveal">
      <p><strong>Save these recovery codes now.</strong> Each one works once if you lose your phone. They are not shown again.</p>
      <ul className="sec-codes">{codes.map(c => <li key={c}>{c}</li>)}</ul>
      <div className="sec-row-actions">
        <button className="btn btn-sm" onClick={async () => setCopied(await copy(codes.join('\n')))}>{copied ? 'Copied' : 'Copy'}</button>
        <button className="btn btn-sm" onClick={download}>Download</button>
        <button className="btn btn-accent btn-sm" onClick={onClose}>I’ve saved them</button>
      </div>
    </div>
  );
}

function CodePrompt({ label, action, danger, onSubmit, onCancel }: {
  label: string; action: string; danger?: boolean; onSubmit: (code: string) => Promise<string | null>; onCancel: () => void;
}) {
  const [code, setCode] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  return (
    <form className="sec-form" onSubmit={async e => {
      e.preventDefault(); setBusy(true);
      const err = await onSubmit(code.trim());
      setBusy(false); setError(err); if (err) setCode('');
    }}>
      <label htmlFor="sec-code-prompt">{label}</label>
      <input id="sec-code-prompt" className="sec-input sec-input-code" value={code} onChange={e => setCode(e.target.value)}
        autoComplete="one-time-code" autoFocus placeholder="123 456" />
      {error && <div className="sec-error" role="alert">{error}</div>}
      <div className="sec-row-actions">
        <button className={`btn btn-sm ${danger ? 'btn-danger' : 'btn-accent'}`} type="submit" disabled={busy || !code.trim()}>{action}</button>
        <button className="btn btn-sm" type="button" onClick={onCancel}>Cancel</button>
      </div>
    </form>
  );
}

function TwoFactor({ o, onDone }: { o: SecurityOverview; onDone: () => void }) {
  const [setup, setSetup] = useState<{ secret: string; uri: string } | null>(null);
  const [code, setCode] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [codes, setCodes] = useState<string[] | null>(null);
  const [prompt, setPrompt] = useState<'off' | 'codes' | null>(null);

  if (codes) return <RecoveryCodes codes={codes} onClose={() => { setCodes(null); onDone(); }} />;

  if (o.twoFactor.enabled) {
    if (prompt) return (
      <CodePrompt
        label={prompt === 'off' ? 'Enter a code from your authenticator app to turn two-step sign-in off' : 'Enter a code from your authenticator app to replace the recovery codes'}
        action={prompt === 'off' ? 'Turn off' : 'Replace codes'} danger={prompt === 'off'}
        onCancel={() => setPrompt(null)}
        onSubmit={async c => {
          if (prompt === 'off') {
            const r = await security.disableTwoFactor(c);
            if (!r.ok) return r.error;
            setPrompt(null); onDone(); return null;
          }
          const r = await security.newRecoveryCodes(c);
          if (!r.ok) return r.error;
          setPrompt(null); setCodes(r.data.recoveryCodes); return null;
        }} />
    );
    return <>
      <p className="sec-line"><Pill tone="ok">On</Pill> since {day(o.twoFactor.enabledAt)}. Every sign-in asks for a code from your authenticator app.</p>
      <p className={`sec-line ${o.twoFactor.recoveryCodesLeft <= 3 ? 'sec-warn-text' : ''}`}>
        {o.twoFactor.recoveryCodesLeft} recovery code{o.twoFactor.recoveryCodesLeft === 1 ? '' : 's'} left.
      </p>
      <div className="sec-row-actions">
        <button className="btn btn-sm" onClick={() => setPrompt('codes')}>New recovery codes</button>
        <button className="btn btn-sm" onClick={() => setPrompt('off')}>Turn off</button>
      </div>
    </>;
  }

  if (!setup) return <>
    <p className="sec-line"><Pill tone="warn">Off</Pill> Anyone with your password, or your Google session, gets in.</p>
    <p className="sec-hint">
      You’ll need an authenticator app (Google Authenticator, 1Password, Authy…). After this, a script that signs in
      with the password alone stops working — give it an API key below first.
    </p>
    {error && <div className="sec-error" role="alert">{error}</div>}
    <div className="sec-row-actions">
      <button className="btn btn-accent btn-sm" disabled={busy} onClick={async () => {
        setBusy(true); setError(null);
        const r = await security.startTwoFactor();
        setBusy(false);
        if (r.ok) setSetup(r.data); else setError(r.error);
      }}>Set up two-step sign-in</button>
    </div>
  </>;

  return (
    <form className="sec-form" onSubmit={async e => {
      e.preventDefault(); setBusy(true); setError(null);
      const r = await security.confirmTwoFactor(code.trim());
      setBusy(false);
      if (!r.ok) { setError(r.error); setCode(''); return; }
      setSetup(null); setCode(''); setCodes(r.data.recoveryCodes);
    }}>
      <div className="sec-setup">
        <QrCode text={setup.uri} />
        <div>
          <p className="sec-line"><strong>1.</strong> Scan this with your authenticator app, or type the key in by hand:</p>
          <code className="sec-secret">{setup.secret.replace(/(.{4})/g, '$1 ').trim()}</code>
          <p className="sec-line"><strong>2.</strong> Enter the 6-digit code the app shows.</p>
          <label className="sr-only" htmlFor="sec-setup-code">Code from the app</label>
          <input id="sec-setup-code" className="sec-input sec-input-code" value={code} onChange={e => setCode(e.target.value)}
            inputMode="numeric" autoComplete="one-time-code" placeholder="123 456" autoFocus />
        </div>
      </div>
      {error && <div className="sec-error" role="alert">{error}</div>}
      <div className="sec-row-actions">
        <button className="btn btn-accent btn-sm" type="submit" disabled={busy || code.replace(/\D/g, '').length !== 6}>Turn on</button>
        <button className="btn btn-sm" type="button" onClick={() => { setSetup(null); setCode(''); setError(null); }}>Cancel</button>
      </div>
    </form>
  );
}

// ── API keys ──

const PRESETS: Record<string, { label: string; hint: string; access: string; tools: string[]; paths: string[] }> = {
  none: { label: 'No further limit', hint: '', access: '', tools: [], paths: [] },
  scout: {
    label: 'Job scout only', access: 'write', tools: ['import_job_run'], paths: ['/api/job-runs'],
    hint: 'Can import a job run and attach CVs, and nothing else: one MCP tool and the /api/job-runs endpoints.',
  },
};

function NewKey({ onDone }: { onDone: () => void }) {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState('');
  const [access, setAccess] = useState('write');
  const [expires, setExpires] = useState('90');
  const [preset, setPreset] = useState('none');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [created, setCreated] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);

  if (created) return (
    <div className="sec-reveal">
      <p><strong>Copy this key now.</strong> It is not shown again; Roadmap keeps only a fingerprint of it.</p>
      <code className="sec-secret sec-secret-key">{created}</code>
      <p className="sec-hint">Scripts send it as <code>Authorization: Bearer &lt;key&gt;</code>, on /api and on /mcp.</p>
      <div className="sec-row-actions">
        <button className="btn btn-sm" onClick={async () => setCopied(await copy(created))}>{copied ? 'Copied' : 'Copy'}</button>
        <button className="btn btn-accent btn-sm" onClick={() => { setCreated(null); setCopied(false); onDone(); }}>Done</button>
      </div>
    </div>
  );
  if (!open) return <div className="sec-row-actions"><button className="btn btn-sm" onClick={() => setOpen(true)}>+ New key</button></div>;

  const p = PRESETS[preset];
  return (
    <form className="sec-form" onSubmit={async e => {
      e.preventDefault(); setBusy(true); setError(null);
      const r = await security.createKey({
        name, access: p.access || access, expiresDays: expires === 'never' ? undefined : Number(expires),
        tools: p.tools, paths: p.paths,
      });
      setBusy(false);
      if (!r.ok) { setError(r.error); return; }
      setCreated(r.data.key); setOpen(false); setName(''); setPreset('none');
    }}>
      <label htmlFor="sec-key-name">What will use it?</label>
      <input id="sec-key-name" className="sec-input" value={name} onChange={e => setName(e.target.value)} placeholder="e.g. Job scout (cloud)" autoFocus maxLength={100} />
      <div className="sec-grid">
        <div>
          <label htmlFor="sec-key-limit">Limit</label>
          <select id="sec-key-limit" className="sec-input" value={preset} onChange={e => setPreset(e.target.value)}>
            {Object.entries(PRESETS).map(([k, v]) => <option key={k} value={k}>{v.label}</option>)}
          </select>
        </div>
        <div>
          <label htmlFor="sec-key-access">Access</label>
          <select id="sec-key-access" className="sec-input" value={p.access || access} disabled={!!p.access} onChange={e => setAccess(e.target.value)}>
            <option value="read">Read only</option>
            <option value="write">Read and write</option>
            <option value="admin">Full access (can delete)</option>
          </select>
        </div>
        <div>
          <label htmlFor="sec-key-expires">Expires</label>
          <select id="sec-key-expires" className="sec-input" value={expires} onChange={e => setExpires(e.target.value)}>
            <option value="30">In 30 days</option>
            <option value="90">In 90 days</option>
            <option value="365">In a year</option>
            <option value="never">Never</option>
          </select>
        </div>
      </div>
      {p.hint && <p className="sec-hint">{p.hint}</p>}
      {error && <div className="sec-error" role="alert">{error}</div>}
      <div className="sec-row-actions">
        <button className="btn btn-accent btn-sm" type="submit" disabled={busy || !name.trim()}>Create key</button>
        <button className="btn btn-sm" type="button" onClick={() => { setOpen(false); setError(null); }}>Cancel</button>
      </div>
    </form>
  );
}

function keyLimit(k: SecurityKey): string {
  const parts = [ACCESS_LABEL[k.access] ?? k.access];
  if (k.tools.length) parts.push(`tools: ${k.tools.join(', ')}`);
  if (k.paths.length) parts.push(`paths: ${k.paths.join(', ')}`);
  return parts.join(' · ');
}

// ── a row with a confirm-in-place action ──

function Row({ title, meta, action, onAction, tag }: {
  title: ReactNode; meta: ReactNode; action?: string; onAction?: () => Promise<void>; tag?: ReactNode;
}) {
  const [armed, setArmed] = useState(false);
  const [busy, setBusy] = useState(false);
  return (
    <li className="sec-item">
      <div className="sec-item-main">
        <div className="sec-item-title">{title} {tag}</div>
        <div className="sec-item-meta">{meta}</div>
      </div>
      {action && onAction && (armed
        ? <div className="sec-item-actions">
            <button className="btn btn-danger btn-sm" disabled={busy} onClick={async () => { setBusy(true); await onAction(); setBusy(false); setArmed(false); }}>Confirm</button>
            <button className="btn btn-sm" onClick={() => setArmed(false)}>Keep</button>
          </div>
        : <button className="btn btn-sm" onClick={() => setArmed(true)}>{action}</button>)}
    </li>
  );
}

// ── the page ──

export function SecurityPage() {
  const [o, setO] = useState<SecurityOverview | null>(null);
  const [audit, setAudit] = useState<AuditEvent[] | null>(null);
  const [showTools, setShowTools] = useState(false);
  const [failed, setFailed] = useState(false);

  const load = useCallback(async () => {
    try {
      const [overview, events] = await Promise.all([security.overview(), security.audit(300)]);
      setO(overview); setAudit(events); setFailed(false);
    } catch { setFailed(true); }
  }, []);
  useEffect(() => { void load(); }, [load]);

  if (failed) return <div className="sec-page"><p className="sec-error" role="alert">Couldn’t load the security settings. <button className="btn btn-sm" onClick={() => void load()}>Try again</button></p></div>;
  if (!o) return <div className="sec-page"><p className="sec-hint">Loading…</p></div>;

  const events = (audit ?? []).filter(a => showTools || a.kind !== 'mcp_tool');
  const legacyUsed = o.legacy.tokenLastUsedAt || o.legacy.mcpSecretLastUsedAt;

  return (
    <div className="sec-page m-shell">
      <header className="sec-head">
        <h1>Security</h1>
        <p>Who can get into your Roadmap, and how.</p>
      </header>

      <Card title="Sign-in">
        <ul className="sec-list">
          <li className="sec-item">
            <div className="sec-item-main">
              <div className="sec-item-title">Google {o.google.linked ? <Pill tone="ok">Linked</Pill> : o.google.configured ? <Pill tone="warn">Not used yet</Pill> : <Pill tone="off">Not set up</Pill>}</div>
              <div className="sec-item-meta">
                {o.google.linked ? <>Only <strong>{o.google.email}</strong> can sign in with Google.</>
                  : o.google.configured ? 'Sign out and choose “Continue with Google” once to link your account.'
                  : 'Needs GOOGLE_CLIENT_ID, GOOGLE_CLIENT_SECRET and GOOGLE_ALLOWED_EMAIL on the server.'}
              </div>
            </div>
          </li>
          <li className="sec-item sec-item-stack">
            <div className="sec-item-main">
              <div className="sec-item-title">Password {o.password.set ? <Pill tone="ok">Set</Pill> : o.password.fromEnvironment ? <Pill tone="warn">From the server variable</Pill> : <Pill tone="off">None</Pill>}</div>
              <div className="sec-item-meta">
                {o.password.set ? `Changed ${day(o.password.setAt)}. Stored as a one-way hash.`
                  : o.password.fromEnvironment ? 'The AUTH_PASSWORD variable is the password. Set one here and the variable stops working.'
                  : 'No password: Google is the only way in.'}
              </div>
            </div>
            <PasswordForm o={o} onDone={() => void load()} />
          </li>
        </ul>
      </Card>

      <Card title="Two-step sign-in">
        <TwoFactor o={o} onDone={() => void load()} />
      </Card>

      <Card title="Where you’re signed in"
        aside={o.sessions.length > 1 && <button className="btn btn-sm" onClick={async () => { await security.revokeOtherSessions(); void load(); }}>Sign out everywhere else</button>}>
        <ul className="sec-list">
          {o.sessions.map(s => (
            <Row key={s.id}
              title={<span title={s.userAgent ?? ''}>{device(s.userAgent)}</span>}
              tag={s.current ? <Pill tone="ok">This browser</Pill> : undefined}
              meta={<>Signed in {ago(s.createdAt)} with {s.method === 'google' ? 'Google' : 'the password'}{s.twoFactor ? ' + code' : ''} · active {ago(s.lastSeenAt)}{s.ip ? ` · ${s.ip}` : ''}</>}
              action={s.current ? undefined : 'Sign out'}
              onAction={async () => { await security.revokeSession(s.id); await load(); }} />
          ))}
        </ul>
      </Card>

      <Card title="Connected apps">
        {o.apps.length === 0
          ? <p className="sec-hint">No app is connected. Add Roadmap as a connector in Claude or ChatGPT with its URL; you choose what it may do when it asks.</p>
          : <ul className="sec-list">
              {o.apps.map(a => (
                <Row key={a.id} title={a.name} tag={<Pill tone={a.access === 'admin' ? 'warn' : 'ok'}>{ACCESS_LABEL[a.access] ?? a.access}</Pill>}
                  meta={<>{a.hosts.join(', ')} · connected {day(a.connectedAt)} · last used {ago(a.lastUsedAt)}</>}
                  action="Remove" onAction={async () => { await security.revokeApp(a.id); await load(); }} />
              ))}
            </ul>}
        <p className="sec-hint">Removing an app ends its access at once. To change what it may do, remove it and connect it again.</p>
      </Card>

      <Card title="API keys">
        <p className="sec-hint">For scripts and scheduled jobs, which can’t stop to sign in. A key never reaches this Security page.</p>
        {o.keys.length > 0 && <ul className="sec-list">
          {o.keys.map(k => (
            <Row key={k.id} title={k.name} tag={k.issuedByApp ? <Pill tone="off">Issued by an app</Pill> : undefined}
              meta={<><code>{k.prefix}…</code> · {keyLimit(k)} · {k.expiresAt ? `expires ${day(k.expiresAt)}` : 'never expires'} · last used {ago(k.lastUsedAt)}</>}
              action="Revoke" onAction={async () => { await security.revokeKey(k.id); await load(); }} />
          ))}
        </ul>}
        <NewKey onDone={() => void load()} />
      </Card>

      <Card title="Old credentials">
        <p className="sec-line">
          {o.legacy.on ? <Pill tone="warn">Still accepted</Pill> : <Pill tone="ok">Refused</Pill>}{' '}
          The 30-day login tokens older scripts hold{o.legacy.mcpSecretConfigured ? ', and the MCP_SECRET variable' : ''}.
        </p>
        <p className="sec-hint">
          Login token last used: {ago(o.legacy.tokenLastUsedAt)}.
          {o.legacy.mcpSecretConfigured && <> MCP_SECRET last used: {ago(o.legacy.mcpSecretLastUsedAt)}.</>}
          {o.legacy.on && (legacyUsed
            ? ' Something still uses them — give it an API key, then turn these off.'
            : ' Neither has been used since this page was added. Let your scheduled jobs run once before turning them off: if these still say “never”, nothing needs them.')}
        </p>
        <div className="sec-row-actions">
          <button className={`btn btn-sm ${o.legacy.on ? 'btn-accent' : ''}`} onClick={async () => { await security.setLegacy(!o.legacy.on); void load(); }}>
            {o.legacy.on ? 'Turn old credentials off' : 'Accept old credentials again'}
          </button>
        </div>
      </Card>

      <Card title="Activity"
        aside={<label className="sec-check"><input type="checkbox" checked={showTools} onChange={e => setShowTools(e.target.checked)} /> Show tool calls</label>}>
        {events.length === 0 ? <p className="sec-hint">Nothing yet.</p> : (
          <div className="sec-table-wrap">
            <table className="sec-table">
              <thead><tr><th>When</th><th>What</th><th>Who</th><th>Detail</th></tr></thead>
              <tbody>
                {events.slice(0, 150).map(a => (
                  <tr key={a.id} className={a.ok ? '' : 'sec-row-bad'}>
                    <td>{when(a.at)}</td>
                    <td>{a.ok ? '' : '✕ '}{AUDIT_LABEL[a.kind] ?? a.kind}</td>
                    <td>{a.actor}</td>
                    <td>{a.detail}{a.ip ? <span className="sec-ip"> {a.ip}</span> : null}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </div>
  );
}
