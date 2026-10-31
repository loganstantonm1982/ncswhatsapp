"""Local unauthenticated boundary tests; never calls real Meta or Supabase."""
import base64
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.request

root = Path(sys.argv[1]).resolve()
dotnet = sys.argv[2]
api = root / "src/Ncs.Connect.Api"
dll = api / "bin/Release/net10.0/Ncs.Connect.Api.dll"
report = root / "validation"
report.mkdir(exist_ok=True)
results = []

def check(name, condition):
    results.append({"name": name, "passed": bool(condition)})
    print(("PASS " if condition else "FAIL ") + name)

env = {k: v for k, v in os.environ.items() if not k.startswith(
    ("Supabase__", "ConnectionSecrets__", "Public__", "ASPNETCORE_", "Worker__"))}
env["ASPNETCORE_ENVIRONMENT"] = "Development"
env["Worker__Enabled"] = "false"
missing = subprocess.run([dotnet, str(dll)], cwd=api, env=env,
                         stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=15)
check("Missing server configuration fails startup before accepting traffic",
      missing.returncode != 0 and b"Missing server setting" in missing.stdout)

with socket.socket() as s:
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
env.update({
    "ASPNETCORE_URLS": f"http://127.0.0.1:{port}",
    "Supabase__Url": "https://auth.example.invalid",
    "Supabase__PublishableKey": "sb_publishable_smoke_test_only",
    "Supabase__SecretKey": "sb_secret_smoke_test_only",
    "ConnectionSecrets__KeyBase64": base64.b64encode(bytes(range(32))).decode(),
    "Public__BaseUrl": "https://api.example.invalid",
})
base = f"http://127.0.0.1:{port}"

def request(path, method="GET", data=None):
    r = urllib.request.Request(base + path, method=method, data=data)
    if data is not None:
        r.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(r, timeout=3) as response:
            return response.status, response.read()
    except urllib.error.HTTPError as e:
        return e.code, e.read()

with (report / "http-server.log").open("wb") as log:
    process = subprocess.Popen([dotnet, str(dll)], cwd=api, env=env,
                               stdout=log, stderr=subprocess.STDOUT)
    try:
        deadline = time.monotonic() + 12
        while True:
            try:
                health_status, health = request("/health/live")
                break
            except OSError:
                if time.monotonic() > deadline or process.poll() is not None:
                    raise RuntimeError("Local API did not start")
                time.sleep(0.1)
        check("Health endpoint serves a versioned liveness result",
              health_status == 200 and json.loads(health)["version"] == "0.1.0")
        status, body = request("/api/config")
        config = json.loads(body)
        check("Public configuration exposes only product, auth URL and publishable key",
              status == 200 and set(config) == {"product", "supabase_url", "publishable_key"}
              and b"sb_secret_" not in body and b"key_base64" not in body)
        check("Connections require authentication", request("/api/connections")[0] == 401)
        check("Queueing a message requires authentication",
              request("/api/messages", "POST", b"{}")[0] == 401)
        check("Realtime negotiation requires authentication",
              request("/inbox/negotiate?negotiateVersion=1", "POST", b"")[0] == 401)
        check("Invalid webhook app route is rejected before database access",
              request("/webhooks/whatsapp/not-an-app")[0] == 404)
        check("Invalid webhook POST route is rejected before database access",
              request("/webhooks/whatsapp/not-an-app", "POST", b"{}")[0] == 404)
    finally:
        process.terminate()
        try:
            process.wait(timeout=6)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()

failed = sum(not x["passed"] for x in results)
output = {"passed": len(results)-failed, "failed": failed,
          "scope": "Real local ASP.NET Core HTTP, fake configuration, worker disabled; no live integrations", "results": results}
(report / "http-smoke.json").write_text(json.dumps(output, indent=2), encoding="utf-8")
sys.exit(bool(failed))
