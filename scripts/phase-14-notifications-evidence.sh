#!/usr/bin/env bash
# Raw HTTP evidence for Phase 14 notifications and support.
# Usage: bash scripts/phase-14-notifications-evidence.sh > docs/verification/addon-phase-14-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke14"
PIN="246801"
RUN="$(date +%s)"
EMAIL="notify-$RUN@smoke.test"
J='-H Content-Type:application/json'
KYC_SECRET="${ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET:?set ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET}"
FUND_SECRET="${ASKVEST_FUNDING_WEBHOOK_SECRET:?set ASKVEST_FUNDING_WEBHOOK_SECRET}"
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

fund_webhook() {
  local body="$1" ts; ts=$(date +%s)
  curl -s -o /tmp/askvest-resp.json -w '%{http_code}' -X POST "$BASE/api/v1/webhooks/funding/fake" \
    $J -H "X-Webhook-Timestamp: $ts" -H "X-Webhook-Signature: $(hmac "$ts" "$body" "$FUND_SECRET")" -d "$body"
}

jget() { python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))$1)"; }

signup_user() {
  local email="$1" prefix="$2"
  req POST /api/v1/auth/sign-up "{\"email\":\"$email\",\"password\":\"$PASS\"}" "" "p14-signup-$prefix-$RUN" >/dev/null
  sleep 3
  local code vcode
  code=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='$email' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
  vcode=$(curl -s "$MAILPIT/api/v1/message/$code" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))")
  req POST /api/v1/auth/verify-email "{\"email\":\"$email\",\"code\":\"$vcode\"}" "" "p14-verify-$prefix-$RUN" >/dev/null
  curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p14-login-$prefix-$RUN" -d "{\"email\":\"$email\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-$prefix\",\"platform\":\"android\",\"deviceName\":\"Notify\",\"appVersion\":\"1.0.0\"}}" \
    | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])"
}

kyc_approve() {
  req POST "/api/v1/compliance/kyc/start" '{}' "$1" >/dev/null
  local ref
  ref=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['providerReference'])")
  local body="{\"eventId\":\"evt-p14-$RUN-$RANDOM\",\"providerReference\":\"$ref\",\"outcome\":\"approved\",\"verifiedCountry\":\"NG\",\"fullName\":\"Notify Smoke\",\"dateOfBirth\":\"1991-05-20\"}"
  echo ">>> POST /api/v1/webhooks/kyc/fake (signed approve)"
  echo "<<< $(kyc_webhook "$body")"; head -c 400 /tmp/askvest-resp.json; echo; echo
}

accept_docs() {
  local token="$1"
  req GET /api/v1/compliance/documents "" "$token" >/dev/null
  local docs
  docs=$(python3 -c "
import json
docs=json.load(open('/tmp/askvest-resp.json'))['data']['documents']
items=[{'type':d['type'],'version':d['version'],'sha256':d['sha256']} for d in docs if not d['accepted']]
print(json.dumps({'documents':items}))")
  req POST /api/v1/compliance/consents "$docs" "$token" "p14-consents-$RUN-$RANDOM"
}

notifications() { # token [query]
  req GET "/api/v1/notifications${2:-}" "" "$1"
}
unread() { req GET "/api/v1/notifications/unread-count" "" "$1"; }

req GET /health/live

echo "=== user A: signup, verify, login ==="
TOKEN=$(signup_user "$EMAIL" "a")
echo ">>> login ok"

echo "=== notifications empty before any event ==="
notifications "$TOKEN"
unread "$TOKEN"

echo "=== consents, country, quiz, pin ==="
accept_docs "$TOKEN"
req PUT /api/v1/compliance/country '{"country":"NG"}' "$TOKEN" "p14-country-$RUN"

echo "=== KYC approved via signed webhook -> security notification ==="
kyc_approve "$TOKEN"
sleep 1
notifications "$TOKEN"
unread "$TOKEN"

req POST "/api/v1/learning/lessons/what-you-own/quiz-attempts" '{"answers":[{"questionId":"q1","optionId":"b"},{"questionId":"q2","optionId":"a"},{"questionId":"q3","optionId":"a"}]}' "$TOKEN" "p14-quiz-$RUN"
req POST "/api/v1/account/pin" "{\"password\":\"$PASS\",\"pin\":\"$PIN\"}" "$TOKEN" "p14-pin-$RUN"

echo "=== funding account + signed deposit webhook -> deposit_credited ==="
req POST "/api/v1/real/funding/accounts" '{"currency":"ZAR"}' "$TOKEN" "p14-facc-$RUN"
cp /tmp/askvest-resp.json /tmp/p14-account.json
REF_ACC=$(python3 -c "import json; print(json.load(open('/tmp/p14-account.json'))['data']['instruction']['reference'])")
echo ">>> account reference: $REF_ACC"
DEP_EVT="evt-p14-dep-$RUN"
DEP_BODY="{\"eventId\":\"$DEP_EVT\",\"kind\":\"deposit\",\"deposit\":{\"providerDepositId\":\"dep-$RUN\",\"accountReference\":\"$REF_ACC\",\"currency\":\"ZAR\",\"amount\":\"500\",\"providerFee\":\"0\",\"payerVerified\":true,\"state\":\"completed\",\"observedAt\":\"$(date -u +%Y-%m-%dT%H:%M:%SZ)\"}}"
echo ">>> POST /api/v1/webhooks/funding/fake (signed deposit 500 ZAR)"
echo "<<< $(fund_webhook "$DEP_BODY")"; head -c 400 /tmp/askvest-resp.json; echo; echo
echo ">>> replay same event (dedupe: still one deposit, one notification)"
echo "<<< $(fund_webhook "$DEP_BODY")"; head -c 400 /tmp/askvest-resp.json; echo; echo
sleep 2
notifications "$TOKEN"
unread "$TOKEN"

echo "=== fund USD via diagnostics ledger-post, then real buy -> order_executed ==="
req POST "/api/v1/real/diagnostics/ledger-post" '{"kind":"credit","asset":"USD","amount":"200"}' "$TOKEN" "p14-ledger-$RUN"
req GET "/api/v1/catalog/instruments/sample-hostile-fixture" "" "$TOKEN" >/dev/null
TOKEN_ID=$(python3 -c "
import json
d=json.load(open('/tmp/askvest-resp.json'))['data']
toks=d.get('tokens',[])
buyable=[t for t in toks if (t.get('availability') or {}).get('buyable')]
print((buyable or toks)[0]['id'])")
req POST "/api/v1/real/quotes" "{\"tokenId\":\"$TOKEN_ID\",\"side\":\"buy\",\"amount\":\"25\"}" "$TOKEN" "p14-q-$RUN"
cp /tmp/askvest-resp.json /tmp/p14-q.json
QID=$(python3 -c "import json; print(json.load(open('/tmp/p14-q.json'))['data']['id'])")
TH=$(python3 -c "import json; print(json.load(open('/tmp/p14-q.json'))['data']['termsHash'])")
req POST "/api/v1/auth/step-up" "{\"purpose\":\"authorize_order\",\"pin\":\"$PIN\",\"binding\":\"$TH\"}" "$TOKEN"
GRANT=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['grantToken'])")
req POST "/api/v1/real/orders" "{\"quoteId\":\"$QID\",\"stepUpToken\":\"$GRANT\"}" "$TOKEN" "p14-order-$RUN"
cp /tmp/askvest-resp.json /tmp/p14-o.json
OID=$(python3 -c "import json; print(json.load(open('/tmp/p14-o.json'))['data']['id'])")
echo ">>> order id: $OID; waiting for fill"
for i in $(seq 1 40); do
  req GET "/api/v1/real/orders/$OID" "" "$TOKEN" >/dev/null
  STATE=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['state'])" 2>/dev/null || echo '?')
  case "$STATE" in executed|failed|cancelled|needs_reconciliation) break;; esac
  sleep 2
done
echo ">>> final order state: $STATE"
sleep 1
notifications "$TOKEN"
unread "$TOKEN"

echo "=== withdrawal -> withdrawal_completed notification ==="
USER_ID=$($PSQL -c "SELECT id FROM identity.users WHERE normalized_email='${EMAIL,,}' LIMIT 1")
DETAILS_JOINED="Notify Smoke|9988776655|Smoke Bank"
BREF=$(printf 'fake|%s|ZAR|%s' "$USER_ID" "$DETAILS_JOINED" | openssl dgst -sha256 | awk '{print $NF}' | cut -c1-24)
BREF="fpb-$BREF"
req POST "/api/v1/auth/step-up" "{\"purpose\":\"change_withdrawal_address\",\"pin\":\"$PIN\",\"binding\":\"ZAR:$BREF\"}" "$TOKEN"
WGRANT=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['grantToken'])")
req POST "/api/v1/real/funding/beneficiaries" "{\"currency\":\"ZAR\",\"details\":{\"accountName\":\"Notify Smoke\",\"accountNumber\":\"9988776655\",\"bankName\":\"Smoke Bank\"},\"stepUpToken\":\"$WGRANT\"}" "$TOKEN" "p14-ben-$RUN"
cp /tmp/askvest-resp.json /tmp/p14-ben.json
BEN_ID=$(python3 -c "import json; print(json.load(open('/tmp/p14-ben.json'))['data']['id'])")
echo ">>> beneficiary id: $BEN_ID (cooling off ~7s)"
sleep 9
for i in 1 2 3 4 5 6; do
  req POST "/api/v1/real/funding/withdrawals/previews" "{\"currency\":\"ZAR\",\"receiveAmount\":\"50\",\"beneficiaryId\":\"$BEN_ID\"}" "$TOKEN" "p14-wprev-$RUN-$i" >/dev/null
  PREV_STATE=$(python3 -c "import json; d=json.load(open('/tmp/askvest-resp.json')); print(d.get('success'))" 2>/dev/null || echo false)
  [ "$PREV_STATE" = "True" ] && break
  sleep 2
done
cp /tmp/askvest-resp.json /tmp/p14-preview.json
PREV_ID=$(python3 -c "import json; print(json.load(open('/tmp/p14-preview.json'))['data']['id'])")
TERMS=$(python3 -c "import json; print(json.load(open('/tmp/p14-preview.json'))['data']['termsHash'])")
echo ">>> preview id: $PREV_ID"
req POST "/api/v1/auth/step-up" "{\"purpose\":\"authorize_withdrawal\",\"pin\":\"$PIN\",\"binding\":\"$TERMS\"}" "$TOKEN"
AWGRANT=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['grantToken'])")
req POST "/api/v1/real/funding/withdrawals" "{\"previewId\":\"$PREV_ID\",\"stepUpToken\":\"$AWGRANT\"}" "$TOKEN" "p14-wplace-$RUN"
cp /tmp/askvest-resp.json /tmp/p14-w.json
WID=$(python3 -c "import json; print(json.load(open('/tmp/p14-w.json'))['data']['id'])")
echo ">>> withdrawal id: $WID; polling to terminal state"
for i in $(seq 1 40); do
  req GET "/api/v1/real/funding/withdrawals/$WID" "" "$TOKEN" >/dev/null
  WSTATE=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['state'])" 2>/dev/null || echo '?')
  case "$WSTATE" in completed|failed|cancelled) break;; esac
  sleep 3
done
echo ">>> final withdrawal state: $WSTATE"
sleep 1
notifications "$TOKEN"
unread "$TOKEN"

echo "=== preferences: security cannot be disabled; funding can ==="
req PUT "/api/v1/notifications/preferences" '{"preferences":[{"category":"security","enabled":false}]}' "$TOKEN" "p14-pref-sec-$RUN"
req PUT "/api/v1/notifications/preferences" '{"preferences":[{"category":"funding","enabled":false}]}' "$TOKEN" "p14-pref-fund-$RUN"
req GET "/api/v1/notifications/preferences" "" "$TOKEN"
echo ">>> in-app records unaffected by preference (push is not configured)"
notifications "$TOKEN" "?unread=true"
req PUT "/api/v1/notifications/preferences" '{"preferences":[{"category":"funding","enabled":true}]}' "$TOKEN" "p14-pref-fund2-$RUN"

echo "=== mark one read, then mark all ==="
notifications "$TOKEN" "?limit=5" >/dev/null
NID=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['items'][0]['id'])")
req POST "/api/v1/notifications/$NID/read" "" "$TOKEN"
unread "$TOKEN"
req POST "/api/v1/notifications/read-all" "" "$TOKEN"
unread "$TOKEN"

echo "=== support tickets: create, list, get, isolate, rate limit ==="
req POST "/api/v1/support/tickets" '{"category":"funding","message":"Where is my deposit?"}' "$TOKEN" "p14-t1-$RUN"
cp /tmp/askvest-resp.json /tmp/p14-t1.json
TID=$(python3 -c "import json; print(json.load(open('/tmp/p14-t1.json'))['data']['id'])")
req POST "/api/v1/support/tickets" '{"category":"account","message":"How do I change my PIN?"}' "$TOKEN" "p14-t2-$RUN"
req GET "/api/v1/support/tickets" "" "$TOKEN"
req GET "/api/v1/support/tickets/$TID" "" "$TOKEN"
req POST "/api/v1/support/tickets" '{"category":"bogus","message":"hi"}' "$TOKEN" "p14-tbad-$RUN"
echo ">>> rate limit burst (strict policy)"
for i in $(seq 1 35); do
  code=$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/api/v1/support/tickets" $J \
    -H "Authorization: Bearer $TOKEN" -H "Idempotency-Key: p14-rl-$RUN-$i" \
    -d '{"category":"other","message":"rate limit probe"}')
  echo "burst $i -> $code"
done

echo "=== notification rows in DB (dedupe keys prove one-per-event) ==="
$PSQL -c "SELECT type, category, book, reference_type, dedupe_key, read_at IS NOT NULL AS read FROM notifications.notifications WHERE user_id='$USER_ID' ORDER BY created_at;"
$PSQL -c "SELECT count(*) AS duplicate_keys FROM (SELECT dedupe_key FROM notifications.notifications WHERE user_id='$USER_ID' GROUP BY dedupe_key HAVING count(*)>1) d;"
$PSQL -c "SELECT category, message, status FROM notifications.support_tickets WHERE user_id='$USER_ID' ORDER BY created_at;"
