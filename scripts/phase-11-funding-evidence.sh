#!/usr/bin/env bash
# Raw HTTP evidence for Phase 11 deposits and withdrawals.
# Usage: bash scripts/phase-11-funding-evidence.sh > docs/verification/addon-phase-11-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke11"
PIN="135790"
RUN="$(date +%s)"
EMAIL="funding-$RUN@smoke.test"
J='-H Content-Type:application/json'
KYC_SECRET="${ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET:?set ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET}"
FUND_SECRET="${ASKVEST_FUNDING_WEBHOOK_SECRET:?set ASKVEST_FUNDING_WEBHOOK_SECRET}"
PG_USER="${ASKVEST_PG_USER:-askvest_admin}"
PG_DB="${ASKVEST_PG_DB:-askvest}"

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

fund_webhook() { # body [secret] [timestamp]
  local body="$1" secret="${2:-$FUND_SECRET}" ts="${3:-$(date +%s)}"
  curl -s -o /tmp/askvest-resp.json -w '%{http_code}' -X POST "$BASE/api/v1/webhooks/funding/fake" \
    $J -H "X-Webhook-Timestamp: $ts" -H "X-Webhook-Signature: $(hmac "$ts" "$body" "$secret")" -d "$body"
}

jget() { python3 -c "import json,sys; d=json.load(open('/tmp/askvest-resp.json')); print($1)"; }

req GET /health/live

echo "=== signup + verify + login ==="
req POST /api/v1/auth/sign-up "{\"email\":\"$EMAIL\",\"password\":\"$PASS\"}" "" "p11-signup-$RUN"
sleep 2
CODE=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='$EMAIL' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
VCODE=$(curl -s "$MAILPIT/api/v1/message/$CODE" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))")
req POST /api/v1/auth/verify-email "{\"email\":\"$EMAIL\",\"code\":\"$VCODE\"}" "" "p11-verify-$RUN"
LOGIN=$(curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p11-login-$RUN" -d "{\"email\":\"$EMAIL\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-funding-1\",\"platform\":\"android\",\"deviceName\":\"Funding\",\"appVersion\":\"1.0.0\"}}")
TOKEN=$(echo "$LOGIN" | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])")
echo ">>> login ok"

echo "=== funding gated before real eligibility ==="
req GET "/api/v1/real/funding/methods" "" "$TOKEN"

echo "=== consents + country + kyc approve ==="
req GET /api/v1/compliance/documents "" "$TOKEN"
DOCS=$(python3 -c "
import json
docs=json.load(open('/tmp/askvest-resp.json'))['data']['documents']
items=[{'type':d['type'],'version':d['version'],'sha256':d['sha256']} for d in docs if not d['accepted']]
print(json.dumps({'documents':items}))")
req POST /api/v1/compliance/consents "$DOCS" "$TOKEN" "p11-consents-$RUN"
req PUT /api/v1/compliance/country '{"country":"NG"}' "$TOKEN" "p11-country-$RUN"
req POST "/api/v1/compliance/kyc/start" '{}' "$TOKEN"
REF=$(jget "json.load(sys.stdin)['data']['providerReference']" 2>/dev/null || python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['providerReference'])")
BODY="{\"eventId\":\"evt-p11-$RUN\",\"providerReference\":\"$REF\",\"outcome\":\"approved\",\"verifiedCountry\":\"NG\",\"fullName\":\"Funding Smoke\",\"dateOfBirth\":\"1990-04-12\"}"
echo ">>> POST /api/v1/webhooks/kyc/fake (signed approve)"
echo "<<< $(kyc_webhook "$BODY")"; head -c 400 /tmp/askvest-resp.json; echo; echo

echo "=== required learning lesson (what-you-own) ==="
req POST "/api/v1/learning/lessons/what-you-own/quiz-attempts" '{"answers":[{"questionId":"q1","optionId":"b"},{"questionId":"q2","optionId":"a"},{"questionId":"q3","optionId":"a"}]}' "$TOKEN" "p11-quiz-$RUN"

echo "=== funding methods now open: limits and fees for the app ==="
req GET "/api/v1/real/funding/methods" "" "$TOKEN"

echo "=== practice mode has no funding routes ==="
req GET "/api/v1/practice/funding/methods" "" "$TOKEN"
req POST "/api/v1/practice/funding/deposit-intents" '{"currency":"ZAR","amount":"10"}' "$TOKEN" "p11-pdep-$RUN"

echo "=== funding account (idempotent replay) ==="
req POST "/api/v1/real/funding/accounts" '{"currency":"ZAR"}' "$TOKEN" "p11-facc-$RUN"
cp /tmp/askvest-resp.json /tmp/p11-account.json
REF_ACC=$(python3 -c "import json; print(json.load(open('/tmp/p11-account.json'))['data']['instruction']['reference'])")
echo ">>> account reference: $REF_ACC"
req POST "/api/v1/real/funding/accounts" '{"currency":"ZAR"}' "$TOKEN" "p11-facc-$RUN"

echo "=== deposit webhook negatives ==="
DEP_BODY_BADSIG="{\"eventId\":\"evt-p11-badsig-$RUN\",\"kind\":\"deposit\",\"deposit\":{\"providerDepositId\":\"dep-badsig-$RUN\",\"accountReference\":\"$REF_ACC\",\"currency\":\"ZAR\",\"amount\":\"10\",\"providerFee\":\"0\",\"payerVerified\":true,\"state\":\"completed\",\"observedAt\":\"$(date -u +%Y-%m-%dT%H:%M:%SZ)\"}}"
echo ">>> POST /api/v1/webhooks/funding/fake (bad signature)"
echo "<<< $(fund_webhook "$DEP_BODY_BADSIG" "wrong-secret")"; head -c 400 /tmp/askvest-resp.json; echo; echo
OLDTS=$(( $(date +%s) - 3600 ))
echo ">>> POST /api/v1/webhooks/funding/fake (stale timestamp)"
echo "<<< $(fund_webhook "$DEP_BODY_BADSIG" "$FUND_SECRET" "$OLDTS")"; head -c 400 /tmp/askvest-resp.json; echo; echo
echo ">>> POST /api/v1/webhooks/funding/unknown (unknown provider)"
curl -s -o /tmp/askvest-resp.json -w '<<< %{http_code}\n' -X POST "$BASE/api/v1/webhooks/funding/nope" $J \
  -H "X-Webhook-Timestamp: $(date +%s)" -H "X-Webhook-Signature: deadbeef" -d "$DEP_BODY_BADSIG"
head -c 400 /tmp/askvest-resp.json; echo; echo

echo "=== signed deposit webhook credits once; replay deduplicated ==="
DEP_EVT="evt-p11-dep-$RUN"
DEP_BODY="{\"eventId\":\"$DEP_EVT\",\"kind\":\"deposit\",\"deposit\":{\"providerDepositId\":\"dep-$RUN\",\"accountReference\":\"$REF_ACC\",\"currency\":\"ZAR\",\"amount\":\"500\",\"providerFee\":\"0\",\"payerVerified\":true,\"state\":\"completed\",\"observedAt\":\"$(date -u +%Y-%m-%dT%H:%M:%SZ)\"}}"
echo ">>> POST /api/v1/webhooks/funding/fake (signed deposit 500 ZAR)"
echo "<<< $(fund_webhook "$DEP_BODY")"; head -c 400 /tmp/askvest-resp.json; echo; echo
echo ">>> replay same event"
echo "<<< $(fund_webhook "$DEP_BODY")"; head -c 400 /tmp/askvest-resp.json; echo; echo
sleep 3
req GET "/api/v1/real/funding/deposits" "" "$TOKEN"
req GET "/api/v1/real/balances" "" "$TOKEN"

echo "=== unverified second user is refused on real funding ==="
req POST /api/v1/auth/sign-up "{\"email\":\"funding-unverified-$RUN@smoke.test\",\"password\":\"$PASS\"}" "" "p11-signup2-$RUN"
sleep 2
CODE2=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='funding-unverified-$RUN@smoke.test' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
VCODE2=$(curl -s "$MAILPIT/api/v1/message/$CODE2" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))")
req POST /api/v1/auth/verify-email "{\"email\":\"funding-unverified-$RUN@smoke.test\",\"code\":\"$VCODE2\"}" "" "p11-verify2-$RUN"
LOGIN2=$(curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p11-login2-$RUN" -d "{\"email\":\"funding-unverified-$RUN@smoke.test\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-funding-2\",\"platform\":\"android\",\"deviceName\":\"Funding2\",\"appVersion\":\"1.0.0\"}}")
TOKEN2=$(echo "$LOGIN2" | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])")
req GET "/api/v1/real/funding/methods" "" "$TOKEN2"
req POST "/api/v1/real/funding/deposit-intents" '{"currency":"ZAR","amount":"10"}' "$TOKEN2" "p11-unverdep-$RUN"

echo "=== withdrawal over available balance refused ==="
req POST "/api/v1/account/pin" "{\"password\":\"$PASS\",\"pin\":\"$PIN\"}" "$TOKEN" "p11-pin-$RUN"
# need a beneficiary first; add via step-up
USER_ID=$(docker exec askvest-smoke-postgres-1 psql -U "$PG_USER" -d "$PG_DB" -tA -c "SELECT id FROM identity.users WHERE normalized_email='${EMAIL,,}' LIMIT 1")
DETAILS_JOINED="Funding Smoke|9988776655|Smoke Bank"
BREF=$(printf 'fake|%s|ZAR|%s' "$USER_ID" "$DETAILS_JOINED" | openssl dgst -sha256 | awk '{print $NF}' | cut -c1-24)
BREF="fpb-$BREF"
echo ">>> beneficiary provider reference: $BREF"
req POST "/api/v1/auth/step-up" "{\"purpose\":\"change_withdrawal_address\",\"pin\":\"$PIN\",\"binding\":\"ZAR:$BREF\"}" "$TOKEN"
GRANT=$(jget "json.load(sys.stdin)['data']['grantToken']" 2>/dev/null || python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['grantToken'])")
req POST "/api/v1/real/funding/beneficiaries" "{\"currency\":\"ZAR\",\"details\":{\"accountName\":\"Funding Smoke\",\"accountNumber\":\"9988776655\",\"bankName\":\"Smoke Bank\"},\"stepUpToken\":\"$GRANT\"}" "$TOKEN" "p11-ben-$RUN"
cp /tmp/askvest-resp.json /tmp/p11-ben.json
BEN_ID=$(python3 -c "import json; print(json.load(open('/tmp/p11-ben.json'))['data']['id'])")
echo ">>> beneficiary id: $BEN_ID (state cooling_off, active after cooling period ~7s)"
sleep 9
req GET "/api/v1/real/funding/beneficiaries" "" "$TOKEN"

echo ">>> withdrawal preview 999999 ZAR (over balance)"
req POST "/api/v1/real/funding/withdrawals/previews" "{\"currency\":\"ZAR\",\"receiveAmount\":\"999999\",\"beneficiaryId\":\"$BEN_ID\"}" "$TOKEN" "p11-wprev-big-$RUN"

echo ">>> withdrawal preview 100 ZAR"
for i in 1 2 3 4 5 6; do
  req POST "/api/v1/real/funding/withdrawals/previews" "{\"currency\":\"ZAR\",\"receiveAmount\":\"100\",\"beneficiaryId\":\"$BEN_ID\"}" "$TOKEN" "p11-wprev-$RUN-$i"
  if python3 -c "import json,sys; exit(0 if json.load(open('/tmp/askvest-resp.json')).get('success') else 1)"; then break; fi
  sleep 3
done
cp /tmp/askvest-resp.json /tmp/p11-preview.json
PREV_ID=$(python3 -c "import json; print(json.load(open('/tmp/p11-preview.json'))['data']['id'])")
TERMS=$(python3 -c "import json; print(json.load(open('/tmp/p11-preview.json'))['data']['termsHash'])")
TOTAL=$(python3 -c "import json; print(json.load(open('/tmp/p11-preview.json'))['data']['totalDebited'])")
echo ">>> preview id: $PREV_ID totalDebited: $TOTAL"

req POST "/api/v1/auth/step-up" "{\"purpose\":\"authorize_withdrawal\",\"pin\":\"$PIN\",\"binding\":\"$TERMS\"}" "$TOKEN"
WGRANT=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['grantToken'])")
req POST "/api/v1/real/funding/withdrawals" "{\"previewId\":\"$PREV_ID\",\"stepUpToken\":\"$WGRANT\"}" "$TOKEN" "p11-wplace-$RUN"
cp /tmp/askvest-resp.json /tmp/p11-withdrawal.json
WID=$(python3 -c "import json; print(json.load(open('/tmp/p11-withdrawal.json'))['data']['id'])")
echo ">>> withdrawal id: $WID"

echo ">>> replay same idempotency key returns original, no second withdrawal"
req POST "/api/v1/real/funding/withdrawals" "{\"previewId\":\"$PREV_ID\",\"stepUpToken\":\"$WGRANT\"}" "$TOKEN" "p11-wplace-$RUN"

echo ">>> poll withdrawal to terminal state"
for i in $(seq 1 20); do
  req GET "/api/v1/real/funding/withdrawals/$WID" "" "$TOKEN"
  STATE=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['state'])" 2>/dev/null || echo '?')
  echo ">>> state: $STATE"
  case "$STATE" in completed|failed|cancelled) break;; esac
  sleep 3
done
req GET "/api/v1/real/balances" "" "$TOKEN"
req GET "/api/v1/real/funding/withdrawals" "" "$TOKEN"

echo "=== activity feed shows funding events ==="
req GET "/api/v1/real/activity?limit=10" "" "$TOKEN"

echo "=== done ==="
