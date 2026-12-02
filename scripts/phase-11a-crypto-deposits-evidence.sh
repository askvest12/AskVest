#!/usr/bin/env bash
# Raw HTTP evidence for Phase 11A crypto deposit flow adaptation.
# Usage: bash scripts/phase-11a-crypto-deposits-evidence.sh > docs/verification/addon-phase-11a-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke11A"
PIN="246802"
RUN="$(date +%s)"
EMAIL_A="crypto-a-$RUN@smoke.test"
EMAIL_B="crypto-b-$RUN@smoke.test"
J='-H Content-Type:application/json'
KYC_SECRET="${ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET:?set ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET}"
PG_USER="${ASKVEST_PG_USER:-askvest_admin}"
PG_DB="${ASKVEST_PG_DB:-askvest}"
PSQL="docker exec askvest-smoke-postgres-1 psql -U $PG_USER -d $PG_DB -tA"

req() {
  local m="$1" p="$2" body="${3:-}" tok="${4:-}" key="${5:-}"
  local args=(-s -o /tmp/askvest-resp.json -w '%{http_code}' -X "$m" "$BASE$p" $J)
  [ -n "$body" ] && args+=(-d "$body")
  [ -n "$tok" ] && args+=(-H "Authorization: Bearer $tok")
  [ -n "$key" ] && args+=(-H "Idempotency-Key: $key")
  local code; code=$(curl "${args[@]}")
  echo ">>> $m $p${key:+  Idempotency-Key: $key}"
  [ -n "$body" ] && echo ">>> body: $body"
  echo "<<< $code"
  head -c 2200 /tmp/askvest-resp.json; echo; echo
}

hmac() { printf '%s.%s' "$1" "$2" | openssl dgst -sha256 -hmac "$3" | awk '{print $NF}'; }

kyc_webhook() {
  local body="$1" ts; ts=$(date +%s)
  curl -s -o /tmp/askvest-resp.json -w '%{http_code}' -X POST "$BASE/api/v1/webhooks/kyc/fake" \
    $J -H "X-Webhook-Timestamp: $ts" -H "X-Webhook-Signature: $(hmac "$ts" "$body" "$KYC_SECRET")" -d "$body"
}

jget() { python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))$1)"; }

mail_code() {
  local email="$1"
  sleep 3
  local mid
  mid=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='$email' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
  curl -s "$MAILPIT/api/v1/message/$mid" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))"
}

signup_user() {
  local email="$1" prefix="$2"
  req POST /api/v1/auth/sign-up "{\"email\":\"$email\",\"password\":\"$PASS\"}" "" "p11a-signup-$prefix-$RUN" >/dev/null
  local vcode; vcode=$(mail_code "$email")
  req POST /api/v1/auth/verify-email "{\"email\":\"$email\",\"code\":\"$vcode\"}" "" "p11a-verify-$prefix-$RUN" >/dev/null
  curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p11a-login-$prefix-$RUN" -d "{\"email\":\"$email\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-$prefix\",\"platform\":\"android\",\"deviceName\":\"Crypto\",\"appVersion\":\"1.0.0\"}}" \
    | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])"
}

accept_docs() {
  local token="$1"
  req GET /api/v1/compliance/documents "" "$token"
  local docs
  docs=$(python3 -c "
import json
docs=json.load(open('/tmp/askvest-resp.json'))['data']['documents']
items=[{'type':d['type'],'version':d['version'],'sha256':d['sha256']} for d in docs if not d['accepted']]
print(json.dumps({'documents':items}))")
  req POST /api/v1/compliance/consents "$docs" "$token" "p11a-consents-$RUN-$RANDOM" >/dev/null
}

kyc_approve() {
  req POST "/api/v1/compliance/kyc/start" '{}' "$1" >/dev/null
  local ref
  ref=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['providerReference'])")
  local body="{\"eventId\":\"evt-p11a-$RUN-$RANDOM\",\"providerReference\":\"$ref\",\"outcome\":\"approved\",\"verifiedCountry\":\"NG\",\"fullName\":\"Crypto Smoke\",\"dateOfBirth\":\"1990-04-12\"}"
  echo ">>> POST /api/v1/webhooks/kyc/fake (signed approve)"
  echo "<<< $(kyc_webhook "$body")"; head -c 200 /tmp/askvest-resp.json; echo; echo
}

real_ready() { # token
  accept_docs "$1"
  req PUT /api/v1/compliance/country '{"country":"NG"}' "$1" "p11a-country-$RUN-$RANDOM"
  req POST "/api/v1/learning/lessons/what-you-own/quiz-attempts" '{"answers":[{"questionId":"q1","optionId":"b"},{"questionId":"q2","optionId":"a"},{"questionId":"q3","optionId":"a"}]}' "$1" "p11a-quiz-$RUN-$RANDOM"
  req POST "/api/v1/account/pin" "{\"password\":\"$PASS\",\"pin\":\"$PIN\"}" "$1" "p11a-pin-$RUN-$RANDOM"
  kyc_approve "$1"
}

balance() { # token asset property
  req GET /api/v1/real/balances "" "$1" >/dev/null
  python3 -c "
import json
for b in json.load(open('/tmp/askvest-resp.json'))['data']:
    if b['asset']=='$2': print(b['$3']); break
else: print('0')"
}

inject() { # chain contract qty sender finality [conf] [reqconf] key
  req POST /api/v1/diagnostics/wallets-deposit \
    "{\"chainId\":\"$1\",\"destinationAddress\":\"$2\",\"tokenContractAddress\":\"$3\",\"quantity\":\"$4\",\"senderAddress\":\"$5\",\"finality\":\"$6\"${7:+,\"confirmations\":$7}${8:+,\"requiredConfirmations\":$8}}" \
    "$TOK_A" "p11a-inj-$9-$RUN"
}

wait_deposit() { # token status asset timeout_s -> prints deposit json on match
  local token="$1" want="$2" asset="$3" tries="${4:-30}"
  for i in $(seq 1 "$tries"); do
    req GET "/api/v1/real/deposits?limit=20" "" "$token" >/dev/null
    python3 - "$want" "$asset" <<'EOF' && return 0
import json,sys
want,asset=sys.argv[1],sys.argv[2]
for d in json.load(open('/tmp/askvest-resp.json'))['data']:
    if asset and d.get('assetSymbol') != asset:
        continue
    state = d.get('state') or ''
    mapped = {'pending':'confirming','credited':'credited','quarantined':'held','ignored':'rejected'}.get(state, state)
    if mapped == want or d.get('status') == want:
        print(json.dumps(d)); sys.exit(0)
sys.exit(1)
EOF
    sleep 2
  done
  return 1
}

req GET /health/live

echo "=== anonymous access is refused ==="
req GET /api/v1/deposits/methods
req GET /api/v1/deposits/crypto/assets
req GET "/api/v1/real/deposits/crypto/address?asset=XLM&network=stellar:testnet"

echo "=== user B signs up but is not real-eligible yet ==="
TOK_B=$(signup_user "$EMAIL_B" "b"); echo ">>> B login ok"
req GET /api/v1/deposits/methods "" "$TOK_B"
req GET "/api/v1/real/deposits/crypto/address?asset=XLM&network=stellar:testnet" "" "$TOK_B"

echo "=== user A signs up and becomes real-eligible ==="
TOK_A=$(signup_user "$EMAIL_A" "a"); echo ">>> A login ok"
real_ready "$TOK_A"; echo "--- A ready"

echo "=== deposit methods for eligible user ==="
req GET /api/v1/deposits/methods "" "$TOK_A"

echo "=== crypto asset catalog ==="
req GET /api/v1/deposits/crypto/assets "" "$TOK_A"

echo "=== deposit addresses per pair (XLM, BNB, SOL, USDT) ==="
req GET "/api/v1/real/deposits/crypto/address?asset=XLM&network=stellar:testnet" "" "$TOK_A"
cp /tmp/askvest-resp.json /tmp/p11a-xlm-addr.json
XLM_ADDR=$(python3 -c "import json; print(json.load(open('/tmp/p11a-xlm-addr.json'))['data']['address'])")
echo ">>> XLM address: $XLM_ADDR"
req GET "/api/v1/real/deposits/crypto/address?asset=BNB&network=eip155:97" "" "$TOK_A"
BNB_ADDR=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['address'])")
req GET "/api/v1/real/deposits/crypto/address?asset=SOL&network=solana:devnet" "" "$TOK_A"
SOL_ADDR=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['address'])")
req GET "/api/v1/real/deposits/crypto/address?asset=USDT&network=eip155:11155111" "" "$TOK_A"
USDT_ADDR=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['address'])")

echo "=== negative pair lookups ==="
req GET "/api/v1/real/deposits/crypto/address?asset=XLM&network=stellar:pubnet" "" "$TOK_A"
req GET "/api/v1/real/deposits/crypto/address?asset=NOPE&network=stellar:testnet" "" "$TOK_A"
req GET "/api/v1/real/deposits/crypto/address?asset=XLM&network=eip155:97" "" "$TOK_A"

echo "=== happy path: 10 XLM on stellar:testnet -> USD credit ==="
echo ">>> USD available before: $(balance "$TOK_A" USD available)"
inject "stellar:testnet" "$XLM_ADDR" "native" "10" "G SenderTest111111111111111111111111111111111111111" "pending" "" "" "xlm10"
DEP_XLM=$(wait_deposit "$TOK_A" "credited" "XLM" 30) && echo ">>> credited deposit: $DEP_XLM" || echo ">>> TIMEOUT waiting for XLM credit"
req GET /api/v1/real/deposits "" "$TOK_A"
echo ">>> USD available after: $(balance "$TOK_A" USD available)"

echo "=== below minimum: 0.5 XLM (< 1 min) -> held ==="
inject "stellar:testnet" "$XLM_ADDR" "native" "0.5" "G SenderTest111111111111111111111111111111111111111" "final" "" "" "xlm-min"
DEP_MIN=$(wait_deposit "$TOK_A" "held" "XLM" 30) && echo ">>> held deposit: $DEP_MIN" || echo ">>> held deposit not seen"
req GET /api/v1/real/deposits "" "$TOK_A"

echo "=== off-peg stablecoin: USDT rate overridden to 0.50 -> held ==="
req POST /api/v1/diagnostics/wallets-crypto-rate '{"symbol":"USDT","rate":"0.50"}' "$TOK_A" "p11a-rate-$RUN"
inject "eip155:11155111" "$USDT_ADDR" "0xdac17f958d2ee523a2206206994597c13d831ec7" "10" "0xSenderTest1111111111111111111111111111111111" "final" "" "" "usdt-offpeg"
DEP_OFF=$(wait_deposit "$TOK_A" "held" "USDT" 30) && echo ">>> held deposit: $DEP_OFF" || echo ">>> off-peg deposit not seen"
req POST /api/v1/diagnostics/wallets-crypto-rate '{"symbol":"USDT","rate":null}' "$TOK_A" "p11a-rate-clear-$RUN"

echo "=== reversed deposit -> rejected, never credited ==="
inject "eip155:97" "$BNB_ADDR" "native" "0.01" "0xSenderTest2222222222222222222222222222222222" "reversed" "" "" "bnb-rev"
sleep 4
req GET /api/v1/real/deposits "" "$TOK_A"

echo "=== SOL deposit on solana:devnet (third chain family) -> credited ==="
echo ">>> USD available before: $(balance "$TOK_A" USD available)"
inject "solana:devnet" "$SOL_ADDR" "native" "0.1" "So11111111111111111111111111111111111111112" "pending" "" "" "sol01"
DEP_SOL=$(wait_deposit "$TOK_A" "credited" "SOL" 40) && echo ">>> credited deposit: $DEP_SOL" || echo ">>> TIMEOUT waiting for SOL credit"
echo ">>> USD available after: $(balance "$TOK_A" USD available)"

echo ">>> making B real-eligible so the ownership check answers 404, not 403"
real_ready "$TOK_B" >/dev/null 2>&1
echo "=== activity feed shows crypto deposits ==="
req GET "/api/v1/real/activity?type=deposit&limit=10" "" "$TOK_A"
cp /tmp/askvest-resp.json /tmp/p11a-feed.json
FEED_ID=$(python3 -c "
import json
items=json.load(open('/tmp/p11a-feed.json'))['data']['items']
w=[i for i in items if str(i.get('id','')).startswith('crypto_deposit:')]
print(w[0]['id'] if w else '')")
echo ">>> wallet feed id: $FEED_ID"
[ -n "$FEED_ID" ] && req GET "/api/v1/real/activity/$FEED_ID" "" "$TOK_A"
echo ">>> same detail as unrelated user B (expect 404)"
[ -n "$FEED_ID" ] && req GET "/api/v1/real/activity/$FEED_ID" "" "$TOK_B"

echo "=== notifications for A ==="
req GET "/api/v1/notifications?unread=true" "" "$TOK_A"

echo "=== DB state ==="
$PSQL -c "SELECT method, asset_symbol, asset_contract, quantity, usd_amount, rate, rate_source, confirmations, required_confirmations, state, detail_code FROM wallets.deposits ORDER BY detected_at;"
$PSQL -c "SELECT type, category, left(dedupe_key, 40) AS dedupe_prefix FROM notifications.notifications WHERE user_id = (SELECT id FROM identity.users WHERE normalized_email = '${EMAIL_A,,}') AND category='funding' ORDER BY created_at;"
$PSQL -c "SELECT reason_code, count(*) FROM ledger.journals WHERE reason_code='deposit' GROUP BY reason_code;"
