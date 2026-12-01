#!/usr/bin/env bash
# Raw HTTP evidence for Phase 15 gifts.
# Usage: bash scripts/phase-15-gifts-evidence.sh > docs/verification/addon-phase-15-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke15"
PIN="246802"
RUN="$(date +%s)"
EMAIL_A="gift-a-$RUN@smoke.test"
EMAIL_B="gift-b-$RUN@smoke.test"
EMAIL_C="gift-c-$RUN@smoke.test"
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
  req POST /api/v1/auth/sign-up "{\"email\":\"$email\",\"password\":\"$PASS\"}" "" "p15-signup-$prefix-$RUN" >/dev/null
  local vcode; vcode=$(mail_code "$email")
  req POST /api/v1/auth/verify-email "{\"email\":\"$email\",\"code\":\"$vcode\"}" "" "p15-verify-$prefix-$RUN" >/dev/null
  curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p15-login-$prefix-$RUN" -d "{\"email\":\"$email\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-$prefix\",\"platform\":\"android\",\"deviceName\":\"Gifts\",\"appVersion\":\"1.0.0\"}}" \
    | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])"
}

real_ready() { # token
  accept_docs "$1"
  req PUT /api/v1/compliance/country '{"country":"NG"}' "$1" "p15-country-$RUN-$RANDOM"
  req POST "/api/v1/learning/lessons/what-you-own/quiz-attempts" '{"answers":[{"questionId":"q1","optionId":"b"},{"questionId":"q2","optionId":"a"},{"questionId":"q3","optionId":"a"}]}' "$1" "p15-quiz-$RUN-$RANDOM"
  req POST "/api/v1/account/pin" "{\"password\":\"$PASS\",\"pin\":\"$PIN\"}" "$1" "p15-pin-$RUN-$RANDOM"
  kyc_approve "$1"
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
  req POST /api/v1/compliance/consents "$docs" "$token" "p15-consents-$RUN-$RANDOM" >/dev/null
}

kyc_approve() {
  req POST "/api/v1/compliance/kyc/start" '{}' "$1" >/dev/null
  local ref
  ref=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['providerReference'])")
  local body="{\"eventId\":\"evt-p15-$RUN-$RANDOM\",\"providerReference\":\"$ref\",\"outcome\":\"approved\",\"verifiedCountry\":\"NG\",\"fullName\":\"Gift Smoke\",\"dateOfBirth\":\"1990-04-12\"}"
  echo ">>> POST /api/v1/webhooks/kyc/fake (signed approve)"
  echo "<<< $(kyc_webhook "$body")"; head -c 200 /tmp/askvest-resp.json; echo; echo
}

balance() { # token asset property
  req GET /api/v1/real/balances "" "$1" >/dev/null
  python3 -c "
import json
for b in json.load(open('/tmp/askvest-resp.json'))['data']:
    if b['asset']=='$2': print(b['$3']); break
else: print('0')"
}

notifications() { req GET "/api/v1/notifications${2:-}" "" "$1"; }

req GET /health/live

echo "=== users A (sender), B (recipient), C (other) ==="
TOK_A=$(signup_user "$EMAIL_A" "a"); echo ">>> A login ok"
TOK_B=$(signup_user "$EMAIL_B" "b"); echo ">>> B login ok"
TOK_C=$(signup_user "$EMAIL_C" "c"); echo ">>> C login ok"
echo "--- real-ready all three (docs, country, quiz, PIN, KYC) ---"
real_ready "$TOK_A"; echo "--- A ready"
real_ready "$TOK_B"; echo "--- B ready"
real_ready "$TOK_C"; echo "--- C ready"

echo "=== sender funded USD 200 via diagnostics ledger-post ==="
req POST "/api/v1/real/diagnostics/ledger-post" '{"kind":"credit","asset":"USD","amount":"200"}' "$TOK_A" "p15-ledger-a-$RUN"
echo ">>> A USD available before: $(balance "$TOK_A" USD available)"

echo "=== negative: unknown recipient, self gift, bad amount ==="
req POST /api/v1/real/gifts '{"kind":"cash","assetCode":"USD","amount":"10","recipientEmail":"nobody-'$RUN'@smoke.test"}' "$TOK_A" "p15-g-neg1-$RUN"
req POST /api/v1/real/gifts '{"kind":"cash","assetCode":"USD","amount":"10","recipientEmail":"'$EMAIL_A'"}' "$TOK_A" "p15-g-neg2-$RUN"
req POST /api/v1/real/gifts '{"kind":"cash","assetCode":"USD","amount":"-5","recipientEmail":"'$EMAIL_B'"}' "$TOK_A" "p15-g-neg3-$RUN"
req POST /api/v1/real/gifts '{"kind":"cash","assetCode":"USD","amount":"10","recipientEmail":"'$EMAIL_B'"}' "" "p15-g-neg4-$RUN"

echo "=== create cash gift: 60 USD to B ==="
req POST /api/v1/real/gifts '{"kind":"cash","assetCode":"USD","amount":"60","recipientEmail":"'$EMAIL_B'","message":"go use it wisely"}' "$TOK_A" "p15-g1-$RUN"
cp /tmp/askvest-resp.json /tmp/p15-g1.json
GID1=$(python3 -c "import json; print(json.load(open('/tmp/p15-g1.json'))['data']['id'])")
CODE1=$(python3 -c "import json; print(json.load(open('/tmp/p15-g1.json'))['data']['claimCode'])")
echo ">>> gift id: $GID1"
echo ">>> claim code (shown once): $CODE1"
echo ">>> A USD available after hold: $(balance "$TOK_A" USD available)  held: $(balance "$TOK_A" USD held)"
echo ">>> A USD available after hold: $(balance "$TOK_A" USD available)  held: $(balance "$TOK_A" USD held)"

echo "=== idempotent replay of create (same key) -> conflict ==="
req POST /api/v1/real/gifts '{"kind":"cash","assetCode":"USD","amount":"60","recipientEmail":"'$EMAIL_B'","message":"go use it wisely"}' "$TOK_A" "p15-g1-$RUN"

echo "=== lists: sender sees sent, recipient sees received ==="
req GET /api/v1/real/gifts "" "$TOK_A"
req GET /api/v1/real/gifts "" "$TOK_B"
req GET /api/v1/real/gifts/$GID1 "" "$TOK_B"
req GET /api/v1/real/gifts/$GID1 "" "$TOK_C"

echo "=== claim attempts: C (not addressed) and A (sender) rejected ==="
req POST /api/v1/real/gifts/claim '{"claimCode":"'$CODE1'"}' "$TOK_C" "p15-claim-c-$RUN"
req POST /api/v1/real/gifts/claim '{"claimCode":"'$CODE1'"}' "$TOK_A" "p15-claim-a-$RUN"
req POST /api/v1/real/gifts/claim '{"claimCode":"WRONGCODE0000000000000000000000000"}' "$TOK_B" "p15-claim-bad-$RUN"

echo "=== B claims the gift ==="
req POST /api/v1/real/gifts/claim '{"claimCode":"'$CODE1'"}' "$TOK_B" "p15-claim-b-$RUN"
echo ">>> A USD available: $(balance "$TOK_A" USD available)  held: $(balance "$TOK_A" USD held)"
echo ">>> B USD available: $(balance "$TOK_B" USD available)  held: $(balance "$TOK_B" USD held)"

echo "=== claim idempotent replay (same key) -> stored response ==="
req POST /api/v1/real/gifts/claim '{"claimCode":"'$CODE1'"}' "$TOK_B" "p15-claim-b-$RUN"
echo "=== second claim with new key -> 409 not claimable ==="
req POST /api/v1/real/gifts/claim '{"claimCode":"'$CODE1'"}' "$TOK_B" "p15-claim-b2-$RUN"

echo "=== notifications: B got gift_sent, A got gift_claimed ==="
notifications "$TOK_B" "?unread=true"
notifications "$TOK_A" "?unread=true"

echo "=== token gift: credit A 5 units of a sample token, gift 3 to B ==="
TOKEN_ROW=$($PSQL -c "SELECT t.id, t.ledger_asset_code FROM catalog.tokens t JOIN catalog.instruments i ON i.id=t.instrument_id WHERE t.status='listed' AND i.status='active' LIMIT 1")
TID=$(echo "$TOKEN_ROW" | cut -d'|' -f1)
TASSET=$(echo "$TOKEN_ROW" | cut -d'|' -f2)
echo ">>> token: id=$TID asset=$TASSET"
req POST "/api/v1/real/diagnostics/ledger-post" "{\"kind\":\"credit\",\"asset\":\"$TASSET\",\"amount\":\"5\"}" "$TOK_A" "p15-ledger-tok-$RUN"
echo ">>> A $TASSET available before gift: $(balance "$TOK_A" $TASSET available)"
req POST /api/v1/real/gifts "{\"kind\":\"token\",\"tokenId\":\"$TID\",\"amount\":\"3\",\"recipientEmail\":\"$EMAIL_B\"}" "$TOK_A" "p15-g2-$RUN"
cp /tmp/askvest-resp.json /tmp/p15-g2.json
CODE2=$(python3 -c "import json; print(json.load(open('/tmp/p15-g2.json'))['data']['claimCode'])")
echo ">>> A $TASSET held: $(balance "$TOK_A" $TASSET held)"
req POST /api/v1/real/gifts/claim "{\"claimCode\":\"$CODE2\"}" "$TOK_B" "p15-claim2-$RUN"
echo ">>> A $TASSET available: $(balance "$TOK_A" $TASSET available)  held: $(balance "$TOK_A" $TASSET held)"
echo ">>> B $TASSET available: $(balance "$TOK_B" $TASSET available)"

echo "=== cancel path: gift 3 -> sender cancels ==="
req POST /api/v1/real/gifts '{"kind":"cash","assetCode":"USD","amount":"25","recipientEmail":"'$EMAIL_B'"}' "$TOK_A" "p15-g3-$RUN"
cp /tmp/askvest-resp.json /tmp/p15-g3.json
GID3=$(python3 -c "import json; print(json.load(open('/tmp/p15-g3.json'))['data']['id'])")
req POST /api/v1/real/gifts/$GID3/cancel '{}' "$TOK_A" "p15-cancel-$RUN"
req POST /api/v1/real/gifts/$GID3/cancel '{}' "$TOK_A" "p15-cancel2-$RUN"
echo ">>> A USD available after cancel: $(balance "$TOK_A" USD available)  held: $(balance "$TOK_A" USD held)"
sleep 1
notifications "$TOK_B" "?unread=true"

echo "=== expiry path: gift 4, force expires_at into the past, wait for job ==="
req POST /api/v1/real/gifts '{"kind":"cash","assetCode":"USD","amount":"10","recipientEmail":"'$EMAIL_B'"}' "$TOK_A" "p15-g4-$RUN"
cp /tmp/askvest-resp.json /tmp/p15-g4.json
GID4=$(python3 -c "import json; print(json.load(open('/tmp/p15-g4.json'))['data']['id'])")
$PSQL -c "UPDATE gifts.gifts SET expires_at = now() - interval '1 minute' WHERE id='$GID4';"
echo ">>> waiting up to 90s for expiry job (interval 30s)..."
for i in $(seq 1 18); do
  req GET /api/v1/real/gifts/$GID4 "" "$TOK_A" >/dev/null
  STATE=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['status'])" 2>/dev/null || echo '?')
  [ "$STATE" = "expired" ] && break
  sleep 5
done
echo ">>> gift4 final state: $STATE"
echo ">>> A USD available after expiry: $(balance "$TOK_A" USD available)  held: $(balance "$TOK_A" USD held)"
sleep 1
notifications "$TOK_A" "?unread=true"

echo "=== activity feed: gift items for sender and recipient ==="
req GET "/api/v1/real/activity?type=gift&limit=10" "" "$TOK_A"
cp /tmp/askvest-resp.json /tmp/p15-feed-a.json
req GET "/api/v1/real/activity?type=gift&limit=10" "" "$TOK_B"
req GET "/api/v1/real/activity?type=gift&limit=10" "" "$TOK_C"
FEED_ID=$(python3 -c "
import json
items=json.load(open('/tmp/p15-feed-a.json'))['data']['items']
gifts=[i for i in items if i['type']=='gift']
print(gifts[0]['id'] if gifts else '')")
echo ">>> detail for feed id: $FEED_ID (as sender)"
req GET "/api/v1/real/activity/$FEED_ID" "" "$TOK_A"
echo ">>> same detail as unrelated user C (expect 404)"
req GET "/api/v1/real/activity/$FEED_ID" "" "$TOK_C"

echo "=== DB state: gifts table + hashed codes + notification dedupe ==="
$PSQL -c "SELECT id, kind, asset_code, amount, status, claim_attempts, left(claim_code_hash,12) AS code_hash_prefix, expires_at < now() AS past_expiry FROM gifts.gifts ORDER BY created_at;"
$PSQL -c "SELECT type, category, book, dedupe_key FROM notifications.notifications WHERE user_id IN (SELECT id FROM identity.users WHERE normalized_email IN ('${EMAIL_A,,}','${EMAIL_B,,}','${EMAIL_C,,}')) AND category='gifts' ORDER BY created_at;"
$PSQL -c "SELECT reason_code, count(*) FROM ledger.journals WHERE reason_code LIKE 'gift%' GROUP BY reason_code;"
