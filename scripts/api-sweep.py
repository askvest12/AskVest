#!/usr/bin/env python3
"""Sweep every AskVest API endpoint over HTTP against the smoke stack.

Signs up two users, takes user A through the full real-money eligibility
journey (consents, country, KYC webhook, PIN), funds the real book via the
diagnostics probe, then exercises every route in the OpenAPI document and
writes a full request/response transcript.

Usage: python3 scripts/api-sweep.py [base_url] > docs/verification/api-sweep-transcript.log
Requires: running smoke stack, Mailpit on :18025, KYC webhook secret in env
(or .env ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET).
"""
import json
import os
import re
import subprocess
import sys
import time
import urllib.request
import urllib.error
import uuid

BASE = sys.argv[1] if len(sys.argv) > 1 else "http://localhost:5081"
MAILPIT = os.environ.get("ASKVEST_SMOKE_MAILPIT_URL", "http://localhost:18025")
PASS = "SweepHorseCorrect1"
PIN = "135790"
RUN = str(int(time.time()))

_env = {}
try:
    for line in open(os.path.join(os.path.dirname(__file__), "..", ".env")):
        if "=" in line and not line.startswith("#"):
            k, v = line.strip().split("=", 1)
            _env[k] = v
except OSError:
    pass
KYC_SECRET = os.environ.get("ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET") or _env.get(
    "ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET", "")

EMAIL_A = f"sweep-a-{RUN}@smoke.test"
EMAIL_B = f"sweep-b-{RUN}@smoke.test"

KEY = [0]
TRANSCRIPT = []


def log(line=""):
    TRANSCRIPT.append(line)
    print(line, flush=True)


def req(method, path, body=None, token=None, key=None, ctype="application/json",
        extra_headers=None, raw_body=None, timeout=15):
    """One HTTP call; appends request/response to the transcript."""
    KEY[0] += 1
    idem = key if key is not None else f"sweep-{RUN}-{KEY[0]}"
    headers = {"Content-Type": ctype}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    if idem is not None and method not in ("GET", "HEAD"):
        headers["Idempotency-Key"] = idem
    if extra_headers:
        headers.update(extra_headers)
    data = raw_body if raw_body is not None else (
        json.dumps(body) if body is not None else None)
    if isinstance(data, str):
        data = data.encode()
    r = urllib.request.Request(BASE + path, data=data, headers=headers, method=method)
    log(f">>> {method} {path}" + (f"  Idempotency-Key: {idem}" if idem and method not in ("GET", "HEAD") else ""))
    if data:
        log(">>> body: " + (data.decode()[:800] if isinstance(data, bytes) else str(data)[:800]))
    try:
        with urllib.request.urlopen(r, timeout=timeout) as resp:
            status, payload = resp.status, resp.read().decode(errors="replace")
    except urllib.error.HTTPError as e:
        status, payload = e.code, e.read().decode(errors="replace")
    except Exception as e:
        status, payload = -1, f"<transport error: {e}>"
    log(f"<<< {status}")
    log(payload[:1500])
    log("")
    try:
        return status, json.loads(payload)
    except Exception:
        return status, {"_raw": payload}


def jget(resp, *path):
    cur = resp
    for p in path:
        if isinstance(p, int):
            cur = cur[p]
        else:
            cur = cur[p]
    return cur


def mailpit_code(email, needle="code is ", subject_hint=None):
    for _ in range(20):
        try:
            with urllib.request.urlopen(
                    f"{MAILPIT}/api/v1/messages?limit=50", timeout=10) as r:
                msgs = json.load(r)["messages"]
            for m in msgs:
                if any(t["Address"] == email for t in m["To"]) and (
                        subject_hint is None or subject_hint.lower() in m.get("Subject", "").lower()):
                    with urllib.request.urlopen(
                            f"{MAILPIT}/api/v1/message/{m['ID']}", timeout=10) as r:
                        text = json.load(r)["Text"]
                    match = re.search(re.escape(needle) + r"(\d{6})", text)
                    if match:
                        return match.group(1)
        except Exception:
            pass
        time.sleep(1.5)
    return None


def signup(email):
    st, _ = req("POST", "/api/v1/auth/sign-up", {"email": email, "password": PASS}, key=None)
    code = mailpit_code(email)
    if code:
        req("POST", "/api/v1/auth/verify-email", {"email": email, "code": code}, key=None)
    st, body = req("POST", "/api/v1/auth/login", {
        "email": email, "password": PASS,
        "device": {"installationId": f"dev-{email[:12]}", "platform": "android",
                   "deviceName": "Sweep", "appVersion": "1.0.0"}}, key=None)
    data = body.get("data") or {}
    return data.get("accessToken"), data.get("refreshToken")


def hmac_sha256(secret, msg):
    import hmac, hashlib
    return hmac.new(secret.encode(), msg.encode(), hashlib.sha256).hexdigest()


def kyc_approve(token):
    st, body = req("POST", "/api/v1/compliance/kyc/start", {}, token)
    ref = (body.get("data") or {}).get("providerReference")
    payload = {"eventId": f"evt-sweep-{RUN}-{uuid.uuid4().hex[:8]}",
               "providerReference": ref, "outcome": "approved",
               "verifiedCountry": "NG", "fullName": "Sweep User",
               "dateOfBirth": "1990-04-12"}
    raw = json.dumps(payload)
    ts = str(int(time.time()))
    sig = hmac_sha256(KYC_SECRET, f"{ts}.{raw}")
    req("POST", "/api/v1/webhooks/kyc/fake", raw_body=raw,
        ctype="application/json",
        extra_headers={"X-Webhook-Timestamp": ts, "X-Webhook-Signature": sig})


def accept_consents(token):
    st, body = req("GET", "/api/v1/compliance/documents", token=token)
    docs = (body.get("data") or {}).get("documents", [])
    items = [{"type": d["type"], "version": d["version"], "sha256": d["sha256"]}
             for d in docs if not d.get("accepted")]
    if items:
        req("POST", "/api/v1/compliance/consents", {"documents": items}, token)


def real_ready(token):
    accept_consents(token)
    req("PUT", "/api/v1/compliance/country", {"country": "NG"}, token)
    kyc_approve(token)
    # real eligibility requires the what-you-own lesson quiz
    req("POST", "/api/v1/learning/lessons/what-you-own/quiz-attempts",
        {"answers": [{"questionId": "q1", "optionId": "b"},
                     {"questionId": "q2", "optionId": "a"},
                     {"questionId": "q3", "optionId": "a"}]}, token)
    req("POST", "/api/v1/learning/lessons/what-you-own/complete", {}, token)


def section(title):
    log("\n" + "=" * 70)
    log(title)
    log("=" * 70)


# ---------------------------------------------------------------- setup
tok_a, refresh_a = signup(EMAIL_A)
tok_b, _ = signup(EMAIL_B)

section("SETUP: user A consents, country, KYC, PIN")
real_ready(tok_a)
req("POST", "/api/v1/account/pin", {"password": PASS, "pin": PIN}, tok_a)
req("GET", "/api/v1/compliance/eligibility", token=tok_a)

# ids harvested from the API itself
_, cat = req("GET", "/api/v1/catalog/instruments?limit=10", token=tok_a)
instruments = (cat.get("data") or {}).get("items") or []
inst_id = instruments[0]["id"] if instruments else None

# pick the first token that is actually buyable
inst = token_id = chain_id = asset_code = None
for candidate in instruments:
    _, detail = req("GET", f"/api/v1/catalog/instruments/{candidate['id']}", token=tok_a)
    toks = (detail.get("data") or {}).get("tokens") or []
    buyable = next((t for t in toks
                    if t.get("status") == "listed"
                    and (t.get("availability") or {}).get("buyable")), None)
    if buyable:
        inst_id = candidate["id"]
        token_id = buyable["id"]
        chain_id = buyable.get("chainId")
        asset_code = buyable.get("ledgerAssetCode")
        break
inst = detail if inst_id else None

section("SETUP: start practice account, fund real book via diagnostics probe")
req("POST", "/api/v1/practice/account", {}, tok_a)
req("POST", "/api/v1/real/diagnostics/ledger-post",
    {"kind": "credit", "asset": "USD", "amount": "500"}, tok_a)
# gift recipient must be eligible before the gift is created
real_ready(tok_b)

# ---------------------------------------------------------------- sweep
def sweep():
    global inst_id, token_id, chain_id

    # ---- anonymous surface
    section("ANONYMOUS / HEALTH / SYSTEM")
    req("GET", "/health/live")
    req("GET", "/health/ready")
    req("GET", "/metrics")
    req("GET", "/api/v1/system/info", token=tok_a)
    req("GET", "/openapi/v1.json")
    req("POST", "/diagnostics/probe", {"note": "sweep"})
    req("GET", "/api/v1/catalog/instruments")  # no token -> 401
    req("POST", "/api/v1/webhooks/kyc/fake", raw_body="{}",
        extra_headers={"X-Webhook-Timestamp": "1", "X-Webhook-Signature": "bad"})
    req("POST", "/api/v1/webhooks/funding/fake", raw_body="{}",
        extra_headers={"X-Webhook-Timestamp": "1", "X-Webhook-Signature": "bad"})

    # ---- auth
    section("AUTH")
    req("POST", "/api/v1/auth/login", {"email": EMAIL_A, "password": "wrong",
        "device": {"installationId": "x", "platform": "android", "deviceName": "x", "appVersion": "1"}}, key=None)
    req("POST", "/api/v1/auth/sign-up", {"email": EMAIL_A, "password": PASS}, key=None)
    req("POST", "/api/v1/auth/resend-verification", {"email": EMAIL_A}, key=None)
    req("POST", "/api/v1/auth/forgot-password", {"email": EMAIL_A}, key=None)
    req("POST", "/api/v1/auth/refresh",
        {"refreshToken": refresh_a or "invalid", "installationId": "dev-sweep"}, key=None)
    req("POST", "/api/v1/auth/verify-device", {"challengeId": str(uuid.uuid4()), "code": "000000"}, tok_a)

    # ---- account / identity
    section("ACCOUNT / IDENTITY")
    req("GET", "/api/v1/account/me", token=tok_a)
    req("GET", "/api/v1/account/security-events", token=tok_a)
    req("GET", "/api/v1/account/sessions", token=tok_a)
    req("POST", "/api/v1/account/sessions/revoke-others", {}, tok_a)
    req("GET", "/api/v1/account/devices", token=tok_a)
    req("POST", "/api/v1/account/pin/reset-request", {}, tok_a)
    req("POST", "/api/v1/account/pin/change", {"currentPin": PIN, "pin": "975318"}, tok_a)
    req("POST", "/api/v1/account/pin/change", {"currentPin": "975318", "pin": PIN}, tok_a)
    req("GET", "/api/v1/account/me/avatar", token=tok_a)
    req("DELETE", "/api/v1/account/me/avatar", token=tok_a)
    req("GET", "/api/v1/onboarding/checklist", token=tok_a)
    req("PUT", "/api/v1/account/onboarding",
        {"fullName": "Sweep User", "familiarity": "newcomer",
         "goals": ["learn_investing"], "preferredCurrency": "USD"}, tok_a)

    # ---- compliance
    section("COMPLIANCE")
    req("GET", "/api/v1/compliance/documents", token=tok_a)
    req("GET", "/api/v1/compliance/eligibility", token=tok_a)
    req("PUT", "/api/v1/compliance/country", {"country": "NG"}, tok_a)
    req("GET", "/api/v1/compliance/kyc/status", token=tok_a)

    # ---- catalog
    section("CATALOG")
    req("GET", "/api/v1/catalog/chains", token=tok_a)
    req("GET", "/api/v1/catalog/instruments?limit=5", token=tok_a)
    req("GET", f"/api/v1/catalog/instruments/{inst_id}", token=tok_a)
    req("GET", f"/api/v1/catalog/tokens/{token_id}", token=tok_a)

    # ---- market data
    section("MARKET DATA")
    req("GET", "/api/v1/marketdata/status", token=tok_a)
    req("GET", "/api/v1/marketdata/search?q=sample", token=tok_a)
    req("GET", f"/api/v1/marketdata/prices?instrumentIds={inst_id}", token=tok_a)
    req("GET", "/api/v1/marketdata/popular", token=tok_a)
    req("GET", "/api/v1/marketdata/explore", token=tok_a)
    req("GET", "/api/v1/marketdata/explore/categories", token=tok_a)
    req("GET", "/api/v1/marketdata/explore/top-movers", token=tok_a)
    req("GET", f"/api/v1/marketdata/instruments/{inst_id}/candles?interval=1d&from=2026-11-20T00:00:00Z&to=2026-12-01T00:00:00Z", token=tok_a)
    req("GET", f"/api/v1/marketdata/instruments/{inst_id}/history?range=1w", token=tok_a)
    req("GET", f"/api/v1/marketdata/stream?symbols={inst_id}", token=tok_a, timeout=4)  # SSE, times out client-side
    req("GET", "/api/v1/fx/rates", token=tok_a)

    # ---- watchlist
    section("WATCHLIST")
    req("PUT", f"/api/v1/watchlist/{inst_id}", {}, tok_a)
    req("GET", "/api/v1/watchlist", token=tok_a)
    req("GET", "/api/v1/watchlist/page", token=tok_a)
    req("DELETE", f"/api/v1/watchlist/{inst_id}", token=tok_a)

    # ---- learning
    section("LEARNING")
    req("GET", "/api/v1/learning/tracks", token=tok_a)
    st, tracks = req("GET", "/api/v1/learning/tracks", token=tok_a)
    lesson_id = None
    try:
        lesson_id = jget(tracks, "data", 0, "lessons", 0, "id")
    except Exception:
        try:
            lesson_id = "what-you-own"
        except Exception:
            pass
    req("GET", "/api/v1/learning/progress", token=tok_a)
    if lesson_id:
        req("GET", f"/api/v1/learning/lessons/{lesson_id}", token=tok_a)
        req("POST", f"/api/v1/learning/lessons/{lesson_id}/quiz-attempts",
            {"answers": [{"questionId": "q1", "optionId": "b"},
                         {"questionId": "q2", "optionId": "a"},
                         {"questionId": "q3", "optionId": "a"}]}, tok_a)
        req("POST", f"/api/v1/learning/lessons/{lesson_id}/complete", {}, tok_a)

    # ---- practice
    section("PRACTICE")
    req("GET", "/api/v1/practice/account", token=tok_a)
    req("GET", "/api/v1/practice/balances", token=tok_a)
    req("GET", "/api/v1/practice/portfolio", token=tok_a)
    req("GET", "/api/v1/practice/portfolio/summary", token=tok_a)
    req("GET", "/api/v1/practice/portfolio/performance", token=tok_a)
    req("GET", "/api/v1/practice/positions", token=tok_a)
    req("GET", "/api/v1/practice/activity", token=tok_a)
    req("GET", "/api/v1/practice/ledger/entries", token=tok_a)
    st, porder = req("POST", "/api/v1/practice/orders",
                     {"instrumentId": inst_id, "side": "buy", "type": "market", "amount": "25"}, tok_a)
    order_id = None
    try:
        order_id = jget(porder, "data", "id")
    except Exception:
        pass
    req("GET", "/api/v1/practice/orders", token=tok_a)
    if order_id:
        req("GET", f"/api/v1/practice/orders/{order_id}", token=tok_a)
        req("POST", f"/api/v1/practice/orders/{order_id}/cancel", {}, tok_a)
    req("POST", "/api/v1/practice/account/reset", {}, tok_a)
    req("GET", "/api/v1/practice/activity?limit=3", token=tok_a)
    st, pact = req("GET", "/api/v1/practice/activity?limit=3", token=tok_a)
    feed_id = None
    try:
        feed_id = jget(pact, "data", "items", 0, "id")
    except Exception:
        pass
    if feed_id:
        req("GET", f"/api/v1/practice/activity/{feed_id}", token=tok_a)

    # ---- portfolio (both books)
    section("PORTFOLIO / ACTIVITY")
    for book in ("practice", "real"):
        req("GET", f"/api/v1/{book}/portfolio", token=tok_a)
        req("GET", f"/api/v1/{book}/portfolio/summary", token=tok_a)
        req("GET", f"/api/v1/{book}/portfolio/performance", token=tok_a)
        req("GET", f"/api/v1/{book}/activity", token=tok_a)
        req("GET", f"/api/v1/{book}/ledger/entries", token=tok_a)
        req("GET", f"/api/v1/{book}/balances", token=tok_a)
    req("GET", "/api/v1/real/activity?limit=5", token=tok_a)
    st, ract = req("GET", "/api/v1/real/activity?limit=5", token=tok_a)
    rfeed_id = None
    try:
        rfeed_id = jget(ract, "data", "items", 0, "id")
    except Exception:
        pass
    if rfeed_id:
        req("GET", f"/api/v1/real/activity/{rfeed_id}", token=tok_a)
    req("GET", "/api/v1/practice/activity?limit=5", token=tok_a)
    req("GET", "/api/v1/real/deposits", token=tok_a)
    req("GET", "/api/v1/real/withdrawals", token=tok_a)
    req("GET", "/api/v1/real/wallets", token=tok_a)
    req("GET", f"/api/v1/real/wallets/{chain_id}", token=tok_a)

    # ---- real trading
    section("REAL TRADING")
    st, quote = req("POST", "/api/v1/real/quotes",
                    {"tokenId": token_id, "side": "buy", "amount": "25"}, tok_a)
    quote_id = terms = None
    try:
        quote_id = jget(quote, "data", "id")
        terms = jget(quote, "data", "termsHash")
    except Exception:
        pass
    if quote_id:
        req("GET", f"/api/v1/real/quotes/{quote_id}", token=tok_a)
    st, grant = req("POST", "/api/v1/auth/step-up",
                    {"purpose": "authorize_order", "pin": PIN, "binding": terms or ""}, tok_a)
    grant_token = None
    try:
        grant_token = jget(grant, "data", "grantToken")
    except Exception:
        pass
    order_real = None
    if quote_id and grant_token:
        st, order_real = req("POST", "/api/v1/real/orders",
                             {"quoteId": quote_id, "stepUpToken": grant_token}, tok_a)
    req("GET", "/api/v1/real/orders", token=tok_a)
    real_order_id = None
    try:
        real_order_id = jget(order_real, "data", "id")
    except Exception:
        pass
    if real_order_id:
        req("GET", f"/api/v1/real/orders/{real_order_id}", token=tok_a)
        time.sleep(6)
        req("GET", f"/api/v1/real/orders/{real_order_id}", token=tok_a)
        req("POST", f"/api/v1/real/orders/{real_order_id}/cancel", {}, tok_a)

    # ---- funding
    section("FUNDING")
    req("GET", "/api/v1/real/funding/methods", token=tok_a)
    req("POST", "/api/v1/real/funding/accounts", {"currency": "ZAR"}, tok_a)
    req("GET", "/api/v1/real/funding/accounts", token=tok_a)
    req("POST", "/api/v1/real/funding/deposit-intents",
        {"currency": "ZAR", "amount": "10"}, tok_a)
    req("GET", "/api/v1/real/funding/deposit-intents", token=tok_a)
    st, intent = req("POST", "/api/v1/real/funding/deposit-intents",
                     {"currency": "ZAR", "amount": "10"}, tok_a)
    intent_id = None
    try:
        intent_id = jget(intent, "data", "id")
    except Exception:
        pass
    if intent_id:
        req("GET", f"/api/v1/real/funding/deposit-intents/{intent_id}", token=tok_a)
    req("GET", "/api/v1/real/funding/deposits", token=tok_a)
    req("GET", "/api/v1/real/funding/withdrawals", token=tok_a)
    req("GET", "/api/v1/real/funding/beneficiaries", token=tok_a)
    req("GET", "/api/v1/real/funding/conversions", token=tok_a)

    # beneficiary needs a step-up grant bound to the provider reference
    _, me = req("GET", "/api/v1/account/me", token=tok_a)
    user_id = None
    try:
        user_id = jget(me, "data", "id")
    except Exception:
        pass
    import hashlib
    details_joined = "Sweep User|1234567890|Sweep Bank"
    bref = "fpb-" + hashlib.sha256(
        f"fake|{user_id}|ZAR|{details_joined}".encode()).hexdigest()[:24]
    st, bgrant = req("POST", "/api/v1/auth/step-up",
                     {"purpose": "change_withdrawal_address", "pin": PIN,
                      "binding": f"ZAR:{bref}"}, tok_a)
    bgrant_token = None
    try:
        bgrant_token = jget(bgrant, "data", "grantToken")
    except Exception:
        pass
    ben_id = None
    if bgrant_token:
        st, ben = req("POST", "/api/v1/real/funding/beneficiaries",
                      {"currency": "ZAR",
                       "details": {"accountName": "Sweep User", "accountNumber": "1234567890",
                                   "bankName": "Sweep Bank"},
                       "stepUpToken": bgrant_token}, tok_a)
        try:
            ben_id = jget(ben, "data", "id")
        except Exception:
            pass
    if ben_id:
        req("GET", "/api/v1/real/funding/beneficiaries", token=tok_a)
        st, prev = req("POST", "/api/v1/real/funding/withdrawals/previews",
                       {"currency": "ZAR", "receiveAmount": "100", "beneficiaryId": ben_id}, tok_a)
        prev_id = terms_w = None
        try:
            prev_id = jget(prev, "data", "id") or jget(prev, "data", "previewId")
            terms_w = jget(prev, "data", "termsHash")
        except Exception:
            pass
        if prev_id:
            st, wgrant = req("POST", "/api/v1/auth/step-up",
                             {"purpose": "authorize_withdrawal", "pin": PIN,
                              "binding": terms_w or ""}, tok_a)
            wgrant_token = None
            try:
                wgrant_token = jget(wgrant, "data", "grantToken")
            except Exception:
                pass
            if wgrant_token:
                st, wd = req("POST", "/api/v1/real/funding/withdrawals",
                             {"previewId": prev_id, "stepUpToken": wgrant_token}, tok_a)
                wd_id = None
                try:
                    wd_id = jget(wd, "data", "id")
                except Exception:
                    pass
                if wd_id:
                    req("GET", f"/api/v1/real/funding/withdrawals/{wd_id}", token=tok_a)
                    req("POST", f"/api/v1/real/funding/withdrawals/{wd_id}/cancel", {}, tok_a)
        req("DELETE", f"/api/v1/real/funding/beneficiaries/{ben_id}", token=tok_a)

    # conversion quote needs ZAR funding account balance; attempt anyway
    req("POST", "/api/v1/real/funding/conversions/quotes",
        {"pair": "ZAR_USD", "sourceAmount": "100"}, tok_a)

    # ---- wallets withdrawals (token -> address)
    section("WALLETS WITHDRAWALS")
    sweep_addr = "0x" + "1" * 40
    st, agrad = req("POST", "/api/v1/auth/step-up",
                    {"purpose": "change_withdrawal_address", "pin": PIN,
                     "binding": sweep_addr}, tok_a)
    agrant_token = None
    try:
        agrant_token = jget(agrad, "data", "grantToken")
    except Exception:
        pass
    st, addr = req("POST", "/api/v1/real/withdrawal-addresses",
                   {"chainId": chain_id or "eip155:11155111",
                    "address": sweep_addr, "label": "sweep",
                    "stepUpToken": agrant_token or ""}, tok_a)
    address_id = None
    try:
        address_id = jget(addr, "data", "id")
    except Exception:
        pass
    req("GET", "/api/v1/real/withdrawal-addresses", token=tok_a)
    if address_id:
        req("DELETE", f"/api/v1/real/withdrawal-addresses/{address_id}", token=tok_a)
    # token withdrawal preview needs a token balance; try with the bought token
    if token_id and address_id is None:
        pass
    req("POST", "/api/v1/real/withdrawals/previews",
        {"tokenId": token_id or str(uuid.uuid4()), "addressId": str(uuid.uuid4()),
         "grossQuantity": "1"}, tok_a)
    req("GET", "/api/v1/real/withdrawals", token=tok_a)

    # ---- gifts
    section("GIFTS")
    st, gift = req("POST", "/api/v1/real/gifts",
                   {"kind": "cash", "assetCode": "USD", "amount": "5",
                    "recipientEmail": EMAIL_B, "message": "sweep"}, tok_a)
    gift_id = claim_code = None
    try:
        gift_id = jget(gift, "data", "id")
        claim_code = jget(gift, "data", "claimCode")
    except Exception:
        pass
    req("GET", "/api/v1/real/gifts", token=tok_a)
    if gift_id:
        req("GET", f"/api/v1/real/gifts/{gift_id}", token=tok_a)
    if claim_code:
        req("POST", "/api/v1/real/gifts/claim", {"claimCode": claim_code}, tok_b)
        req("POST", "/api/v1/real/gifts/claim", {"claimCode": claim_code}, tok_a)
    if gift_id:
        req("POST", f"/api/v1/real/gifts/{gift_id}/cancel", {}, tok_a)

    # ---- notifications + support + insights
    section("NOTIFICATIONS / SUPPORT / INSIGHTS")
    req("GET", "/api/v1/notifications", token=tok_a)
    req("GET", "/api/v1/notifications/unread-count", token=tok_a)
    req("GET", "/api/v1/notifications/preferences", token=tok_a)
    req("PUT", "/api/v1/notifications/preferences",
        {"preferences": [{"category": "trading", "enabled": False}]}, tok_a)
    st, notifs = req("GET", "/api/v1/notifications?limit=5", token=tok_a)
    notif_id = None
    try:
        notif_id = jget(notifs, "data", "items", 0, "id")
    except Exception:
        pass
    if notif_id:
        req("POST", f"/api/v1/notifications/{notif_id}/read", {}, tok_a)
    req("POST", "/api/v1/notifications/read-all", {}, tok_a)
    st, ticket = req("POST", "/api/v1/support/tickets",
                     {"category": "other", "message": "Sweep test ticket."}, tok_a)
    ticket_id = None
    try:
        ticket_id = jget(ticket, "data", "id")
    except Exception:
        pass
    req("GET", "/api/v1/support/tickets", token=tok_a)
    if ticket_id:
        req("GET", f"/api/v1/support/tickets/{ticket_id}", token=tok_a)
    req("GET", "/api/v1/insights", token=tok_a)
    st, insights = req("GET", "/api/v1/insights?limit=3", token=tok_a)
    insight_id = None
    try:
        insight_id = jget(insights, "data", "items", 0, "id")
    except Exception:
        pass
    if insight_id:
        req("GET", f"/api/v1/insights/{insight_id}", token=tok_a)

    # ---- assistant
    section("ASSISTANT")
    st, msg = req("POST", "/api/v1/assistant/messages",
                  {"text": "What is a tokenized stock?"}, tok_a)
    msg_id = conv_id = None
    try:
        msg_id = jget(msg, "data", "messageId")
        conv_id = jget(msg, "data", "conversationId")
    except Exception:
        pass
    req("GET", "/api/v1/assistant/conversations", token=tok_a)
    if conv_id:
        req("GET", f"/api/v1/assistant/conversations/{conv_id}", token=tok_a)
    if msg_id:
        req("GET", f"/api/v1/assistant/messages/{msg_id}/stream", token=tok_a, timeout=10)
    st, msg2 = req("POST", "/api/v1/assistant/messages",
                   {"conversationId": conv_id, "text": "And what are the risks?"}, tok_a)
    msg2_id = None
    try:
        msg2_id = jget(msg2, "data", "messageId")
    except Exception:
        pass
    if conv_id:
        req("DELETE", f"/api/v1/assistant/conversations/{conv_id}", token=tok_a)
    req("DELETE", "/api/v1/assistant/conversations", token=tok_a)

    # ---- diagnostics probes
    section("DIAGNOSTICS PROBES")
    req("POST", "/api/v1/diagnostics/funding", {"target": "funding", "scenario": "normal"}, tok_a)
    req("POST", "/api/v1/diagnostics/trading-scenario", {"scenario": "normal"}, tok_a)
    req("POST", "/api/v1/diagnostics/assistant-scenario", {"scenario": "normal"}, tok_a)
    req("POST", "/api/v1/diagnostics/wallets-custody-scenario", {"scenario": "normal"}, tok_a)
    req("POST", "/api/v1/diagnostics/wallets-screening-scenario", {"scenario": "normal"}, tok_a)
    req("POST", "/api/v1/diagnostics/marketdata-scenario", {"scenario": "normal"}, tok_a)
    req("POST", "/api/v1/diagnostics/wallets-deposit",
        {"chainId": chain_id or "eip155:11155111",
         "destinationAddress": "0x" + "2" * 40,
         "tokenContractAddress": "0x" + "3" * 40,
         "quantity": "1.5",
         "senderAddress": "0x" + "4" * 40,
         "finality": "confirmed"}, tok_a)

    # ---- account teardown (last: revokes sessions)
    section("ACCOUNT TEARDOWN")
    st, delg = req("POST", "/api/v1/auth/step-up",
                   {"purpose": "delete_account", "pin": PIN}, tok_a)
    del_token = None
    try:
        del_token = jget(delg, "data", "grantToken")
    except Exception:
        pass
    req("POST", "/api/v1/account/deletion-request",
        {"password": PASS, "stepUpToken": del_token or ""}, tok_a)
    req("POST", "/api/v1/account/deletion-cancel", {}, tok_a)
    req("POST", "/api/v1/account/change-password",
        {"currentPassword": PASS, "password": "SweepHorseCorrect2"}, tok_a)
    req("POST", "/api/v1/auth/logout", {}, tok_a)


sweep()
log("\n=== SWEEP COMPLETE ===")
