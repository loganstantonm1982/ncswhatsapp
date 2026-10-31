"""Activation keys: actual ASP.NET Core + JWT/TLS and a local fixture DB.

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
report = root / "validation/activation-keys-20261030"
report.mkdir(parents=True, exist_ok=True)
results = []
mode = "normal"
database_requests = []
A = "11111111-1111-1111-1111-111111111111"
B = "22222222-2222-2222-2222-222222222222"
commands = {}
issued_keys = {}
redemptions = {}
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
        if mode == "rate":
            self.write_json(429, {"message": "KEY_TRY_LATER"})
            return
        if mode == "used":
            self.write_json(409, {"message": "KEY_ALREADY_USED"})
            return
        if self.path == "/rest/v1/rpc/ncs_activation_key_redemption_status":
            value = redemptions.get((claims["sub"], body["p_request_id"]))
            self.write_json(200, {"found": value is not None, "result": value | {"applied": False} if value else None})
            return
        if self.path == "/rest/v1/rpc/ncs_redeem_activation_key":
            identity = (claims["sub"], body["p_request_id"])
            if identity in redemptions:
                value = redemptions[identity] | {"applied": False}
            else:
                value = ({"applied": False, "succeeded": False, "code": "KEY_REQUEST_CANCELLED", "subscription": None}
                         if body["p_cancel"] else {"applied": True, "succeeded": True, "code": None, "subscription": subscription})
                redemptions[identity] = value
            self.write_json(200, value)
            return
        if not is_admin:
            self.write_json(403, {"message": "ADMIN_REQUIRED"})
            return
        if self.path == "/rest/v1/rpc/ncs_platform_issue_activation_key":
            existing = issued_keys.get(body["p_id"])
            if existing:
                self.write_json(200, {"found": True, "applied": False, "key": existing})
            elif body["p_check"]:
                self.write_json(200, {"found": False, "applied": False, "key": None})
            else:
                value = {"id": body["p_id"], "suffix": body["p_key"][-8:], "plan_code": body["p_plan"],
                         "days": body["p_days"], "claim_days": body["p_claim_days"], "restricted_customer_id": body["p_restricted_owner"],
                         "restricted_email": "buyer@example.invalid", "note": body["p_note"], "created_by": claims["sub"],
                         "created_by_email": "admin@example.invalid", "created_at": "2026-10-30T00:00:00Z",
                         "claim_expires_at": "2026-11-29T00:00:00Z", "status": "available", "redeemed_by": None,
                         "redeemed_by_email": None, "redeemed_at": None, "revoked_by_email": None, "revoked_at": None,
                         "revoke_note": None, "server_time": "2026-10-30T00:00:00Z"}
                issued_keys[body["p_id"]] = value
                self.write_json(200, {"found": True, "applied": True, "key": value})
        elif self.path == "/rest/v1/rpc/ncs_platform_activation_keys":
            self.write_json(200, {"items": list(issued_keys.values()), "next_cursor": None})
        elif self.path == "/rest/v1/rpc/ncs_platform_revoke_activation_key":
            value = issued_keys[body["p_id"]]
            value.update({"status": "revoked", "revoked_at": "2026-10-30T01:00:00Z", "revoked_by_email": "admin@example.invalid", "revoke_note": body["p_note"]})
            self.write_json(200, {"applied": True, "key": value})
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
    def make_token(user):
        header = encoded(json.dumps({"alg": "RS256", "kid": "fixture-key", "typ": "JWT"}).encode())
        payload = encoded(json.dumps({"iss": issuer, "aud": "authenticated", "role": "authenticated", "sub": user,
                                     "user_metadata": {"is_admin": True}, "iat": int(time.time()), "exp": int(time.time()) + 600}).encode())
        signed = (header + "." + payload).encode()
        return signed.decode() + "." + encoded(key.sign(signed, padding.PKCS1v15(), hashes.SHA256()))
    token_a, token_b = make_token(A), make_token(B)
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
        req = urllib.request.Request(base + path, method=method, data=None if value is None else json.dumps(value).encode())
        req.add_header("Content-Type", "application/json")
        if authorized:
            req.add_header("Authorization", "Bearer " + (token_a if user == "a" else token_b))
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
            key_code = "NCSC-" + "-".join(["A1B2C3D4"] * 8)
            key_id = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
            body = {"id": key_id, "key": key_code, "days": 3, "plan_code": "development", "claim_days": 30,
                    "restricted_customer_id": B, "note": "Fixture order", "actor_id": B}
            redemption = {"client_request_id": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", "key": key_code, "owner_id": A}
            revocation = {"id": key_id, "note": "Fixture revoke"}
            routes = [("/api/admin/activation-keys", "GET", None), ("/api/admin/activation-keys", "POST", body),
                      ("/api/admin/activation-keys/check", "POST", body), ("/api/admin/activation-keys/revoke", "POST", revocation),
                      ("/api/activation-keys/redeem", "POST", redemption), ("/api/activation-keys/cancel", "POST", redemption),
                      ("/api/activation-keys/redemptions/" + redemption["client_request_id"], "GET", None)]
            for route, method, value in routes:
                check("Anonymous access is rejected: " + route + " " + method, request(route, method, value, authorized=False)[0] == 401)
            for route, method, value in routes[:4]:
                status, result = request(route, method, value, user="b")
                check("Customer cannot administer: " + route + " " + method, status == 403 and result.get("code") == "ADMIN_REQUIRED")
            status, result = request("/api/admin/activation-keys/check", "POST", body)
            check("Checking an unknown issuance draft is read-only", status == 200 and not result.get("found") and not issued_keys)
            status, result = request("/api/admin/activation-keys", "POST", body)
            check("Admin issuance returns safe metadata without the full code", status == 200 and result.get("applied") and result["key"]["id"] == key_id and key_code not in json.dumps(result))
            status, result = request("/api/admin/activation-keys", "POST", body)
            check("Issuance replay returns the existing key", status == 200 and result.get("found") and not result.get("applied"))
            status, result = request("/api/admin/activation-keys/check", "POST", body)
            check("Saved issuance can be verified without creating a key", status == 200 and result.get("found") and not result.get("applied"))
            status, result = request("/api/admin/activation-keys")
            check("Issued-key list follows the paging contract", status == 200 and len(result["items"]) == 1 and "next_cursor" in result and "key_hash" not in json.dumps(result))
            for changed in [{"days": 0}, {"claim_days": 3651}, {"key": "wrong"}, {"plan_code": "Bad Plan"}]:
                count = len(database_requests)
                status, result = request("/api/admin/activation-keys", "POST", body | changed)
                check("Invalid input is rejected before a database call: " + next(iter(changed)), status == 400 and result.get("code") == "KEY_INPUT_INVALID" and len(database_requests) == count)
            status, result = request("/api/activation-keys/redeem", "POST", redemption, user="b")
            check("Customer redemption uses its own JWT even with an injected owner field", status == 200 and result.get("succeeded") and result.get("applied") and (B, redemption["client_request_id"]) in redemptions)
            status, result = request("/api/activation-keys/redemptions/" + redemption["client_request_id"], user="b")
            check("Customer can resolve the recorded activation without a POST", status == 200 and result.get("found") and not result["result"]["applied"])
            status, result = request("/api/activation-keys/redemptions/" + redemption["client_request_id"])
            check("Another user cannot see the customer's activation receipt", status == 200 and not result.get("found"))
            status, result = request("/api/activation-keys/redeem", "POST", redemption, user="b")
            check("Recorded activation replay is returned without new time", status == 200 and result.get("succeeded") and not result.get("applied"))
            cancelled = redemption | {"client_request_id": "cccccccc-cccc-cccc-cccc-cccccccccccc"}
            status, result = request("/api/activation-keys/cancel", "POST", cancelled, user="b")
            check("Cancellation forwards a true cancel flag", status == 200 and result.get("code") == "KEY_REQUEST_CANCELLED")
            status, result = request("/api/admin/activation-keys/revoke", "POST", revocation)
            check("Admin can revoke the selected unused key", status == 200 and result["key"]["status"] == "revoked" and result["key"]["id"] == key_id)
            issuing = [json.loads(x[3]) for x in database_requests if x[0].endswith("ncs_platform_issue_activation_key")]
            claiming = [json.loads(x[3]) for x in database_requests if x[0].endswith("ncs_redeem_activation_key")]
            check("Raw key formatting is normalized before the database boundary", issuing and all(x["p_key"] == key_code.replace("-", "") for x in issuing))
            check("Editable issuer and owner IDs never reach key business functions", all("actor_id" not in x and "p_actor" not in x for x in issuing) and all("owner_id" not in x and "p_owner" not in x for x in claiming))
            check("All key RPCs use user JWTs and the publishable key instead of the service secret", database_requests and all(x[1] in ["Bearer " + token_a, "Bearer " + token_b] and x[2] == "sb_publishable_fixture" for x in database_requests))
            mode = "revoked"
            status, result = request("/api/admin/activation-keys", "POST", body)
            check("Revoked admin rights block issuance without a new JWT", status == 403 and result.get("code") == "ADMIN_REQUIRED")
            mode = "rate"
            status, result = request("/api/activation-keys/redeem", "POST", redemption, user="b")
            check("Database redemption rate bounds map to HTTP 429", status == 429 and result.get("code") == "KEY_TRY_LATER")
            mode = "used"
            status, result = request("/api/admin/activation-keys/revoke", "POST", revocation)
            check("Revoking an already used key maps to a clear HTTP conflict", status == 409 and result.get("code") == "KEY_ALREADY_USED")
            for state in ["outage", "missing_migration"]:
                mode = state
                status, result = request("/api/admin/activation-keys")
                check("Key operations fail closed without leaking database secrets on " + state, status == 503 and result.get("code") == "DATA_SERVICE_UNAVAILABLE" and "sb_secret" not in json.dumps(result))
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
