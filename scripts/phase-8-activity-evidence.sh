#!/usr/bin/env bash
# Raw HTTP evidence for Phase 8 activity feed verification.
# Usage: bash scripts/phase-8-activity-evidence.sh > docs/verification/addon-phase-8-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke9"
RUN="$(date +%s)"
EMAIL="activity-$RUN@smoke.test"
J='-H Content-Type:application/json'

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

req GET /health/live

echo "=== signup + verify + login ==="
req POST /api/v1/auth/sign-up "{\"email\":\"$EMAIL\",\"password\":\"$PASS\"}" "" "p8-signup-$RUN"
sleep 2
CODE=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='$EMAIL' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
VCODE=$(curl -s "$MAILPIT/api/v1/message/$CODE" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))")
req POST /api/v1/auth/verify-email "{\"email\":\"$EMAIL\",\"code\":\"$VCODE\"}" "" "p8-verify-$RUN"
LOGIN=$(curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p8-login-$RUN" -d "{\"email\":\"$EMAIL\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-activity-1\",\"platform\":\"android\",\"deviceName\":\"Activity\",\"appVersion\":\"1.0.0\"}}")
TOKEN=$(echo "$LOGIN" | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])")
echo ">>> login ok, token acquired"

echo "=== eligibility: practice documents + country ==="
req GET /api/v1/compliance/documents "" "$TOKEN"
DOCS=$(python3 -c "
import json
docs=json.load(open('/tmp/askvest-resp.json'))['data']['documents']
items=[{'type':d['type'],'version':d['version'],'sha256':d['sha256']} for d in docs if d['requiredFor']=='practice' and not d['accepted']]
print(json.dumps({'documents':items}))")
req POST /api/v1/compliance/consents "$DOCS" "$TOKEN" "p8-consents-$RUN"
req PUT /api/v1/compliance/country '{"country":"NG"}' "$TOKEN" "p8-country-$RUN"

echo "=== empty activity feed (practice, before account) ==="
req GET "/api/v1/practice/activity" "" "$TOKEN"
req GET "/api/v1/practice/activity?limit=5" "" "$TOKEN"

echo "=== market data scenario + instrument ==="
req POST /api/v1/diagnostics/marketdata-scenario '{"scenario":"normal"}' "$TOKEN" "p8-scenario-$RUN"
req GET "/api/v1/marketdata/explore?limit=10" "" "$TOKEN"
IID=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['items'][0]['instrumentId'])")
echo ">>> instrument: $IID"

echo "=== practice account + buy (grant journal + trade order) ==="
req POST /api/v1/practice/account '{}' "$TOKEN" "p8-account-$RUN"
req GET "/api/v1/practice/activity" "" "$TOKEN"
req POST /api/v1/practice/orders "{\"instrumentId\":\"$IID\",\"side\":\"buy\",\"type\":\"market\",\"amount\":\"100\"}" "$TOKEN" "p8-buy-1-$RUN"
req POST /api/v1/practice/orders "{\"instrumentId\":\"$IID\",\"side\":\"buy\",\"type\":\"market\",\"amount\":\"50\"}" "$TOKEN" "p8-buy-2-$RUN"

echo "=== feed after trades: merged grant + 2 trades, newest first ==="
req GET "/api/v1/practice/activity" "" "$TOKEN"

echo "=== type filters ==="
req GET "/api/v1/practice/activity?type=trade" "" "$TOKEN"
req GET "/api/v1/practice/activity?type=practice_credit" "" "$TOKEN"
req GET "/api/v1/practice/activity?type=deposit" "" "$TOKEN"
req GET "/api/v1/practice/activity?type=bogus" "" "$TOKEN"
req GET "/api/v1/practice/activity?cursor=!!!bad!!!" "" "$TOKEN"

echo "=== cursor pagination limit=2 ==="
CURSOR=""
for i in 1 2 3; do
  if [ -z "$CURSOR" ]; then Q="?limit=2"; else Q="?limit=2&cursor=$CURSOR"; fi
  req GET "/api/v1/practice/activity$Q" "" "$TOKEN"
  CURSOR=$(python3 -c "import json; d=json.load(open('/tmp/askvest-resp.json'))['data']; print(d.get('nextCursor') or '')" 2>/dev/null || true)
  [ -z "$CURSOR" ] && break
done

echo "=== activity detail for a trade item ==="
ITEM_ID=$(python3 -c "
import json
d=json.load(open('/tmp/askvest-resp.json'))['data']
for it in d['items']:
    if it['type']=='trade':
        print(it['id']); break
" 2>/dev/null || true)
# refetch first page to get a trade id reliably
req GET "/api/v1/practice/activity?type=trade&limit=1" "" "$TOKEN"
ITEM_ID=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['items'][0]['id'])")
echo ">>> detail id: $ITEM_ID"
req GET "/api/v1/practice/activity/$ITEM_ID" "" "$TOKEN"
req GET "/api/v1/practice/activity/order:$(python3 -c 'import uuid; print(uuid.uuid4())')" "" "$TOKEN"
req GET "/api/v1/practice/activity/not-a-feed-id" "" "$TOKEN"

echo "=== sell half position (second trade state variety) ==="
req GET "/api/v1/practice/positions" "" "$TOKEN"
QTY=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['items'][0]['availableQuantity'])")
HALF=$(python3 -c "print(float('$QTY')/2)")
req POST /api/v1/practice/orders "{\"instrumentId\":\"$IID\",\"side\":\"sell\",\"type\":\"market\",\"quantity\":\"$HALF\"}" "$TOKEN" "p8-sell-1-$RUN"
req GET "/api/v1/practice/activity?type=trade" "" "$TOKEN"

echo "=== real book isolation: practice-only user forbidden on /real/activity ==="
req GET "/api/v1/real/activity" "" "$TOKEN"

echo "=== done ==="
