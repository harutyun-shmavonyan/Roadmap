"""Call the deployed Roadmap's MCP tools over HTTP, so large Markdown goes from a file, not a tool call.

Credentials: ROADMAP_URL and ROADMAP_TOKEN from the environment, else ~/.config/roadmap/credentials.env.
A session with the Roadmap connector and nothing on disk gets a key from the MCP tool issue_api_token.
"""
import json
import os
import urllib.error
import urllib.request

DEFAULT_URL = "https://roadmap-app.up.railway.app"


def _credentials():
    env = {}
    path = os.path.expanduser("~/.config/roadmap/credentials.env")
    if os.path.exists(path):
        for line in open(path, encoding="utf-8"):
            line = line.strip()
            if line and not line.startswith("#") and "=" in line:
                k, v = line.split("=", 1)
                env[k.strip()] = v.strip().strip('"').strip("'")
    url = os.environ.get("ROADMAP_URL") or env.get("ROADMAP_URL") or DEFAULT_URL
    token = os.environ.get("ROADMAP_TOKEN") or env.get("ROADMAP_TOKEN")
    if not token:
        raise SystemExit(
            "No ROADMAP_TOKEN. Call the Roadmap MCP tool issue_api_token and write\n"
            "  ROADMAP_URL=<url>\n  ROADMAP_TOKEN=<token>\n"
            "to ~/.config/roadmap/credentials.env (mode 600).")
    return url.rstrip("/"), token


def call(tool, arguments):
    """Run one MCP tool and return its result, parsed from JSON when it is JSON."""
    url, token = _credentials()
    body = json.dumps({"jsonrpc": "2.0", "id": 1, "method": "tools/call",
                       "params": {"name": tool, "arguments": arguments}}).encode("utf-8")
    req = urllib.request.Request(url + "/mcp", data=body, headers={
        "Content-Type": "application/json",
        "Accept": "application/json, text/event-stream",
        "Authorization": "Bearer " + token,
    })
    try:
        raw = urllib.request.urlopen(req, timeout=180).read().decode("utf-8")
    except urllib.error.HTTPError as e:
        raise SystemExit(f"{tool}: HTTP {e.code} from {url}/mcp: {e.read().decode('utf-8', 'replace')[:400]}")
    except urllib.error.URLError as e:
        raise SystemExit(f"{tool}: cannot reach {url} ({e.reason}). Is the sandbox allowed to reach this host?")
    message = None
    for line in raw.splitlines():          # the answer comes back as an SSE 'data:' line
        if line.startswith("data:"):
            message = json.loads(line[5:])
    if message is None:
        message = json.loads(raw)
    if "error" in message:
        raise SystemExit(f"{tool}: {json.dumps(message['error'])}")
    result = message["result"]
    text = "".join(part.get("text", "") for part in result.get("content", []))
    if result.get("isError"):
        raise SystemExit(f"{tool}: {text}")
    try:
        return json.loads(text)
    except ValueError:
        return text
