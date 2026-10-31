"""Manual orders: actual ASP.NET Core + JWT/TLS and a local fixture DB.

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
report = root / "validation/manual-orders-20261030"
report.mkdir(parents=True, exist_ok=True)
results = []
mode = "normal"
database_requests = []
A = "11111111-1111-1111-1111-111111111111"
B = "22222222-2222-2222-2222-222222222222"
commands = {}
orders = {}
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
        def customer_view(value):
            return value | {k: None for k in ["created_by_email", "payment_source", "payment_reference", "payment_note", "paid_by_email", "cancelled_by_email", "cancel_note"]}
        if self.path == "/rest/v1/rpc/ncs_my_orders":
            self.write_json(200, {"items": [customer_view(o) for o in orders.values() if o["customer_id"] == claims["sub"]], "next_cursor": None})
            return
        if self.path == "/rest/v1/rpc/ncs_my_order":
            o = orders.get(body["p_id"])
            self.write_json(200, customer_view(o)) if o and o["customer_id"] == claims["sub"] else self.write_json(404, {"message": "ORDER_UNAVAILABLE"})
            return
        if not is_admin:
            self.write_json(403, {"message": "ADMIN_REQUIRED"})
            return
        if self.path == "/rest/v1/rpc/ncs_platform_orders":
            values = [o for o in orders.values() if body["p_customer"] is None or body["p_customer"] == o["customer_id"]]
            self.write_json(200, {"items": values, "next_cursor": None})
        elif self.path == "/rest/v1/rpc/ncs_platform_order":
            o = orders.get(body["p_id"])
            self.write_json(200, o) if o else self.write_json(404, {"message": "ORDER_UNAVAILABLE"})
        elif self.path == "/rest/v1/rpc/ncs_platform_order_history":
            self.write_json(200, [])
        elif self.path == "/rest/v1/rpc/ncs_platform_order_command_status":
            value = commands.get(body["p_request_id"])
            self.write_json(200, {"found": value is not None, "result": value | {"applied": False} if value else None})
        elif self.path == "/rest/v1/rpc/ncs_platform_order_command":
            request = body["p_request_id"]
            if request in commands:
                self.write_json(200, commands[request] | {"applied": False})
                return
            if body["p_cancel"]:
                value = {"applied": False, "succeeded": False, "code": "ORDER_COMMAND_CANCELLED", "order": None}
            elif body["p_kind"] == "create":
                o = {"id": body["p_order_id"], "customer_id": body["p_customer"], "customer_email": "buyer@example.invalid",
                     "order_number": "NCS-" + body["p_order_id"].replace("-", "").upper(), "created_at": "2026-10-30T00:00:00Z",
                     "created_by_email": "admin@example.invalid", "plan_code": body["p_plan"], "days": body["p_days"],
                     "amount_minor": body["p_amount_minor"], "currency": body["p_currency"], "is_test": body["p_test"], "note": body["p_note"],
                     "status": "pending", "paid_at": None, "fulfilled_at": None, "fulfillment_code": None, "payment_source": None,
                     "payment_reference": None, "payment_note": None, "paid_by_email": None, "cancelled_at": None,
                     "cancelled_by_email": None, "cancel_note": None, "server_time": "2026-10-30T01:00:00Z"}
                orders[o["id"]] = o
                value = {"applied": True, "succeeded": True, "code": None, "order": dict(o)}
            else:
                o = orders[body["p_order_id"]]
                if body["p_kind"] == "confirm_payment":
                    if body["p_amount_minor"] != o["amount_minor"] or body["p_currency"] != o["currency"]:
                        value = {"applied": False, "succeeded": False, "code": "PAYMENT_AMOUNT_MISMATCH", "order": None}
                    else:
                        o.update({"status": "paid", "paid_at": "2026-10-30T01:00:00Z", "fulfilled_at": None if mode == "held" else "2026-10-30T01:00:00Z",
                                  "fulfillment_code": "SUBSCRIPTION_SUSPENDED" if mode == "held" else None, "payment_source": body["p_source"],
                                  "payment_reference": body["p_reference"], "payment_note": body["p_note"], "paid_by_email": "admin@example.invalid"})
                        value = {"applied": True, "succeeded": True, "code": None, "order": dict(o)}
                elif body["p_kind"] == "cancel":
                    if o["status"] == "paid":
                        value = {"applied": False, "succeeded": False, "code": "ORDER_ALREADY_PAID", "order": None}
                    else:
                        o.update({"status": "cancelled", "cancelled_at": "2026-10-30T01:00:00Z", "cancelled_by_email": "admin@example.invalid", "cancel_note": body["p_note"]})
                        value = {"applied": True, "succeeded": True, "code": None, "order": dict(o)}
                else:
                    o.update({"fulfilled_at": "2026-10-30T01:00:00Z", "fulfillment_code": None})
                    value = {"applied": True, "succeeded": True, "code": None, "order": dict(o)}
            commands[request] = value
            self.write_json(200, value)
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
            order_id = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
            body = {"client_request_id": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", "order_id": order_id, "kind": "create",
                    "customer_id": B, "days": 1, "plan_code": "development", "amount_minor": 199, "currency": "USD",
                    "note": "Fixture quote", "payment_source": None, "payment_reference": None, "is_test": True, "actor_id": B}
            paths = [("/api/orders", "GET", None), ("/api/orders/" + order_id, "GET", None), ("/api/admin/orders", "GET", None),
                     ("/api/admin/orders/" + order_id, "GET", None), ("/api/admin/orders/" + order_id + "/history", "GET", None),
                     ("/api/admin/orders/commands/" + body["client_request_id"], "GET", None), ("/api/admin/orders/commands", "POST", body),
                     ("/api/admin/orders/commands/cancel-pending", "POST", body)]
            for route, method, value in paths:
                check("Anonymous access rejected: " + route + " " + method, request(route, method, value, authorized=False)[0] == 401)
            for route, method, value in paths[2:]:
                status, result = request(route, method, value, user="b")
                check("Customer admin access rejected: " + route + " " + method, status == 403 and result.get("code") == "ADMIN_REQUIRED")
            for bad in [{"amount_minor": 0}, {"currency": "XYZ"}, {"is_test": None}, {"days": 0}]:
                n = len(database_requests)
                status, result = request("/api/admin/orders/commands", "POST", body | bad)
                check("Invalid quote rejected before RPC: " + next(iter(bad)), status == 400 and result.get("code") == "ORDER_INPUT_INVALID" and len(database_requests) == n)
            status, result = request("/api/admin/orders/commands", "POST", body)
            check("Admin creates an unpaid test quote with exact minor units", status == 200 and result.get("applied") and result["order"]["amount_minor"] == 199 and result["order"]["is_test"] and result["order"]["status"] == "pending")
            status, result = request("/api/admin/orders/commands", "POST", body)
            check("Creation replay returns its prior result without reapplying", status == 200 and result.get("succeeded") and not result.get("applied"))
            status, result = request("/api/admin/orders?customerId=" + B)
            check("Admin can filter orders by customer", status == 200 and len(result["items"]) == 1)
            status, result = request("/api/orders", user="b")
            check("Customer sees its own quote with operator fields hidden", status == 200 and result["items"][0]["id"] == order_id and result["items"][0]["created_by_email"] is None)
            status, result = request("/api/orders/" + order_id)
            check("Knowing another customer's order number is not authorization", status == 404 and result.get("code") == "ORDER_UNAVAILABLE")
            payment = {"client_request_id": "cccccccc-cccc-cccc-cccc-cccccccccccc", "order_id": order_id, "kind": "confirm_payment",
                       "customer_id": None, "days": None, "plan_code": None, "amount_minor": 199, "currency": "USD", "note": "Fixture private verification",
                       "payment_source": "bank_main", "payment_reference": " tx - one ", "is_test": None, "actor_id": B}
            status, result = request("/api/admin/orders/commands", "POST", payment | {"client_request_id": "dddddddd-dddd-dddd-dddd-dddddddddddd", "amount_minor": 198})
            check("Amount mismatch is a terminal business result, not a false payment success", status == 200 and not result.get("succeeded") and result.get("code") == "PAYMENT_AMOUNT_MISMATCH")
            mode = "held"
            status, result = request("/api/admin/orders/commands", "POST", payment)
            check("A held activation preserves the confirmed payment receipt", status == 200 and result.get("succeeded") and result["order"]["paid_at"] and result["order"]["fulfilled_at"] is None and result["order"]["fulfillment_code"] == "SUBSCRIPTION_SUSPENDED")
            mode = "normal"
            status, result = request("/api/admin/orders/commands", "POST", payment)
            check("A payment replay cannot silently turn a held receipt into a new grant", status == 200 and not result.get("applied") and result["order"]["fulfilled_at"] is None)
            status, result = request("/api/admin/orders/commands/" + payment["client_request_id"])
            check("Read-only command lookup resolves an uncertain payment", status == 200 and result.get("found") and not result["result"]["applied"])
            status, result = request("/api/orders/" + order_id, user="b")
            check("Paid customer view still redacts bank reference and internal notes", status == 200 and result["status"] == "paid" and result["payment_source"] is None and result["payment_reference"] is None and result["payment_note"] is None)
            action = {"client_request_id": "eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee", "order_id": order_id, "kind": "fulfill", "customer_id": None,
                      "days": None, "plan_code": None, "amount_minor": None, "currency": None, "note": "Fixture explicit fulfilment", "payment_source": None,
                      "payment_reference": None, "is_test": None}
            status, result = request("/api/admin/orders/commands", "POST", action)
            check("An explicit fulfilment can complete a paid order", status == 200 and result.get("succeeded") and result["order"]["fulfilled_at"] is not None)
            status, result = request("/api/admin/orders/commands", "POST", action | {"client_request_id": "ffffffff-ffff-ffff-ffff-ffffffffffff", "kind": "cancel"})
            check("Cancelling a paid order is rejected instead of simulating a refund", status == 200 and not result.get("succeeded") and result.get("code") == "ORDER_ALREADY_PAID")
            cancel = body | {"client_request_id": "99999999-9999-9999-9999-999999999999", "order_id": "88888888-8888-8888-8888-888888888888"}
            status, result = request("/api/admin/orders/commands/cancel-pending", "POST", cancel)
            check("Pending cancellation returns a durable cancelled request", status == 200 and result.get("code") == "ORDER_COMMAND_CANCELLED")
            calls = [json.loads(x[3]) for x in database_requests if x[0].endswith("ncs_platform_order_command")]
            check("Caller-supplied actor identity is never forwarded to payment functions", calls and all("p_actor" not in x and "actor_id" not in x for x in calls))
            check("Bank source/reference are canonicalized before reaching the database", any(x.get("p_source") == "BANK_MAIN" and x.get("p_reference") == "TX-ONE" for x in calls))
            check("All order RPCs use validated user JWT and publishable key, never server secret", database_requests and all(x[1] in ["Bearer " + token_a, "Bearer " + token_b] and x[2] == "sb_publishable_fixture" for x in database_requests))
            mode = "revoked"
            status, result = request("/api/admin/orders/commands", "POST", body)
            check("Admin revocation blocks a payment/creation replay without replacing JWT", status == 403 and result.get("code") == "ADMIN_REQUIRED")
            for state in ["outage", "missing_migration"]:
                mode = state
                status, result = request("/api/admin/orders")
                check("Order service fails closed and does not leak private details on " + state, status == 503 and result.get("code") == "DATA_SERVICE_UNAVAILABLE" and "sb_secret" not in json.dumps(result))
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
    "scope": "Actual ASP.NET Core order routes, RSA JWT validation and certificate-validated TLS to a local database fixture; no live integrations or Windows UI", "results": results}, indent=2))
print(f"TOTAL {len(results) - failed} passed; {failed} failed")
sys.exit(bool(failed))
