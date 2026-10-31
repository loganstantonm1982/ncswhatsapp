"""Actual ASP.NET Core + JWT/TLS integration against a local fixture database.

Requires Python cryptography. The ephemeral CA is trusted only by the child API
process through SSL_CERT_FILE. Certificate validation is never disabled. No
Meta, hosted Supabase, customer tokens or mutations of real data are used.
"""
import base64
import datetime as dt
import http.server
import json
import os
from pathlib import Path
import socket
import ssl
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.request
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa
from cryptography.x509.oid import NameOID

root = Path(sys.argv[1]).resolve()
dotnet = str(Path(sys.argv[2]).resolve())
dll = Path(sys.argv[3]).resolve() if len(sys.argv) > 3 else root / "src/Ncs.Connect.Api/bin/Release/net10.0/Ncs.Connect.Api.dll"
report = root / "validation/subscriptions-20261030"
report.mkdir(parents=True, exist_ok=True)
results = []
mode = "not_started"
database_requests = []

def check(name, passed):
    results.append({"name": name, "passed": bool(passed)})
    print(("PASS " if passed else "FAIL ") + name, flush=True)

def available_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]

def encoded(value):
    return base64.urlsafe_b64encode(value).decode().rstrip("=")

def integer(value):
    return encoded(value.to_bytes((value.bit_length() + 7) // 8, "big"))

key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
public = key.public_key().public_numbers()
jwks = {"keys": [{"kty": "RSA", "use": "sig", "kid": "fixture-key", "alg": "RS256", "n": integer(public.n), "e": integer(public.e)}]}

class Fixture(http.server.BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def write_json(self, status, value):
        body = json.dumps(value).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path == "/auth/v1/.well-known/jwks.json":
            self.write_json(200, jwks)
        else:
            self.write_json(404, {"message": "Unexpected fixture route"})

    def do_POST(self):
        if self.headers.get("Transfer-Encoding", "").lower() == "chunked":
            chunks = []
            while True:
                length = int(self.rfile.readline().split(b";", 1)[0], 16)
                if length == 0:
                    while self.rfile.readline().strip():
                        pass
                    break
                chunks.append(self.rfile.read(length))
                self.rfile.read(2)
            payload = b"".join(chunks)
        else:
            payload = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        database_requests.append((self.path, self.headers.get("Authorization"), self.headers.get("apikey"), payload))
        if self.path == "/rest/v1/rpc/ncs_my_subscription":
            if mode == "outage":
                self.write_json(503, {"message": "Fixture outage"})
                return
            if mode == "missing_migration":
                self.write_json(404, {"message": "RPC does not exist"})
                return
            active = mode == "active"
            self.write_json(200, {"status": mode, "plan_code": None if mode == "not_started" else "development",
                                 "expires_at": None if mode == "not_started" else "2099-11-30T00:00:00Z" if active else "2026-10-01T00:00:00Z",
                                 "server_time": "2026-10-30T00:00:00Z", "can_connect": active, "can_send": active})
        elif self.path == "/rest/v1/rpc/ncs_queue_text":
            self.write_json(400, {"message": "SUBSCRIPTION_EXPIRED"})
        else:
            self.write_json(404, {"message": "Unexpected fixture route"})

with tempfile.TemporaryDirectory(prefix="ncs-subscription-tls-") as temporary:
    folder = Path(temporary)
    ca_key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "NCS local fixture CA")])
    now = dt.datetime.now(dt.timezone.utc)
    cert = (x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(ca_key.public_key())
            .serial_number(x509.random_serial_number()).not_valid_before(now - dt.timedelta(minutes=1))
            .not_valid_after(now + dt.timedelta(days=1)).add_extension(x509.BasicConstraints(ca=True, path_length=0), True)
            .add_extension(x509.SubjectAlternativeName([x509.DNSName("localhost")]), False).sign(ca_key, hashes.SHA256()))
    cert_path = folder / "fixture-ca.pem"
    cert_path.write_bytes(cert.public_bytes(serialization.Encoding.PEM))
    key_path = folder / "fixture-key.pem"
    key_path.write_bytes(ca_key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
    fixture = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Fixture)
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    tls.load_cert_chain(cert_path, key_path)
    fixture.socket = tls.wrap_socket(fixture.socket, server_side=True)
    thread = threading.Thread(target=fixture.serve_forever, daemon=True)
    thread.start()
    supabase = f"https://localhost:{fixture.server_port}"
    issuer = supabase + "/auth/v1"
    header = encoded(json.dumps({"alg": "RS256", "kid": "fixture-key", "typ": "JWT"}).encode())
    payload = encoded(json.dumps({"iss": issuer, "aud": "authenticated", "role": "authenticated",
                                  "sub": "11111111-1111-1111-1111-111111111111", "iat": int(time.time()), "exp": int(time.time()) + 600}).encode())
    signed = (header + "." + payload).encode()
    token = signed.decode() + "." + encoded(key.sign(signed, padding.PKCS1v15(), hashes.SHA256()))
    port = available_port()
    base = f"http://127.0.0.1:{port}"
    environment = {k: v for k, v in os.environ.items() if not k.startswith(
        ("Supabase__", "ConnectionSecrets__", "Public__", "ASPNETCORE_", "DOTNET_ENVIRONMENT", "Worker__"))}
    environment.update({"ASPNETCORE_ENVIRONMENT": "Development", "ASPNETCORE_URLS": base,
                        "Worker__Enabled": "false", "Supabase__Url": supabase,
                        "Supabase__PublishableKey": "sb_publishable_fixture", "Supabase__SecretKey": "sb_secret_fixture",
                        "ConnectionSecrets__KeyBase64": base64.b64encode(bytes(range(32))).decode(),
                        "Public__BaseUrl": "https://api.example.invalid", "SSL_CERT_FILE": str(cert_path)})

    def request(path, method="GET", value=None, authorized=True):
        req = urllib.request.Request(base + path, method=method, data=None if value is None else json.dumps(value).encode())
        req.add_header("Content-Type", "application/json")
        if authorized:
            req.add_header("Authorization", "Bearer " + token)
        try:
            with urllib.request.urlopen(req, timeout=8) as response:
                return response.status, json.loads(response.read())
        except urllib.error.HTTPError as error:
            raw = error.read()
            return error.code, json.loads(raw) if raw else {}

    with (report / "http-integration-server.log").open("wb") as output:
        process = subprocess.Popen([dotnet, str(dll)], cwd=root / "src/Ncs.Connect.Api", env=environment, stdout=output, stderr=subprocess.STDOUT)
        try:
            deadline = time.monotonic() + 15
            while True:
                try:
                    request("/health/live", authorized=False)
                    break
                except OSError:
                    if time.monotonic() >= deadline or process.poll() is not None:
                        raise RuntimeError("API did not start")
                    time.sleep(0.1)
            check("Subscription route requires authentication", request("/api/subscription", authorized=False)[0] == 401)
            for state in ["not_started", "active", "expired", "suspended"]:
                mode = state
                status, data = request("/api/subscription")
                check("Authenticated status is readable: " + state, status == 200 and data.get("status") == state)
            for state, code in [("not_started", "SUBSCRIPTION_REQUIRED"), ("expired", "SUBSCRIPTION_EXPIRED"), ("suspended", "SUBSCRIPTION_SUSPENDED")]:
                mode = state
                status, data = request("/api/connections", "POST", {})
                check("Connection denied before Meta probe: " + state, status == 403 and data.get("code") == code)
            mode = "active"
            status, data = request("/api/connections", "POST", {})
            check("Active subscription reaches input validation without a Meta call", status == 400 and data.get("code") == "CONNECTION_INVALID")
            for state in ["outage", "missing_migration"]:
                mode = state
                status, data = request("/api/connections", "POST", {})
                check("Connection fails closed on " + state, status == 503 and data.get("code") == "DATA_SERVICE_UNAVAILABLE")
            mode = "expired"
            status, data = request("/api/messages", "POST", {"conversation_id": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "content": "fixture",
                                                              "client_request_id": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"})
            check("Direct queue rejection is mapped to HTTP 403 with a friendly subscription code", status == 403 and data.get("code") == "SUBSCRIPTION_EXPIRED")
            own_calls = [x for x in database_requests if x[0].endswith("ncs_my_subscription")]
            check("Subscription lookups use the customer JWT and public key; no owner is supplied by desktop",
                  own_calls and all(x[1] == "Bearer " + token and x[2] == "sb_publishable_fixture" and json.loads(x[3]) == {} for x in own_calls))
        finally:
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
            fixture.shutdown()
failed = sum(not x["passed"] for x in results)
(report / "http-integration.json").write_text(json.dumps({"passed": len(results) - failed, "failed": failed,
    "scope": "Actual ASP.NET Core, RSA JWT validation and certificate-validated TLS to a local database fixture; no live integrations or Windows UI", "results": results}, indent=2))
print(f"TOTAL {len(results) - failed} passed; {failed} failed")
sys.exit(bool(failed))
