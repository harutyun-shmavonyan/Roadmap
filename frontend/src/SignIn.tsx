import { useEffect, useRef, useState } from 'react';
import './security.css';
import { auth, type AuthState } from './api';

/* The sign-in screen. Two ways in — Google, or the password — and then, once two-step sign-in is
   set up, a code from the authenticator app whichever way was used. A connector being added in
   Claude or ChatGPT lands here too (?return=/oauth/authorize?…) and is sent back to its consent
   page once the owner is signed in. */

/** Where to go after sign-in: only ever back to the consent page that sent the browser here. */
export function returnTarget(): string | null {
  const r = new URLSearchParams(window.location.search).get('return');
  return r && r.startsWith('/oauth/authorize?') ? r : null;
}

const GOOGLE_ERRORS: Record<string, string> = {
  google_off: 'Google sign-in isn’t set up on this server.',
  google_account: 'That Google account isn’t the one allowed here.',
  google_unverified: 'Google says that email address isn’t verified.',
  google_cancelled: 'Google sign-in was cancelled.',
  google_state: 'That sign-in didn’t complete. Try again.',
  google_token: 'Couldn’t confirm the sign-in with Google. Try again.',
  google_exchange: 'Couldn’t confirm the sign-in with Google. Try again.',
  google_unreachable: 'Couldn’t reach Google. Try again in a moment.',
};

// Google's mark, as its sign-in button guidelines draw it.
const GoogleMark = () => (
  <svg viewBox="0 0 18 18" width="18" height="18" aria-hidden="true">
    <path fill="#4285F4" d="M17.64 9.2c0-.64-.06-1.25-.16-1.84H9v3.48h4.84a4.14 4.14 0 0 1-1.8 2.72v2.26h2.92c1.7-1.57 2.68-3.88 2.68-6.62z" />
    <path fill="#34A853" d="M9 18c2.43 0 4.47-.8 5.96-2.18l-2.92-2.26c-.8.54-1.84.86-3.04.86-2.34 0-4.32-1.58-5.03-3.7H.96v2.33A9 9 0 0 0 9 18z" />
    <path fill="#FBBC05" d="M3.97 10.72a5.41 5.41 0 0 1 0-3.44V4.95H.96a9 9 0 0 0 0 8.1l3.01-2.33z" />
    <path fill="#EA4335" d="M9 3.58c1.32 0 2.5.45 3.44 1.35l2.58-2.58A9 9 0 0 0 .96 4.95l3.01 2.33C4.68 5.16 6.66 3.58 9 3.58z" />
  </svg>
);

export function SignIn({ state, onSignedIn, theme, toggleTheme }: {
  state: AuthState; onSignedIn: () => void; theme: string; toggleTheme: () => void;
}) {
  const [step, setStep] = useState<'first' | 'code'>(state.twoFactorPending ? 'code' : 'first');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(() => {
    const e = new URLSearchParams(window.location.search).get('signin_error');
    return e ? (GOOGLE_ERRORS[e] ?? 'That sign-in didn’t work. Try again.') : null;
  });
  const codeRef = useRef<HTMLInputElement>(null);
  const ret = returnTarget();

  useEffect(() => { if (step === 'code') codeRef.current?.focus(); }, [step]);

  const submitPassword = async () => {
    if (!password || busy) return;
    setBusy(true); setError(null);
    const r = await auth.login(password);
    setBusy(false);
    if (!r.ok) { setError(r.error); return; }
    setPassword('');
    if (r.data.twoFactorRequired) setStep('code'); else onSignedIn();
  };

  const submitCode = async () => {
    if (!code.trim() || busy) return;
    setBusy(true); setError(null);
    const r = await auth.secondFactor(code.trim());
    setBusy(false);
    if (r.ok) { onSignedIn(); return; }
    setCode('');
    setError(r.error);
    // The first step's ticket lasts ten minutes; past that the server asks to start over.
    if (r.error.includes('expired')) setStep('first');
  };

  return (
    <div className="signin-screen">
      <main className="signin-card">
        <div className="signin-head">
          <h1>Roadmap</h1>
          <button className="btn btn-ghost btn-sm" onClick={toggleTheme} aria-label={`Switch to ${theme === 'dark' ? 'light' : 'dark'} mode`}>
            {theme === 'dark' ? '☀️' : '🌙'}
          </button>
        </div>

        {ret && <p className="signin-note">Sign in to continue connecting the app.</p>}

        {step === 'first' ? <>
          {state.methods.google && (
            <a className="signin-google" href={`/auth/google/start${ret ? `?return=${encodeURIComponent(ret)}` : ''}`}>
              <GoogleMark /> <span>Continue with Google</span>
            </a>
          )}
          {state.methods.google && state.methods.password && <div className="signin-or"><span>or</span></div>}
          {state.methods.password && (
            <form onSubmit={e => { e.preventDefault(); void submitPassword(); }}>
              <label className="sr-only" htmlFor="signin-password">Password</label>
              <input id="signin-password" className="signin-input" type="password" value={password} placeholder="Password"
                autoComplete="current-password" autoFocus={!state.methods.google} aria-invalid={!!error}
                onChange={e => setPassword(e.target.value)} />
              {error && <div className="signin-error" role="alert">{error}</div>}
              <button className="btn btn-accent signin-submit" type="submit" disabled={busy || !password}>
                {busy ? 'Signing in…' : 'Sign in'}
              </button>
              {/* Proven through Google; the server then lets the Security tab set a new password. */}
              {state.methods.google && !ret && <a className="signin-forgot" href="/auth/google/start?reset=1">Forgot password?</a>}
            </form>
          )}
          {!state.methods.password && error && <div className="signin-error" role="alert">{error}</div>}
          {!state.methods.password && !state.methods.google && (
            <p className="signin-note">No sign-in method is configured on this server.</p>
          )}
        </> : (
          <form onSubmit={e => { e.preventDefault(); void submitCode(); }}>
            <p className="signin-note">Enter the 6-digit code from your authenticator app.</p>
            <label className="sr-only" htmlFor="signin-code">Authentication code</label>
            <input id="signin-code" ref={codeRef} className="signin-input signin-code" value={code} placeholder="123 456"
              inputMode="text" autoComplete="one-time-code" autoCapitalize="off" spellCheck={false} aria-invalid={!!error}
              onChange={e => setCode(e.target.value)} />
            {error && <div className="signin-error" role="alert">{error}</div>}
            <button className="btn btn-accent signin-submit" type="submit" disabled={busy || !code.trim()}>
              {busy ? 'Checking…' : 'Verify'}
            </button>
            <p className="signin-hint">Lost your phone? Type one of your recovery codes instead.</p>
            <button type="button" className="btn btn-ghost btn-sm" onClick={() => { setStep('first'); setError(null); setCode(''); }}>
              ← Start over
            </button>
          </form>
        )}
      </main>
    </div>
  );
}
