#!/usr/bin/env python3
"""End-to-end test of the doors: sign-in, sessions, keys, OAuth consent and /mcp access levels.

Starts the app itself (several times, with different variables) against an EMPTY Postgres
database and a stand-in for Google, so nothing here ever touches a real account. Never point it
at production: it changes the password, turns two-step sign-in on and writes job postings.

    python3 .github/security-test/run.py <path to Roadmap.Api.dll> [postgres connection string]
"""
import base64, hashlib, hmac, http.cookiejar, http.server, json, os, re, struct, subprocess, sys, threading, time
import urllib.error, urllib.parse, urllib.request, uuid

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa

DLL = sys.argv[1]
CONN = sys.argv[2] if len(sys.argv) > 2 else "Host=127.0.0.1;Port=5432;Database=roadmap_security_test;Username=postgres;Password=postgres"
PORT, IDP_PORT = 5058, 5059
BASE, IDP = f"http://127.0.0.1:{PORT}", f"http://127.0.0.1:{IDP_PORT}"
PASSWORD = "test-password"
NEW_PASSWORD = "plum-anchor-violin-saturday-42"
MCP_SECRET = "legacy-mcp-secret-0123456789abcdef"
OWNER = "owner@example.test"
ENV = {
    "PORT": str(PORT), "ConnectionStrings__Default": CONN, "ASPNETCORE_ENVIRONMENT": "Production",
    "JWT_SECRET": "security-test-secret-security-test-secret", "AUTH_PASSWORD": PASSWORD, "MCP_SECRET": MCP_SECRET,
    "GOOGLE_CLIENT_ID": "test-client", "GOOGLE_CLIENT_SECRET": "test-client-secret",
    "GOOGLE_ALLOWED_EMAIL": OWNER, "GOOGLE_ISSUER": IDP,
    "NO_PROXY": "127.0.0.1,localhost", "no_proxy": "127.0.0.1,localhost",
    # The production image's heap limits (Dockerfile): password hashing and the strength estimate
    # have to fit inside them.
    "DOTNET_GCHeapHardLimit": "0x8000000", "DOTNET_GCConserveMemory": "9",
}

failures = []
def check(cond, msg):
    print(("  ok   " if cond else "  FAIL ") + msg, flush=True)
    if not cond: failures.append(msg)

def section(title): print(f"\n== {title}", flush=True)

def b64u(b): return base64.urlsafe_b64encode(b).rstrip(b"=").decode()

# ── a stand-in for Google ──────────────────────────────────────────────────────────────────
KEY = rsa.generate_private_key(public_exponent=65537, key_size=2048)
OTHER_KEY = rsa.generate_private_key(public_exponent=65537, key_size=2048)
IDP_STATE = {"sub": "google-sub-1", "email": OWNER, "verified": True, "bad_signature": False, "codes": {}}

def id_token(nonce):
    header = {"alg": "RS256", "kid": "k1", "typ": "JWT"}
    now = int(time.time())
    claims = {"iss": IDP, "aud": "test-client", "sub": IDP_STATE["sub"], "email": IDP_STATE["email"],
              "email_verified": IDP_STATE["verified"], "nonce": nonce, "iat": now, "exp": now + 300}
    signing = f"{b64u(json.dumps(header).encode())}.{b64u(json.dumps(claims).encode())}".encode()
    key = OTHER_KEY if IDP_STATE["bad_signature"] else KEY
    return signing.decode() + "." + b64u(key.sign(signing, padding.PKCS1v15(), hashes.SHA256()))

class Idp(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def _json(self, body, status=200):
        data = json.dumps(body).encode()
        self.send_response(status); self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data))); self.end_headers(); self.wfile.write(data)
    def do_GET(self):
        u = urllib.parse.urlparse(self.path)
        if u.path == "/.well-known/openid-configuration":
            return self._json({"issuer": IDP, "authorization_endpoint": IDP + "/authorize", "token_endpoint": IDP + "/token",
                               "jwks_uri": IDP + "/jwks", "response_types_supported": ["code"],
                               "subject_types_supported": ["public"], "id_token_signing_alg_values_supported": ["RS256"]})
        if u.path == "/jwks":
            n = KEY.public_key().public_numbers()
            num = lambda i: b64u(i.to_bytes((i.bit_length() + 7) // 8, "big"))
            return self._json({"keys": [{"kty": "RSA", "kid": "k1", "use": "sig", "alg": "RS256", "n": num(n.n), "e": num(n.e)}]})
        self._json({"error": "not found"}, 404)
    def do_POST(self):
        form = urllib.parse.parse_qs(self.rfile.read(int(self.headers["Content-Length"])).decode())
        g = lambda k: form.get(k, [""])[0]
        issued = IDP_STATE["codes"].pop(g("code"), None)
        ok = (issued and g("client_secret") == "test-client-secret" and g("client_id") == "test-client"
              and b64u(hashlib.sha256(g("code_verifier").encode()).digest()) == issued["challenge"])
        if not ok: return self._json({"error": "invalid_grant"}, 400)
        self._json({"id_token": id_token(issued["nonce"]), "access_token": "unused", "token_type": "Bearer"})

threading.Thread(target=http.server.ThreadingHTTPServer(("127.0.0.1", IDP_PORT), Idp).serve_forever, daemon=True).start()

# ── HTTP ───────────────────────────────────────────────────────────────────────────────────
class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *a, **k): return None

class Browser:
    """One cookie jar. Redirects are returned, not followed, so each hop can be inspected."""
    def __init__(self):
        self.jar = http.cookiejar.CookieJar()
        self.opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect,
                                                  urllib.request.HTTPCookieProcessor(self.jar))
    def req(self, method, path, body=None, headers=None, form=None, raw=False):
        h = dict(headers or {})
        data = None
        if form is not None:
            data = urllib.parse.urlencode(form).encode(); h["Content-Type"] = "application/x-www-form-urlencoded"
        elif isinstance(body, (bytes, bytearray)): data = body
        elif body is not None:
            data = json.dumps(body).encode(); h.setdefault("Content-Type", "application/json")
        r = urllib.request.Request(path if path.startswith("http") else BASE + path, data=data, method=method, headers=h)
        try:
            resp = self.opener.open(r, timeout=60)
        except urllib.error.HTTPError as e:
            resp = e
        content = resp.read()
        self.last = resp
        if raw: return resp.status, content
        try: return resp.status, (json.loads(content) if content else None)
        except ValueError: return resp.status, content.decode(errors="replace")
    def location(self): return self.last.headers.get("Location", "")
    def cookie(self, name): return next((c for c in self.jar if c.name == name), None)

def bearer(token): return {"Authorization": f"Bearer {token}"}
anon = Browser()

def mcp_raw(method, params, headers):
    body = {"jsonrpc": "2.0", "id": 1, "method": method, "params": params}
    h = {"Content-Type": "application/json", "Accept": "application/json, text/event-stream"}; h.update(headers)
    status, raw = Browser().req("POST", "/mcp", json.dumps(body).encode(), headers=h, raw=True)
    if status != 200: return status, None
    text = raw.decode()
    msg = json.loads(text) if text.lstrip().startswith("{") else json.loads(next(l[5:] for l in text.splitlines() if l.startswith("data:")))
    return status, msg

def tools(headers):
    status, msg = mcp_raw("tools/list", {}, headers)
    return status, ({t["name"]: t for t in msg["result"]["tools"]} if msg else {})

def call(tool, args, headers):
    status, msg = mcp_raw("tools/call", {"name": tool, "arguments": args}, headers)
    if msg is None: return status, None, None
    res = msg.get("result") or {}
    text = (res.get("content") or [{}])[0].get("text", "")
    return status, bool(res.get("isError")) or "error" in msg, text

def totp(secret, step=None):
    key = base64.b32decode(secret + "=" * (-len(secret) % 8))
    step = int(time.time()) // 30 if step is None else step
    h = hmac.new(key, struct.pack(">Q", step), hashlib.sha1).digest()
    o = h[-1] & 15
    return f"{(struct.unpack('>I', h[o:o + 4])[0] & 0x7fffffff) % 1000000:06d}"

# ── app lifecycle ──────────────────────────────────────────────────────────────────────────
APP = None
def start(extra=None, drop=(), expect_up=True):
    global APP
    env = dict(os.environ); env.update(ENV); env.update(extra or {})
    for k in drop: env.pop(k, None)
    log = open("security-app.log", "a")
    os.makedirs("security-webroot", exist_ok=True)
    with open("security-webroot/index.html", "w") as f: f.write("<!doctype html><title>Roadmap</title>")
    APP = subprocess.Popen(["dotnet", os.path.abspath(DLL), "--webroot", os.path.abspath("security-webroot")], env=env, stdout=log, stderr=subprocess.STDOUT,
                           cwd=os.path.dirname(os.path.abspath(DLL)))
    for _ in range(90):
        if APP.poll() is not None: break
        try:
            urllib.request.build_opener(urllib.request.ProxyHandler({})).open(BASE + "/api/auth/state", timeout=2); return True
        except Exception: time.sleep(1)
    if expect_up: raise SystemExit("app did not start; see security-app.log")
    return False

def stop():
    global APP
    if APP and APP.poll() is None:
        APP.terminate()
        try: APP.wait(20)
        except subprocess.TimeoutExpired: APP.kill()
    APP = None

def sign_in(password, code=None):
    b = Browser()
    s, r = b.req("POST", "/api/auth/login", {"password": password})
    if s == 200 and r.get("twoFactorRequired") and code is not None:
        s, r = b.req("POST", "/api/auth/2fa", {"code": code})
    return b, s, r

try:
    # ══ 1. Refuses to run on a built-in secret ══
    section("Fail closed")
    up = start(drop=("JWT_SECRET",), expect_up=False)
    check(not up and APP.poll() not in (None, 0), "production without JWT_SECRET does not start")
    stop()
    start()

    # ══ 2. The doors are shut, and say so ══
    section("Closed doors and headers")
    s, _ = anon.req("GET", "/api/roadmaps")
    check(s == 401, "/api without a credential → 401")
    h = anon.last.headers
    check(h.get("X-Content-Type-Options") == "nosniff" and h.get("X-Frame-Options") == "DENY"
          and "frame-ancestors 'none'" in (h.get("Content-Security-Policy") or ""), "security headers are on the response")
    s, _ = mcp_raw("tools/list", {}, {})
    check(s == 401, "/mcp without a credential → 401")
    s, st = anon.req("GET", "/api/auth/state")
    check(st == {"authenticated": False, "twoFactorPending": False, "methods": {"password": True, "google": True}},
          "sign-in state names the doors and nothing else")
    s, _ = anon.req("GET", "/api/security")
    check(s == 401, "Security endpoints need a sign-in")
    seeded = "00000000-0000-0000-0000-000000000001"  # the demo roadmap's id, a constant in this public repo
    open_routes = [p for p in ("tasks", "sprints", "habits", "task-projects", "blocks", "customlogs")
                   if anon.req("GET", f"/api/roadmaps/{seeded}/{p}")[0] != 401]
    check(not open_routes, f"every roadmap sub-route needs a sign-in (open: {open_routes})")
    check(anon.req("POST", f"/api/roadmaps/{seeded}/tasks", {"title": "x"})[0] == 401
          and anon.req("DELETE", f"/api/roadmaps/{seeded}/tasks/{seeded}")[0] == 401, "…for writes and deletes too")
    check(anon.req("GET", "/api/anything-new")[0] == 401 and anon.req("POST", f"/api/roadmaps/{seeded}/nodes", {"title": "x"})[0] == 401,
          "a route nobody declared is closed, not open")
    s, page = anon.req("GET", "/some/app/route")
    check(s == 200 and "<title>" in str(page), "the app shell itself is still served to a signed-out browser")

    # ══ 3. Password sign-in as it was: the owner can still get in the day this deploys ══
    section("Password sign-in (before anything is set up)")
    s, r = Browser().req("POST", "/api/auth/login", {"password": "wrong"})
    check(s == 401, "wrong password → 401")
    owner, s, r = sign_in(PASSWORD)
    check(s == 200 and r.get("ok") and not r.get("twoFactorRequired"), "AUTH_PASSWORD still signs in")
    legacy_token = r.get("token")
    check(bool(legacy_token), "legacy: the login response still carries a bearer token for old scripts")
    c = owner.cookie("rm_session")
    set_cookie = " ".join(v for k, v in owner.last.headers.items() if k.lower() == "set-cookie" and v.startswith("rm_session=")).lower()
    check(c is not None and "httponly" in set_cookie and "samesite=lax" in set_cookie and "path=/" in set_cookie,
          "session cookie is HttpOnly and SameSite=Lax")
    s, _ = owner.req("GET", "/api/roadmaps")
    check(s == 200, "the session cookie opens /api")
    s, _ = anon.req("GET", "/api/roadmaps", headers=bearer(legacy_token))
    check(s == 200, "legacy bearer token opens /api while legacy access is on")
    s, _ = anon.req("GET", "/api/security", headers=bearer(legacy_token))
    check(s == 403, "a legacy token cannot reach the Security endpoints")
    s, _ = mcp_raw("tools/list", {}, {"Cookie": f"rm_session={c.value}"})
    check(s == 401, "a session cookie does not open /mcp")

    # ══ 4. Cross-site requests ══
    section("CSRF")
    s, _ = owner.req("POST", "/api/roadmaps", {"name": "csrf-probe"}, headers={"Origin": "https://evil.example"})
    check(s == 403, "a write with another site's Origin is refused")
    s, _ = owner.req("POST", "/api/roadmaps", {"name": "csrf-probe"}, headers={"Sec-Fetch-Site": "cross-site"})
    check(s == 403, "a write marked cross-site by the browser is refused")
    s, rm = owner.req("POST", "/api/roadmaps", {"name": "Security test"}, headers={"Origin": BASE})
    check(s in (200, 201), "the same write from the app's own origin goes through")
    roadmap_id = rm["id"]
    s, _ = anon.req("GET", "/api/roadmaps", headers={**bearer(legacy_token), "Origin": "https://evil.example"})
    check(anon.last.headers.get("Access-Control-Allow-Origin") is None, "no CORS grant on /api for another origin")

    # ══ 5. Password strength and change ══
    section("Password: strength bar and change")
    def strength(p): return owner.req("POST", "/api/security/password/strength", {"password": p}, headers={"Origin": BASE})[1]
    weak, short, good = strength("Password12345!"), strength("x9$Lq"), strength(NEW_PASSWORD)
    check(weak["score"] <= 2 and not weak["acceptable"], f"a common password scores low ({weak['score']}, {weak['label']})")
    check(not short["acceptable"] and "12" in short["problem"], "a short password names the minimum length")
    check(good["score"] >= 3 and good["acceptable"] and good["crackTime"], f"a long passphrase passes ({good['score']}, {good['label']})")
    s, _ = owner.req("POST", "/api/security/password", {"current": "nope", "password": NEW_PASSWORD}, headers={"Origin": BASE})
    check(s == 401, "changing the password needs the current one")
    s, r = owner.req("POST", "/api/security/password", {"current": PASSWORD, "password": "Password12345!"}, headers={"Origin": BASE})
    check(s == 400 and "guess" in r["error"], "the server refuses a weak password whatever the bar showed")
    other, _, _ = sign_in(PASSWORD)
    s, _ = owner.req("POST", "/api/security/password", {"current": PASSWORD, "password": NEW_PASSWORD}, headers={"Origin": BASE})
    check(s == 200, "a strong password is accepted")
    check(other.req("GET", "/api/roadmaps")[0] == 401, "changing the password signs the other browsers out")
    check(sign_in(PASSWORD)[1] == 401, "AUTH_PASSWORD no longer signs in once a password is set in the app")
    check(sign_in(NEW_PASSWORD)[1] == 200, "the new password signs in")
    s, sec = owner.req("GET", "/api/security")
    check(sec["password"]["set"] and not sec["password"]["fromEnvironment"], "Security shows the password as set in the app")

    # ══ 6. API keys ══
    section("API keys")
    def new_key(**body):
        s, r = owner.req("POST", "/api/security/keys", body, headers={"Origin": BASE})
        assert s == 200, (s, r)
        return r["key"], r["details"]["id"]
    read_key, read_id = new_key(name="reader", access="read")
    write_key, _ = new_key(name="writer", access="write", expiresDays=30)
    admin_key, _ = new_key(name="admin", access="admin")
    scout_key, _ = new_key(name="scout", access="write", tools=["import_job_run"], paths=["/api/job-runs"])
    check(read_key.startswith("rk_"), "a key is shown once, with its prefix")
    check(anon.req("GET", "/api/roadmaps", headers=bearer(read_key))[0] == 200, "read key: GET allowed")
    check(anon.req("POST", "/api/roadmaps", {"name": "x"}, headers=bearer(read_key))[0] == 403, "read key: POST refused")
    s, t = anon.req("POST", f"/api/roadmaps/{roadmap_id}/tasks", {"title": "from a key", "priority": "Medium", "estimatedHours": 1, "startDate": "2026-01-05"}, headers=bearer(write_key))
    check(s in (200, 201), "write key: POST allowed")
    task_id = t.get("id") if isinstance(t, dict) else None
    check(anon.req("DELETE", f"/api/roadmaps/{roadmap_id}/tasks/{task_id}", headers=bearer(write_key))[0] == 403, "write key: DELETE refused")
    check(anon.req("DELETE", f"/api/roadmaps/{roadmap_id}/tasks/{task_id}", headers=bearer(admin_key))[0] in (200, 204), "admin key: DELETE allowed")
    check(anon.req("GET", "/api/security", headers=bearer(admin_key))[0] == 403, "even an admin key cannot reach the Security endpoints")
    check(anon.req("GET", "/api/roadmaps", headers=bearer(scout_key))[0] == 403, "path-limited key: other paths refused")
    check(anon.req("GET", "/api/job-runs", headers=bearer(scout_key))[0] == 200, "path-limited key: its own path allowed")
    check(anon.req("GET", "/api/auth/check", headers=bearer(scout_key))[0] == 200 and anon.req("GET", "/api/auth/check", headers=bearer("rk_nope"))[0] == 401,
          "any live key can ask whether it is still good; a made-up one cannot")
    s, r = owner.req("POST", "/api/security/keys", {"name": "bad", "access": "read", "tools": ["delete_note"]}, headers={"Origin": BASE})
    check(s == 400, "a key cannot list a tool above its access level")

    section("MCP access levels (API keys)")
    s, all_tools = tools(bearer(admin_key))
    s, read_tools = tools(bearer(read_key))
    s, write_tools = tools(bearer(write_key))
    check(len(all_tools) > 150 and "delete_note" in all_tools and "issue_api_token" in all_tools, f"admin key sees every tool ({len(all_tools)})")
    check(read_tools and all(n.startswith(("get_", "list_", "search_")) or n == "storage_status" for n in read_tools)
          and "get_due_flashcard_prompts" not in read_tools, f"read key sees only read tools ({len(read_tools)})")
    check("create_task" in write_tools and "delete_task" not in write_tools and "issue_api_token" not in write_tools,
          f"write key sees no delete tool and cannot issue keys ({len(write_tools)})")
    a = all_tools["delete_note"]["annotations"]; b = all_tools["list_roadmaps"]["annotations"]
    check(a.get("destructiveHint") is True and a.get("readOnlyHint") is False and b.get("readOnlyHint") is True and b.get("destructiveHint") is False,
          "tools are marked read-only or destructive for the client")
    s, err, text = call("create_roadmap", {"name": "nope"}, bearer(read_key))
    check(err and "read access" in text, "read key: calling a write tool is refused, with the reason")
    s, err, text = call("list_roadmaps", {}, bearer(read_key))
    check(not err and "Security test" in text, "read key: a read tool works")
    s, scout_tools = tools(bearer(scout_key))
    check(list(scout_tools) == ["import_job_run"], "tool-limited key sees exactly its tool")
    s, err, text = call("list_roadmaps", {}, bearer(scout_key))
    check(err and "limited to" in text, "tool-limited key: another tool is refused")
    posting = {"title": "Senior Engineer", "company": "Acme", "url": "https://example.test/job/1", "source": "test", "bucket": "armenia-compatible", "score": 80}
    s, err, text = call("import_job_run", {"postings": [posting], "queries": ["q"], "raw_count": 1, "run_date": "2026-01-05"}, bearer(scout_key))
    check(not err and '"imported": 1' in text, "the scout key imports a job run")
    s, _, _ = call("list_roadmaps", {}, {"X-Api-Key": read_key})
    check(s == 200, "a key is accepted in X-Api-Key on /mcp")

    # ══ 7. One-posting CV links ══
    section("One-posting CV link")
    s, run = anon.req("GET", "/api/job-runs/2026-01-05", headers=bearer(scout_key))
    posting_id = run["postings"][0]["id"]
    pdf = b"%PDF-1.4\n" + bytes(range(256)) * 4 + b"\n%%EOF"
    boundary = uuid.uuid4().hex
    body = (f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="cv.pdf"\r\nContent-Type: application/pdf\r\n\r\n'.encode()
            + pdf + f"\r\n--{boundary}--\r\n".encode())
    s, _ = anon.req("POST", f"/api/job-runs/postings/{posting_id}/cv", body,
                    headers={**bearer(scout_key), "Content-Type": f"multipart/form-data; boundary={boundary}"})
    check(s in (200, 204), "the scout key attaches a CV")
    s, link = anon.req("POST", f"/api/job-runs/postings/{posting_id}/cv/link", {"minutes": 5}, headers=bearer(scout_key))
    check(s == 200 and "/api/public/cv/" in link["url"], "a link for one posting's CV is issued")
    s, got = anon.req("GET", link["url"], headers={"Origin": "https://jobs.example"}, raw=True)
    check(s == 200 and got == pdf, "the link returns the PDF with no credential")
    check(anon.last.headers.get("Access-Control-Allow-Origin") == "*", "…and may be fetched from an employer's page")
    path = urllib.parse.urlsplit(link["url"]).path
    check(anon.req("GET", path[:-3] + "AAA", raw=True)[0] == 404, "a tampered link is refused")

    # ══ 8. OAuth: consent from a session, access level chosen by the owner ══
    section("OAuth connector")
    s, meta = anon.req("GET", "/.well-known/oauth-authorization-server")
    check(meta["scopes_supported"] == ["roadmap:read", "roadmap:write", "roadmap:admin"], "the three scopes are advertised")
    REDIRECT = "https://claude.ai/api/mcp/auth_callback"
    def connect(browser, access, scope="roadmap:read roadmap:write"):
        s, client = anon.req("POST", "/oauth/register", {"client_name": f"Test app ({access})", "redirect_uris": [REDIRECT],
                                                         "token_endpoint_auth_method": "none"})
        verifier = b64u(os.urandom(40))
        q = {"response_type": "code", "client_id": client["client_id"], "redirect_uri": REDIRECT, "state": "st-1", "scope": scope,
             "code_challenge": b64u(hashlib.sha256(verifier.encode()).digest()), "code_challenge_method": "S256", "resource": BASE + "/mcp"}
        url = "/oauth/authorize?" + urllib.parse.urlencode(q)
        s, page = browser.req("GET", url)
        return client["client_id"], verifier, q, url, s, page
    cid, verifier, q, url, s, page = connect(anon, "nobody")
    back = urllib.parse.parse_qs(urllib.parse.urlsplit(anon.location()).query).get("return", [""])[0]
    check(s == 302 and anon.location().startswith("/?return=") and back == url, "not signed in → sent to the app's sign-in, to come back")
    def allow(browser, access, scope="roadmap:read roadmap:write"):
        cid, verifier, q, url, s, page = connect(browser, access, scope)
        csrf = re.search(r'name="csrf" value="([^"]+)"', page).group(1)
        s, _ = browser.req("POST", "/oauth/authorize", form={**q, "csrf": csrf, "action": "allow", "access": access})
        code = urllib.parse.parse_qs(urllib.parse.urlsplit(browser.location()).query)["code"][0]
        s, tok = anon.req("POST", "/oauth/token", form={"grant_type": "authorization_code", "code": code, "client_id": cid,
                                                        "redirect_uri": REDIRECT, "code_verifier": verifier, "resource": BASE + "/mcp"})
        return cid, tok
    cid, verifier, q, url, s, page = connect(owner, "read", scope="roadmap:read")
    check(s == 200 and "wants access to your Roadmap" in page and "claude.ai" in page and "password" not in page.lower(),
          "signed in → the consent page, naming the app and where the browser goes next; no password field")
    check(re.search(r'value="read" checked', page) is not None, "the level asked for is preselected, never more than read-and-write")
    s, _ = owner.req("POST", "/oauth/authorize", form={**q, "action": "allow", "access": "admin"})
    check(s == 400, "a consent answer without the page's own token is refused")
    s, _ = anon.req("POST", "/oauth/authorize", form={**q, "csrf": re.search(r'name="csrf" value="([^"]+)"', page).group(1), "action": "allow", "access": "admin"})
    check(s == 401, "…and so is one without a session")
    read_cid, read_tok = allow(owner, "read")
    check(read_tok.get("scope") == "roadmap:read" and read_tok.get("refresh_token"), "read-only connector is issued roadmap:read")
    rt = bearer(read_tok["access_token"])
    s, t = tools(rt)
    check(s == 200 and "list_roadmaps" in t and "create_task" not in t, "read-only connector sees only read tools")
    s, err, text = call("create_roadmap", {"name": "nope"}, rt)
    check(err and "Reconnect" in text, "read-only connector: a write is refused and says how to get more")
    check(anon.req("GET", "/api/roadmaps", headers=rt)[0] == 401, "an MCP access token is not a REST token")
    s, ref = anon.req("POST", "/oauth/token", form={"grant_type": "refresh_token", "refresh_token": read_tok["refresh_token"], "client_id": read_cid})
    check(s == 200 and ref["scope"] == "roadmap:read", "refresh keeps the granted level")
    full_cid, full_tok = allow(owner, "admin")
    ft = bearer(full_tok["access_token"])
    s, err, text = call("issue_api_token", {"days": 30}, ft)
    issued = json.loads(text)
    check(not err and issued["token"].startswith("rk_") and issued["days"] == 7 and issued["access"] == "write",
          "issue_api_token: a key of at most 7 days, read and write only")
    ik = bearer(issued["token"])
    check(anon.req("GET", "/api/roadmaps", headers=ik)[0] == 200 and anon.req("DELETE", f"/api/roadmaps/{roadmap_id}", headers=ik)[0] == 403,
          "the issued key reads and writes on /api but cannot delete")
    s, sec = owner.req("GET", "/api/security")
    names = [a["name"] for a in sec["apps"]]
    check(any("admin" in n for n in names) and any("read" in n for n in names) and not any("nobody" in n for n in names),
          "Connected apps lists the connectors that signed in, not the one that never did")
    check(any(k["issuedByApp"] for k in sec["keys"]), "the issued key is listed under API keys")
    s, _ = owner.req("DELETE", f"/api/security/apps/{full_cid}", headers={"Origin": BASE})
    check(s == 204 and tools(ft)[0] == 401, "removing a connector ends its access token at once")
    check(anon.req("GET", "/api/roadmaps", headers=ik)[0] == 401, "…and revokes the key it issued")
    s, _ = anon.req("POST", "/oauth/token", form={"grant_type": "refresh_token", "refresh_token": full_tok["refresh_token"], "client_id": full_cid})
    check(s in (400, 401), "…and its refresh token")

    # ══ 9. Legacy credentials, and turning them off ══
    section("Legacy access")
    check(tools(bearer(MCP_SECRET))[0] == 200, "MCP_SECRET still opens /mcp while legacy access is on")
    s, sec = owner.req("GET", "/api/security")
    check(sec["legacy"]["on"] and sec["legacy"]["tokenLastUsedAt"] and sec["legacy"]["mcpSecretLastUsedAt"],
          "Security shows when the legacy credentials were last used")
    owner.req("POST", "/api/security/legacy", {"on": False}, headers={"Origin": BASE})
    check(tools(bearer(MCP_SECRET))[0] == 401, "legacy off: MCP_SECRET is refused")
    check(anon.req("GET", "/api/roadmaps", headers=bearer(legacy_token))[0] == 401, "legacy off: the old bearer token is refused")
    b, s, r = sign_in(NEW_PASSWORD)
    check(s == 200 and "token" not in r, "legacy off: the login response carries no token")
    check(anon.req("GET", "/api/roadmaps", headers=bearer(read_key))[0] == 200, "API keys are unaffected")
    owner.req("POST", "/api/security/legacy", {"on": True}, headers={"Origin": BASE})

    # ══ 10. Two-step sign-in ══
    section("Two-step sign-in")
    bystander, _, _ = sign_in(NEW_PASSWORD)
    s, setup = owner.req("POST", "/api/security/2fa/start", headers={"Origin": BASE})
    secret = setup["secret"]
    check(s == 200 and setup["uri"].startswith("otpauth://totp/Roadmap:") and secret in setup["uri"], "setup returns the secret and an otpauth:// link")
    check(sign_in(NEW_PASSWORD)[2].get("twoFactorRequired") is False, "an unconfirmed setup does not lock anyone out")
    s, _ = owner.req("POST", "/api/security/2fa/confirm", {"code": "000000"}, headers={"Origin": BASE})
    check(s == 401, "a wrong code does not turn it on")
    step = int(time.time()) // 30
    s, r = owner.req("POST", "/api/security/2fa/confirm", {"code": totp(secret, step)}, headers={"Origin": BASE})
    codes = r.get("recoveryCodes", [])
    check(s == 200 and len(codes) == 10 and len(set(codes)) == 10, "the right code turns it on and returns ten recovery codes")
    check(bystander.req("GET", "/api/roadmaps")[0] == 401 and owner.req("GET", "/api/roadmaps")[0] == 200,
          "sessions opened on one factor are ended; the one that set it up stays")
    b = Browser()
    s, r = b.req("POST", "/api/auth/login", {"password": NEW_PASSWORD})
    check(s == 200 and r == {"twoFactorRequired": True} and b.cookie("rm_session") is None, "the password alone no longer signs in, and yields no token")
    check(b.req("GET", "/api/roadmaps")[0] == 401, "…and nothing is reachable between the two steps")
    check(b.req("GET", "/api/auth/state")[1]["twoFactorPending"], "the sign-in screen is told a code is awaited")
    check(b.req("POST", "/api/auth/2fa", {"code": "123456"})[0] == 401, "a wrong code is refused")
    check(b.req("POST", "/api/auth/2fa", {"code": totp(secret, step)})[0] == 401, "the code already used to set up cannot be replayed")
    s, _ = b.req("POST", "/api/auth/2fa", {"code": totp(secret, step + 1)})
    check(s == 200 and b.req("GET", "/api/roadmaps")[0] == 200, "password + a fresh code signs in")
    check(Browser().req("POST", "/api/auth/2fa", {"code": totp(secret, step + 1)})[0] == 401, "a code without the first factor is worthless")
    b2, s, _ = sign_in(NEW_PASSWORD, codes[0].upper().replace("-", " "))
    check(s == 200, "a recovery code stands in for the app (however it is typed)")
    check(sign_in(NEW_PASSWORD, codes[0])[1] == 401, "…once")
    s, sec = owner.req("GET", "/api/security")
    check(sec["twoFactor"]["enabled"] and sec["twoFactor"]["recoveryCodesLeft"] == 9, "Security shows it on, with nine recovery codes left")
    check(any(x["twoFactor"] and x["current"] for x in sec["sessions"]), "the current session is marked as two-step")

    # ══ 11. Google ══
    section("Google sign-in (stand-in provider)")
    def google(browser, tamper_state=False, reset=False):
        s, _ = browser.req("GET", "/auth/google/start" + ("?reset=1" if reset else ""))
        loc = browser.location()
        q = urllib.parse.parse_qs(urllib.parse.urlsplit(loc).query)
        code = b64u(os.urandom(12))
        IDP_STATE["codes"][code] = {"nonce": q["nonce"][0], "challenge": q["code_challenge"][0]}
        state = "forged" if tamper_state else q["state"][0]
        browser.req("GET", f"/auth/google/callback?code={code}&state={urllib.parse.quote(state)}")
        return loc, q, browser.location()
    g = Browser()
    loc, q, after = google(g)
    check(loc.startswith(IDP + "/authorize?") and q["scope"] == ["openid email"] and q["code_challenge_method"] == ["S256"]
          and q["redirect_uri"] == [BASE + "/auth/google/callback"], "start sends the browser to Google with PKCE, state and nonce")
    check(after == "/" and g.req("GET", "/api/roadmaps")[0] == 401 and g.req("GET", "/api/auth/state")[1]["twoFactorPending"],
          "Google proves the first factor; the code is still asked for")
    s, _ = g.req("POST", "/api/auth/2fa", {"code": codes[1]})
    check(s == 200 and g.req("GET", "/api/roadmaps")[0] == 200, "Google + second factor signs in")
    s, sec = g.req("GET", "/api/security")
    check(sec["google"]["linked"] and sec["google"]["email"] == OWNER, "the Google account is bound")
    def refused(why, **state):
        saved = dict(IDP_STATE); IDP_STATE.update(state)
        b = Browser(); _, _, after = google(b)
        IDP_STATE.update({k: saved[k] for k in ("sub", "email", "verified", "bad_signature")})
        return f"signin_error={why}" in after and b.req("GET", "/api/auth/state")[1]["twoFactorPending"] is False
    check(refused("google_account", email="someone@else.test", sub="other"), "another Google account is refused")
    check(refused("google_account", sub="recycled-address"), "the allowed address on a different Google account id is refused")
    check(refused("google_unverified", verified=False), "an unverified email is refused")
    check(refused("google_token", bad_signature=True), "a token not signed by the provider is refused")
    b = Browser(); _, _, after = google(b, tamper_state=True)
    check("signin_error=google_state" in after, "a callback whose state this browser never sent is refused")
    cid, verifier, q, url, s, page = connect(Browser(), "via-google")
    gb = Browser(); gb.req("GET", "/auth/google/start?return=" + urllib.parse.quote(url, safe=""))
    q2 = urllib.parse.parse_qs(urllib.parse.urlsplit(gb.location()).query)
    code = b64u(os.urandom(12)); IDP_STATE["codes"][code] = {"nonce": q2["nonce"][0], "challenge": q2["code_challenge"][0]}
    gb.req("GET", f"/auth/google/callback?code={code}&state={q2['state'][0]}")
    check(gb.location().startswith("/?return=") and urllib.parse.parse_qs(urllib.parse.urlsplit(gb.location()).query)["return"][0] == url,
          "a connector's sign-in survives the trip through Google")
    gb.req("GET", "/auth/google/start?return=" + urllib.parse.quote("https://evil.example/", safe=""))
    q3 = urllib.parse.parse_qs(urllib.parse.urlsplit(gb.location()).query)
    code = b64u(os.urandom(12)); IDP_STATE["codes"][code] = {"nonce": q3["nonce"][0], "challenge": q3["code_challenge"][0]}
    gb.req("GET", f"/auth/google/callback?code={code}&state={q3['state'][0]}")
    check(gb.location() == "/", "a return address outside the consent page is dropped")

    # ══ 12. Sessions, audit, sign-out ══
    section("Sessions and the audit log")
    s, sec = owner.req("GET", "/api/security")
    check(len(sec["sessions"]) >= 3 and sum(x["current"] for x in sec["sessions"]) == 1, "sessions are listed, the current one marked")
    s, r = owner.req("POST", "/api/security/sessions/revoke-others", headers={"Origin": BASE})
    check(s == 200 and r["revoked"] >= 2 and g.req("GET", "/api/roadmaps")[0] == 401, "signing the other browsers out works")
    s, audit = owner.req("GET", "/api/security/audit?limit=500")
    kinds = {a["kind"] for a in audit}
    need = {"sign_in", "sign_in_failed", "password_changed", "key_created", "app_authorized", "app_revoked", "two_factor_enabled",
            "legacy_off", "mcp_tool", "google_linked", "session_revoked"}
    check(need <= kinds, f"the audit log has every kind of event (missing: {sorted(need - kinds)})")
    check(any(a["kind"] == "mcp_tool" and a["actor"] == "key:scout" and a["detail"] == "import_job_run" and a["ok"] for a in audit),
          "each MCP call is logged with who made it")
    check(any(a["kind"] == "mcp_tool" and not a["ok"] and "refused" in a["detail"] for a in audit), "refused calls are logged too")
    check(not any(NEW_PASSWORD in json.dumps(a) or secret in json.dumps(a) for a in audit), "no secret appears in the log")
    s, _ = owner.req("DELETE", f"/api/security/keys/{read_id}", headers={"Origin": BASE})
    check(s == 204 and anon.req("GET", "/api/roadmaps", headers=bearer(read_key))[0] == 401, "a revoked key stops working")
    s, _ = owner.req("POST", "/api/security/2fa/disable", {"code": "000000"}, headers={"Origin": BASE})
    check(s == 401, "turning two-step sign-in off needs a code")
    owner.req("POST", "/api/auth/logout", headers={"Origin": BASE})
    check(owner.req("GET", "/api/roadmaps")[0] == 401, "sign-out ends the session on the server")

    # ══ 13. Guessing ══
    section("Throttle")
    for _ in range(10): Browser().req("POST", "/api/auth/login", {"password": "guess"})
    s, r = Browser().req("POST", "/api/auth/login", {"password": NEW_PASSWORD})
    check(s == 429 and "Try again" in r["error"], "ten wrong passwords close the password door, even to the right one")
    gb = Browser(); google(gb)
    check(gb.req("POST", "/api/auth/2fa", {"code": codes[2]})[0] == 200, "…but not Google: the owner still gets in")

    # ══ 14. Forgot password, through Google ══
    section("Password reset")
    def ready(b): return b.req("GET", "/api/security")[1]["password"]["resetReady"]
    def set_password(b, new, **proof):
        return b.req("POST", "/api/security/password", {**proof, "password": new}, headers={"Origin": BASE})
    RESET_1, RESET_2 = "copper-lantern-meadow-thursday-17", "walnut-harbor-tango-november-83"
    check(not ready(gb) and set_password(gb, RESET_1, reset=True)[0] == 401, "an ordinary Google sign-in does not allow a reset")
    rb = Browser(); _, q, after = google(rb, reset=True)
    check(after == "/#/security" and q.get("prompt") == ["select_account"], "a reset asks at Google and comes back to the Security tab")
    check(rb.req("GET", "/api/security")[0] == 401 and set_password(rb, RESET_1, reset=True)[0] == 401, "with two-step on, Google alone does not reset")
    check(rb.req("POST", "/api/auth/2fa", {"code": codes[3]})[0] == 200 and ready(rb), "Google + second factor allows it")
    check(set_password(rb, "Password12345!", reset=True)[0] == 400, "a weak new password is still refused")
    ticket = rb.cookie("rm_reset").value
    check(set_password(gb, RESET_1, reset=True)[0] == 401
          and gb.req("POST", "/api/security/password", {"reset": True, "password": RESET_1}, headers={"Origin": BASE, "Cookie": f"rm_session={gb.cookie('rm_session').value}; rm_reset={ticket}"})[0] == 401,
          "the leave belongs to the session that earned it")
    check(set_password(rb, RESET_1, reset=True)[0] == 200, "the password is reset without the old one, though guessing had closed the password door")
    check(gb.req("GET", "/api/roadmaps")[0] == 401 and rb.req("GET", "/api/roadmaps")[0] == 200, "…and the other browsers are signed out")
    replay = {"Origin": BASE, "Cookie": f"rm_session={rb.cookie('rm_session').value}; rm_reset={ticket}"}
    check(not ready(rb) and Browser().req("POST", "/api/security/password", {"reset": True, "password": RESET_2}, headers=replay)[0] == 401, "one reset, once: a kept ticket is spent")
    audit = rb.req("GET", "/api/security/audit?limit=20")[1]
    check(any(a["kind"] == "password_changed" and "reset through Google" in (a["detail"] or "") for a in audit), "the log says it was a reset")
    check(refused("google_account", email="someone@else.test", sub="other"), "another Google account still gets nowhere")

    # ══ 15. Recovery through the deployment ══
    section("Recovery")
    stop(); start({"AUTH_RECOVERY": "totp"})
    b, s, r = sign_in(RESET_1)
    check(sign_in(NEW_PASSWORD)[1] == 401, "after a reset the old password no longer signs in")
    check(s == 200 and r.get("twoFactorRequired") is False, "AUTH_RECOVERY=totp turns two-step sign-in off; the reset password signs in")
    s, setup = b.req("POST", "/api/security/2fa/start", headers={"Origin": BASE})
    b.req("POST", "/api/security/2fa/confirm", {"code": totp(setup["secret"])}, headers={"Origin": BASE})
    stop(); start({"AUTH_RECOVERY": "totp"})
    check(sign_in(RESET_1)[2].get("twoFactorRequired") is True, "the same value is not applied a second time")
    stop(); start({"AUTH_RECOVERY": "all:2"})
    check(sign_in(RESET_1)[1] == 401 and sign_in(PASSWORD)[1] == 200, "AUTH_RECOVERY=all forgets the in-app password; AUTH_PASSWORD signs in again")
    check(b.req("GET", "/api/roadmaps")[0] == 401, "…and ends every session")
finally:
    stop()

print()
if failures:
    print(f"{len(failures)} FAILED:"); [print("  - " + f) for f in failures]
    sys.exit(1)
print("All security checks passed.")
