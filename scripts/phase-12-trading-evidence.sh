#!/usr/bin/env bash
# Raw HTTP evidence for Phase 12 real trading.
# Usage: bash scripts/phase-12-trading-evidence.sh > docs/verification/addon-phase-12-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke12"
PIN="135790"
RUN="$(date +%s)"
EMAIL="trading-$RUN@smoke.test"
J='-H Content-Type:application/json'
KYC_SECRET="${ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET:?set ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET}"
PG_USER="${ASKVEST_PG_USER:-askvest_admin}"
PG_DB="${ASKVEST_PG_DB:-askvest}"
PSQL="docker exec askvest-smoke-postgres-1 psql -U $PG_USER -d $PG_DB -tA"

req() { # method path [json] [token] [key]
  local m="$1" p="$2" body="${3:-}" tok="${4:-}" key="${5:-}"
  local args=(-s -o /tmp/askvest-resp.json -w '%{http_code}' -X "$m" "$BASE$p" $J)
  [ -n "$body" ] && args+=(-d "$body")
  [ -n "$tok" ] && args+=(-H "Authorization: Bearer $tok")
  [ -n "$key" ] && args+=(-H "Idempotency-Key: $key")
  local code; code=$(curl "${args[@]}")
  echo ">>> $m $p${key:+  Idempotency-Key: $key}"
  [ -n "$body" ] && echo ">>> body: $body"
  echo "<<< $code"
  head -c 2500 /tmp/askvest-resp.json; echo; echo
}

hmac() { printf '%s.%s' "$1" "$2" | openssl dgst -sha256 -hmac "$3" | awk '{print $NF}'; }

kyc_webhook() {
  local body="$1" ts; ts=$(date +%s)
  curl -s -o /tmp/askvest-resp.json -w '%{http_code}' -X POST "$BASE/api/v1/webhooks/kyc/fake" \
    $J -H "X-Webhook-Timestamp: $ts" -H "X-Webhook-Signature: $(hmac "$ts" "$body" "$KYC_SECRET")" -d "$body"
}

jget() { python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))$1)"; }

signup_user() { # email prefix -> echoes token on stdout file /tmp/p12-token-$1
  local email="$1" prefix="$2"
  req POST /api/v1/auth/sign-up "{\"email\":\"$email\",\"password\":\"$PASS\"}" "" "p12-signup-$prefix-$RUN" >/dev/null
  sleep 2
  local code vcode
  code=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='$email' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
  vcode=$(curl -s "$MAILPIT/api/v1/message/$code" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))")
  req POST /api/v1/auth/verify-email "{\"email\":\"$email\",\"code\":\"$vcode\"}" "" "p12-verify-$prefix-$RUN" >/dev/null
  local login
  login=$(curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p12-login-$prefix-$RUN" -d "{\"email\":\"$email\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-$prefix\",\"platform\":\"android\",\"deviceName\":\"Trading\",\"appVersion\":\"1.0.0\"}}")
  echo "$login" | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])"
}

kyc_approve() { # token
  req POST "/api/v1/compliance/kyc/start" '{}' "$1" >/dev/null
  local ref
  ref=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['providerReference'])")
  local body="{\"eventId\":\"evt-p12-$RUN-$RANDOM\",\"providerReference\":\"$ref\",\"outcome\":\"approved\",\"verifiedCountry\":\"NG\",\"fullName\":\"Trading Smoke\",\"dateOfBirth\":\"1990-04-12\"}"
  echo ">>> POST /api/v1/webhooks/kyc/fake (signed approve)"
  echo "<<< $(kyc_webhook "$body")"; head -c 400 /tmp/askvest-resp.json; echo; echo
}

accept_docs() { # token [include-issuer-terms]
  local token="$1" issuer="${2:-yes}"
  req GET /api/v1/compliance/documents "" "$token" >/dev/null
  local docs
  docs=$(python3 -c "
import json
docs=json.load(open('/tmp/askvest-resp.json'))['data']['documents']
items=[{'type':d['type'],'version':d['version'],'sha256':d['sha256']} for d in docs if not d['accepted'] and (('$issuer'=='yes') or not d['type'].startswith('issuer_terms:'))]
print(json.dumps({'documents':items}))")
  req POST /api/v1/compliance/consents "$docs" "$token" "p12-consents-$RUN-$RANDOM"
}

wait_order() { # token orderId -> prints state, leaves last response in /tmp/askvest-resp.json
  local token="$1" oid="$2" state=""
  for i in $(seq 1 40); do
    req GET "/api/v1/real/orders/$oid" "" "$token" >/dev/null
    state=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['state'])" 2>/dev/null || echo '?')
    case "$state" in executed|failed|cancelled|needs_reconciliation) break;; esac
    sleep 2
  done
  echo "$state"
}

req GET /health/live

echo "=== user A: signup, verify, login ==="
TOKEN=$(signup_user "$EMAIL" "a")
echo ">>> login ok"

echo "=== real trading gated before eligibility ==="
req GET "/api/v1/catalog/instruments/sample-hostile-fixture" "" "$TOKEN"

echo "=== consents (all except issuer_terms) + country + kyc ==="
accept_docs "$TOKEN" no
req PUT /api/v1/compliance/country '{"country":"NG"}' "$TOKEN" "p12-country-a-$RUN"
kyc_approve "$TOKEN"
req POST "/api/v1/learning/lessons/what-you-own/quiz-attempts" '{"answers":[{"questionId":"q1","optionId":"b"},{"questionId":"q2","optionId":"a"},{"questionId":"q3","optionId":"a"}]}' "$TOKEN" "p12-quiz-a-$RUN"

echo "=== instrument detail shows tokenized disclosure ==="
req GET "/api/v1/catalog/instruments/sample-hostile-fixture" "" "$TOKEN"
cp /tmp/askvest-resp.json /tmp/p12-instr.json
TOKEN_ID=$(python3 -c "
import json
d=json.load(open('/tmp/p12-instr.json'))['data']
toks=d.get('tokens',[])
buyable=[t for t in toks if (t.get('availability') or {}).get('buyable')]
print((buyable or toks)[0]['id'])")
echo ">>> tokenId: $TOKEN_ID"
python3 -c "
import json
d=json.load(open('/tmp/p12-instr.json'))['data']
print('>>> disclosure:', json.dumps(d.get('disclosure')))"

echo "=== fund USD via diagnostics ledger-post ==="
req POST "/api/v1/real/diagnostics/ledger-post" '{"kind":"credit","asset":"USD","amount":"200"}' "$TOKEN" "p12-ledger-$RUN"
req POST "/api/v1/account/pin" "{\"password\":\"$PASS\",\"pin\":\"$PIN\"}" "$TOKEN" "p12-pin-a-$RUN"

echo "=== buy WITHOUT issuer_terms consent is refused ==="
req POST "/api/v1/real/quotes" "{\"tokenId\":\"$TOKEN_ID\",\"side\":\"buy\",\"amount\":\"25\"}" "$TOKEN" "p12-q-noconsent-$RUN"
cp /tmp/askvest-resp.json /tmp/p12-q1.json
Q1=$(python3 -c "import json; print(json.load(open('/tmp/p12-q1.json'))['data']['id'])")
TH1=$(python3 -c "import json; print(json.load(open('/tmp/p12-q1.json'))['data']['termsHash'])")
req POST "/api/v1/auth/step-up" "{\"purpose\":\"authorize_order\",\"pin\":\"$PIN\",\"binding\":\"$TH1\"}" "$TOKEN"
G1=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['grantToken'])")
req POST "/api/v1/real/orders" "{\"quoteId\":\"$Q1\",\"stepUpToken\":\"$G1\"}" "$TOKEN" "p12-o-noconsent-$RUN"

echo "=== accept issuer_terms, then buy executes ==="
accept_docs "$TOKEN" yes
req POST "/api/v1/real/quotes" "{\"tokenId\":\"$TOKEN_ID\",\"side\":\"buy\",\"amount\":\"25\"}" "$TOKEN" "p12-q-buy-$RUN"
cp /tmp/askvest-resp.json /tmp/p12-q2.json
Q2=$(python3 -c "import json; print(json.load(open('/tmp/p12-q2.json'))['data']['id'])")
TH2=$(python3 -c "import json; print(json.load(open('/tmp/p12-q2.json'))['data']['termsHash'])")
TOT2=$(python3 -c "import json; print(json.load(open('/tmp/p12-q2.json'))['data']['total'])")
QTY2=$(python3 -c "import json; print(json.load(open('/tmp/p12-q2.json'))['data']['quantity'])")
echo ">>> quote total=$TOT2 quantity=$QTY2"
req POST "/api/v1/auth/step-up" "{\"purpose\":\"authorize_order\",\"pin\":\"$PIN\",\"binding\":\"$TH2\"}" "$TOKEN"
G2=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['grantToken'])")
req POST "/api/v1/real/orders" "{\"quoteId\":\"$Q2\",\"stepUpToken\":\"$G2\"}" "$TOKEN" "p12-o-buy-$RUN"
cp /tmp/askvest-resp.json /tmp/p12-o2.json
O2=$(python3 -c "import json; print(json.load(open('/tmp/p12-o2.json'))['data']['id'])")
echo ">>> order id: $O2"
echo ">>> replay same idempotency key"
req POST "/api/v1/real/orders" "{\"quoteId\":\"$Q2\",\"stepUpToken\":\"$G2\"}" "$TOKEN" "p12-o-buy-$RUN"
echo ">>> waiting for fill"
STATE=$(wait_order "$TOKEN" "$O2")
echo ">>> final state: $STATE"
req GET "/api/v1/real/orders/$O2" "" "$TOKEN"
req GET "/api/v1/real/balances" "" "$TOKEN"
cp /tmp/askvest-resp.json /tmp/p12-bal-after-buy.json

echo "=== sell the position back ==="
req POST "/api/v1/real/quotes" "{\"tokenId\":\"$TOKEN_ID\",\"side\":\"sell\",\"sellAll\":true}" "$TOKEN" "p12-q-sell-$RUN"
cp /tmp/askvest-resp.json /tmp/p12-q3.json
Q3=$(python3 -c "import json; print(json.load(open('/tmp/p12-q3.json'))['data']['id'])")
TH3=$(python3 -c "import json; print(json.load(open('/tmp/p12-q3.json'))['data']['termsHash'])")
req POST "/api/v1/auth/step-up" "{\"purpose\":\"authorize_order\",\"pin\":\"$PIN\",\"binding\":\"$TH3\"}" "$TOKEN"
G3=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['grantToken'])")
req POST "/api/v1/real/orders" "{\"quoteId\":\"$Q3\",\"stepUpToken\":\"$G3\"}" "$TOKEN" "p12-o-sell-$RUN"
cp /tmp/askvest-resp.json /tmp/p12-o3.json
O3=$(python3 -c "import json; print(json.load(open('/tmp/p12-o3.json'))['data']['id'])")
echo ">>> sell order id: $O3"
STATE3=$(wait_order "$TOKEN" "$O3")
echo ">>> final state: $STATE3"
req GET "/api/v1/real/balances" "" "$TOKEN"

echo "=== kill switch: engage globally via operator contract (DB row) ==="
echo ">>> inserting trading.trading_switches row"
$PSQL -c "INSERT INTO trading.trading_switches (id, instrument_id, reason, engaged_at, created_at, updated_at) VALUES (gen_random_uuid(), NULL, 'smoke-incident-drill', now(), now(), now())" || true
req POST "/api/v1/real/quotes" "{\"tokenId\":\"$TOKEN_ID\",\"side\":\"buy\",\"amount\":\"10\"}" "$TOKEN" "p12-q-killed-$RUN"
echo ">>> reads still work while switched"
req GET "/api/v1/real/balances" "" "$TOKEN"
req GET "/api/v1/real/orders/$O2" "" "$TOKEN"
echo ">>> release the switch"
$PSQL -c "UPDATE trading.trading_switches SET released_at = now(), updated_at = now() WHERE instrument_id IS NULL AND released_at IS NULL" || true
req POST "/api/v1/real/quotes" "{\"tokenId\":\"$TOKEN_ID\",\"side\":\"buy\",\"amount\":\"10\"}" "$TOKEN" "p12-q-after-kill-$RUN"

echo "=== per-instrument kill switch ==="
INSTR_ID=$(python3 -c "import json; print(json.load(open('/tmp/p12-instr.json'))['data']['instrument']['id'])")
echo ">>> instrument id: $INSTR_ID"
$PSQL -c "INSERT INTO trading.trading_switches (id, instrument_id, reason, engaged_at, created_at, updated_at) VALUES (gen_random_uuid(), '$INSTR_ID', 'smoke-instrument-pause', now(), now(), now())" || true
req POST "/api/v1/real/quotes" "{\"tokenId\":\"$TOKEN_ID\",\"side\":\"buy\",\"amount\":\"10\"}" "$TOKEN" "p12-q-ikinstr-$RUN"
$PSQL -c "UPDATE trading.trading_switches SET released_at = now(), updated_at = now() WHERE instrument_id = '$INSTR_ID' AND released_at IS NULL" || true

echo "=== reconciliation: wait for job cycle, check findings ==="
sleep 70
echo ">>> trading.reconciliation_findings rows:"
$PSQL -c "SELECT kind, asset_code, gateway_amount, local_amount, delta, created_at FROM trading.reconciliation_findings ORDER BY created_at DESC LIMIT 10" || true
echo ">>> trading.trading_switches audit rows:"
$PSQL -c "SELECT instrument_id, reason, engaged_at, released_at FROM trading.trading_switches ORDER BY engaged_at" || true

echo "=== user B: unverified user blocked from real trading ==="
TOKEN2=$(signup_user "trading-unverified-$RUN@smoke.test" "b")
req POST "/api/v1/real/quotes" "{\"tokenId\":\"$TOKEN_ID\",\"side\":\"buy\",\"amount\":\"10\"}" "$TOKEN2" "p12-q-unverified-$RUN"

echo "=== done ==="
