"""Platform administration: actual ASP.NET Core + JWT/TLS and a local fixture DB.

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
with_mfa = "--mfa" in sys.argv[4:]
report = root / ("validation/account-security-20261031" if with_mfa else "validation/platform-admin-20261030")
report.mkdir(parents=True, exist_ok=True)
results = []
mode = "normal"
database_requests = []
A = "11111111-1111-1111-1111-111111111111"
B = "22222222-2222-2222-2222-222222222222"
commands = {}
subscription = {"status": "active", "plan_code": "development", "expires_at": "2099-11-30T00:00:00Z",
                "server_time": "2026-10-30T00:00:00Z", "can_connect": True, "can_send": True}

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
        if mode == "outage":
            self.write_json(503, {"message": "Fixture private failure: do not disclose sb_secret_fixture"})
            return
        if mode == "missing_migration":
            self.write_json(404, {"message": "Unknown RPC"})
            return
        jwt = self.headers.get("Authorization", "").removeprefix("Bearer ")
        middle = jwt.split(".")[1]
        claims = json.loads(base64.urlsafe_b64decode(middle + "=" * (-len(middle) % 4)))
        is_admin = claims["sub"] == A and mode != "revoked"
        body = json.loads(payload)
        if self.path == "/rest/v1/rpc/ncs_platform_access":
            self.write_json(200, {"is_admin": is_admin})
            return
        if not is_admin:
            self.write_json(403, {"message": "ADMIN_REQUIRED"})
            return
        if with_mfa and claims.get("aal") != "aal2":
            self.write_json(403, {"message": "ADMIN_MFA_REQUIRED"})
            return
        customer = {"id": B, "email": "buyer@example.invalid", "created_at": "2026-10-01T00:00:00Z", "subscription": subscription}
        if self.path == "/rest/v1/rpc/ncs_platform_customers":
            self.write_json(200, {"items": [customer], "next_cursor": None})
        elif self.path == "/rest/v1/rpc/ncs_platform_customer":
            self.write_json(200, customer)
        elif self.path == "/rest/v1/rpc/ncs_platform_customer_history":
            self.write_json(200, [])
        elif self.path == "/rest/v1/rpc/ncs_platform_change_subscription":
            request = body["p_request_id"]
            if request in commands:
                self.write_json(200, commands[request] | {"applied": False})
            else:
                result = ({"applied": False, "succeeded": False, "code": "ADMIN_CHANGE_CANCELLED", "subscription": None}
                          if body["p_cancel"] else {"applied": True, "succeeded": True, "code": None, "subscription": subscription})
                commands[request] = result
                self.write_json(200, result)
        elif self.path == "/rest/v1/rpc/ncs_platform_change_status":
            result = commands.get(body["p_request_id"])
            self.write_json(200, {"found": result is not None, "customer_id": B if result else None,
                                  "result": result | {"applied": False} if result else None})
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
    def make_token(user, aal=None):
        header = encoded(json.dumps({"alg": "RS256", "kid": "fixture-key", "typ": "JWT"}).encode())
        payload = encoded(json.dumps({"iss": issuer, "aud": "authenticated", "role": "authenticated", "sub": user,
                                     "aal": aal, "user_metadata": {"is_admin": True}, "iat": int(time.time()), "exp": int(time.time()) + 600}).encode())
        signed = (header + "." + payload).encode()
        return signed.decode() + "." + encoded(key.sign(signed, padding.PKCS1v15(), hashes.SHA256()))
    token_a, token_b = make_token(A, "aal2" if with_mfa else None), make_token(B, "aal2" if with_mfa else None)
    tokens = {"a": token_a, "b": token_b, "low": make_token(A, "aal1"), "missing": make_token(A)}
    port = available_port()
    base = f"http://127.0.0.1:{port}"
    environment = {k: v for k, v in os.environ.items() if not k.startswith(
        ("Supabase__", "ConnectionSecrets__", "Public__", "ASPNETCORE_", "DOTNET_ENVIRONMENT", "Worker__"))}
    environment.update({"ASPNETCORE_ENVIRONMENT": "Development", "ASPNETCORE_URLS": base,
                        "Worker__Enabled": "false", "Supabase__Url": supabase,
                        "Supabase__PublishableKey": "sb_publishable_fixture", "Supabase__SecretKey": "sb_secret_fixture",
                        "ConnectionSecrets__KeyBase64": base64.b64encode(bytes(range(32))).decode(),
                        "Public__BaseUrl": "https://api.example.invalid", "SSL_CERT_FILE": str(cert_path)})

    def request(path, method="GET", value=None, authorized=True, user="a"):
        if with_mfa:
            time.sleep(0.06)  # Stay below the real 30 requests/second per-user limiter.
        req = urllib.request.Request(base + path, method=method, data=None if value is None else json.dumps(value).encode())
        req.add_header("Content-Type", "application/json")
        if authorized:
            req.add_header("Authorization", "Bearer " + (tokens[user]))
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
            check("Anonymous admin access is rejected", request("/api/admin/access", authorized=False)[0] == 401)
            check("Anonymous customer list is rejected", request("/api/admin/customers", authorized=False)[0] == 401)
            check("A receives positive admin access", request("/api/admin/access")[1].get("is_admin") is True)
            check("B receives no admin access despite editable metadata", request("/api/admin/access", user="b")[1].get("is_admin") is False)
            for route in ["/api/admin/customers", "/api/admin/customers/" + B, "/api/admin/customers/" + B + "/history",
                          "/api/admin/subscription-changes/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"]:
                status, data = request(route, user="b")
                check("B cannot read " + route, status == 403 and data.get("code") == "ADMIN_REQUIRED")
            body = {"customer_id": B, "client_request_id": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "kind": "grant",
                    "days": 30, "plan_code": "development", "suspended": None, "note": "Fixture order", "actor_id": B}
            for route in ["/api/admin/subscription-changes", "/api/admin/subscription-changes/cancel"]:
                check("Anonymous mutation is rejected: " + route, request(route, "POST", body, authorized=False)[0] == 401)
            for route in ["/api/admin/subscription-changes", "/api/admin/subscription-changes/cancel"]:
                status, data = request(route, "POST", body, user="b")
                check("B cannot mutate " + route, status == 403 and data.get("code") == "ADMIN_REQUIRED")
            status, data = request("/api/admin/customers?search=buyer%25%26")
            check("Admin customer list uses the declared contract", status == 200 and data["items"][0]["id"] == B and "next_cursor" in data)
            status, data = request("/api/admin/customers/" + B)
            check("Admin reads the selected customer", status == 200 and data["id"] == B)
            status, data = request("/api/admin/subscription-changes", "POST", body)
            check("Valid grant reaches the database with a positive result", status == 200 and data.get("applied") and data.get("succeeded"))
            status, data = request("/api/admin/subscription-changes", "POST", body)
            check("Grant replay returns the already-processed result", status == 200 and not data.get("applied") and data.get("succeeded"))
            status, data = request("/api/admin/subscription-changes/" + body["client_request_id"])
            check("Pending lookup resolves the same customer and command", status == 200 and data.get("found") and data.get("customer_id") == B)
            cancelled = body | {"client_request_id": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"}
            status, data = request("/api/admin/subscription-changes/cancel", "POST", cancelled)
            check("Cancellation route carries its explicit cancel flag", status == 200 and data.get("code") == "ADMIN_CHANGE_CANCELLED")
            before = len(database_requests)
            status, data = request("/api/admin/subscription-changes", "POST", body | {"days": 0})
            check("Invalid grant is rejected before a database mutation", status == 400 and data.get("code") == "CUSTOMER_INPUT_INVALID" and len(database_requests) == before)
            mutation_calls = [json.loads(x[3]) for x in database_requests if x[0].endswith("ncs_platform_change_subscription")]
            check("An editable actor ID is never forwarded to the database", mutation_calls and all("p_actor" not in x and "actor_id" not in x for x in mutation_calls))
            check("All admin RPCs retain the operator JWT and publishable key", database_requests and all(
                x[1] in ["Bearer " + token_a, "Bearer " + token_b] and x[2] == "sb_publishable_fixture" for x in database_requests))
            if with_mfa:
                check("AAL1 can discover its platform role for MFA setup", request("/api/admin/access", user="low")[1].get("is_admin") is True)
                gated_reads = ["/api/admin/customers", "/api/admin/customers/" + B, "/api/admin/customers/" + B + "/history",
                               "/api/admin/subscription-changes/" + body["client_request_id"], "/api/admin/activation-keys",
                               "/api/admin/orders", "/api/admin/orders/" + B, "/api/admin/orders/" + B + "/history",
                               "/api/admin/orders/commands/" + B]
                for low in ["low", "missing"]:
                    for route in gated_reads:
                        status, data = request(route, user=low)
                        check(low + " assurance cannot read " + route, status == 403 and data.get("code") == "ADMIN_MFA_REQUIRED")
                    for route in ["/api/admin/subscription-changes", "/api/admin/subscription-changes/cancel"]:
                        status, data = request(route, "POST", body, user=low)
                        check(low + " assurance cannot replay a privileged change", status == 403 and data.get("code") == "ADMIN_MFA_REQUIRED")
                parts = token_a.split(".")
                parts[2] = ("A" if parts[2][0] != "A" else "B") + parts[2][1:]
                tokens["forged"] = ".".join(parts)
                count_before = len(database_requests)
                check("A forged AAL2 token is rejected before a database request", request("/api/admin/customers", user="forged")[0] == 401 and len(database_requests) == count_before)
            mode = "revoked"
            check("Revocation is visible without replacing the JWT", request("/api/admin/access")[1].get("is_admin") is False)
            status, data = request("/api/admin/subscription-changes", "POST", body)
            check("Revoked A cannot replay a privileged operation", status == 403 and data.get("code") == "ADMIN_REQUIRED")
            for state in ["outage", "missing_migration"]:
                mode = state
                status, data = request("/api/admin/customers")
                check("Admin data fails closed on " + state, status == 503 and data.get("code") == "DATA_SERVICE_UNAVAILABLE" and "sb_secret" not in json.dumps(data))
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
    "scope": "Actual ASP.NET Core admin routes, RSA JWT validation and certificate-validated TLS to a local database fixture; no live integrations or Windows UI", "results": results}, indent=2))
print(f"TOTAL {len(results) - failed} passed; {failed} failed")
sys.exit(bool(failed))
