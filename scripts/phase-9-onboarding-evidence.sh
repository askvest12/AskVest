#!/usr/bin/env bash
# Raw HTTP evidence for Phase 9 onboarding checklist and identity verification.
# Usage: bash scripts/phase-9-onboarding-evidence.sh > docs/verification/addon-phase-9-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke9"
RUN="$(date +%s)"
EMAIL="onboarding-$RUN@smoke.test"
J='-H Content-Type:application/json'
KYC_SECRET="${ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET:?set ASKVEST_COMPLIANCE_KYC_WEBHOOK_SECRET}"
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
  head -c 3000 /tmp/askvest-resp.json; echo; echo
}

kyc_webhook() { # body outcome-extra -> prints http code, saves response
  local body="$1"
  local ts; ts=$(date +%s)
  local sig; sig=$(printf '%s.%s' "$ts" "$body" | openssl dgst -sha256 -hmac "$KYC_SECRET" | awk '{print $NF}')
  curl -s -o /tmp/askvest-resp.json -w '%{http_code}' -X POST "$BASE/api/v1/webhooks/kyc/fake" \
    $J -H "X-Webhook-Timestamp: $ts" -H "X-Webhook-Signature: $sig" -d "$body"
}

req GET /health/live

echo "=== signup + verify + login ==="
req POST /api/v1/auth/sign-up "{\"email\":\"$EMAIL\",\"password\":\"$PASS\"}" "" "p9-signup-$RUN"
sleep 2
CODE=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='$EMAIL' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
VCODE=$(curl -s "$MAILPIT/api/v1/message/$CODE" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))")
req POST /api/v1/auth/verify-email "{\"email\":\"$EMAIL\",\"code\":\"$VCODE\"}" "" "p9-verify-$RUN"
LOGIN=$(curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p9-login-$RUN" -d "{\"email\":\"$EMAIL\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-onboarding-1\",\"platform\":\"android\",\"deviceName\":\"Onboarding\",\"appVersion\":\"1.0.0\"}}")
TOKEN=$(echo "$LOGIN" | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])")
echo ">>> login ok, token acquired"

echo "=== checklist for a brand-new user (expect 1 of 4) ==="
req GET "/api/v1/onboarding/checklist" "" "$TOKEN"

echo "=== kyc status before anything (not_started) ==="
req GET "/api/v1/compliance/kyc/status" "" "$TOKEN"

echo "=== kyc/start blocked before consents and country ==="
req POST "/api/v1/compliance/kyc/start" '{}' "$TOKEN"

echo "=== accept all documents + country ==="
req GET /api/v1/compliance/documents "" "$TOKEN"
DOCS=$(python3 -c "
import json
docs=json.load(open('/tmp/askvest-resp.json'))['data']['documents']
items=[{'type':d['type'],'version':d['version'],'sha256':d['sha256']} for d in docs if not d['accepted']]
print(json.dumps({'documents':items}))")
req POST /api/v1/compliance/consents "$DOCS" "$TOKEN" "p9-consents-$RUN"
req PUT /api/v1/compliance/country '{"country":"NG"}' "$TOKEN" "p9-country-$RUN"

echo "=== checklist still 1 of 4 (verify pending) ==="
req GET "/api/v1/onboarding/checklist" "" "$TOKEN"

echo "=== kyc/start -> session url + in_review ==="
req POST "/api/v1/compliance/kyc/start" '{}' "$TOKEN"
REF=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['providerReference'])")
echo ">>> providerReference: $REF"
req GET "/api/v1/compliance/kyc/status" "" "$TOKEN"

echo "=== webhook abuse: bad signature 401, stale timestamp 400 ==="
BODY_BADSIG="{\"eventId\":\"evt-badsig-$RUN\",\"providerReference\":\"$REF\",\"outcome\":\"approved\",\"verifiedCountry\":\"NG\",\"fullName\":\"Smoke User\",\"dateOfBirth\":\"1990-01-01\"}"
TS=$(date +%s)
echo ">>> POST /api/v1/webhooks/kyc/fake (bad signature)"
curl -s -o /tmp/askvest-resp.json -w '<<< %{http_code}\n' -X POST "$BASE/api/v1/webhooks/kyc/fake" $J \
  -H "X-Webhook-Timestamp: $TS" -H "X-Webhook-Signature: $(printf '%s.%s' "$TS" "$BODY_BADSIG" | openssl dgst -sha256 -hmac 'wrong-secret' | awk '{print $NF}')" -d "$BODY_BADSIG"
head -c 600 /tmp/askvest-resp.json; echo; echo
OLDTS=$(( $(date +%s) - 3600 ))
echo ">>> POST /api/v1/webhooks/kyc/fake (stale timestamp)"
curl -s -o /tmp/askvest-resp.json -w '<<< %{http_code}\n' -X POST "$BASE/api/v1/webhooks/kyc/fake" $J \
  -H "X-Webhook-Timestamp: $OLDTS" -H "X-Webhook-Signature: $(printf '%s.%s' "$OLDTS" "$BODY_BADSIG" | openssl dgst -sha256 -hmac "$KYC_SECRET" | awk '{print $NF}')" -d "$BODY_BADSIG"
head -c 600 /tmp/askvest-resp.json; echo; echo

echo "=== signed approval webhook, then replay ==="
EVT="evt-approve-$RUN"
BODY="{\"eventId\":\"$EVT\",\"providerReference\":\"$REF\",\"outcome\":\"approved\",\"verifiedCountry\":\"NG\",\"fullName\":\"Smoke User\",\"dateOfBirth\":\"1990-01-01\"}"
echo ">>> POST /api/v1/webhooks/kyc/fake (signed approve)"
CODE2=$(kyc_webhook "$BODY"); echo "<<< $CODE2"; head -c 600 /tmp/askvest-resp.json; echo; echo
echo ">>> POST /api/v1/webhooks/kyc/fake (replay same event)"
CODE3=$(kyc_webhook "$BODY"); echo "<<< $CODE3"; head -c 600 /tmp/askvest-resp.json; echo; echo

echo "=== kyc status approved + checklist 2 of 4 ==="
req GET "/api/v1/compliance/kyc/status" "" "$TOKEN"
req GET "/api/v1/onboarding/checklist" "" "$TOKEN"

echo "=== real book still gated: learning not complete ==="
req GET "/api/v1/real/activity" "" "$TOKEN"

echo "=== practice trade -> first_investment done ==="
req POST /api/v1/diagnostics/marketdata-scenario '{"scenario":"normal"}' "$TOKEN" "p9-scenario-$RUN"
req GET "/api/v1/marketdata/explore?limit=5" "" "$TOKEN"
IID=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['items'][0]['instrumentId'])")
echo ">>> instrument: $IID"
req POST /api/v1/practice/account '{}' "$TOKEN" "p9-account-$RUN"
req POST /api/v1/practice/orders "{\"instrumentId\":\"$IID\",\"side\":\"buy\",\"type\":\"market\",\"amount\":\"50\"}" "$TOKEN" "p9-buy-$RUN"
req GET "/api/v1/onboarding/checklist" "" "$TOKEN"

echo "=== seed a credited deposit row (provider path proven by Funding smoke tests) ==="
USER_ID=$(docker exec askvest-smoke-postgres-1 psql -U "$PG_USER" -d "$PG_DB" -tA -c "SELECT id FROM identity.users WHERE normalized_email='${EMAIL,,}' LIMIT 1")
echo ">>> user id: $USER_ID"
docker exec askvest-smoke-postgres-1 psql -U "$PG_USER" -d "$PG_DB" -c "
INSERT INTO funding.deposits
  (id, provider_key, provider_deposit_id, user_id, currency, amount, provider_fee,
   payer_verified, state, shortfall, created_at, updated_at, credited_at)
VALUES
  (gen_random_uuid(), 'fake', 'dep-evidence-$RUN', '$USER_ID', 'USD', 100, 0,
   true, 'credited', 0, now(), now(), now());"
req GET "/api/v1/onboarding/checklist" "" "$TOKEN"

echo "=== done ==="
