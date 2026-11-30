#!/usr/bin/env bash
# Raw HTTP evidence for Phase 6 practice trading verification.
# Usage: bash scripts/phase-6-practice-evidence.sh > docs/verification/addon-phase-6-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke9"
RUN="$(date +%s)"
EMAIL="practice-$RUN@smoke.test"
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

req GET /api/v1/health/live

echo "=== signup + verify + login ==="
req POST /api/v1/auth/sign-up "{\"email\":\"$EMAIL\",\"password\":\"$PASS\"}" "" "p6-signup-$RUN"
sleep 2
CODE=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='$EMAIL' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
VCODE=$(curl -s "$MAILPIT/api/v1/message/$CODE" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))")
req POST /api/v1/auth/verify-email "{\"email\":\"$EMAIL\",\"code\":\"$VCODE\"}" "" "p6-verify-$RUN"
LOGIN=$(curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p6-login-$RUN" -d "{\"email\":\"$EMAIL\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-practice-1\",\"platform\":\"android\",\"deviceName\":\"Practice\",\"appVersion\":\"1.0.0\"}}")
TOKEN=$(echo "$LOGIN" | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])")
echo ">>> login ok, token acquired"

echo "=== eligibility: accept practice documents + country ==="
req GET /api/v1/compliance/documents "" "$TOKEN"
DOCS=$(python3 -c "
import json
docs=json.load(open('/tmp/askvest-resp.json'))['data']['documents']
items=[{'type':d['type'],'version':d['version'],'sha256':d['sha256']} for d in docs if d['requiredFor']=='practice' and not d['accepted']]
print(json.dumps({'documents':items}))")
req POST /api/v1/compliance/consents "$DOCS" "$TOKEN" "p6-consents-$RUN"
req PUT /api/v1/compliance/country '{"country":"NG"}' "$TOKEN" "p6-country-$RUN"
req GET /api/v1/compliance/eligibility "" "$TOKEN"

echo "=== market data scenario + instrument ==="
req POST /api/v1/diagnostics/marketdata-scenario '{"scenario":"normal"}' "$TOKEN" "p6-scenario-$RUN"
req GET "/api/v1/marketdata/explore?limit=10" "" "$TOKEN"
IID=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['items'][0]['instrumentId'])")
echo ">>> instrument: $IID"

echo "=== practice account ==="
req POST /api/v1/practice/account '{}' "$TOKEN" "p6-account-$RUN"
req GET /api/v1/practice/account "" "$TOKEN"

echo "=== buy 100 USD of $IID ==="
req POST /api/v1/practice/orders "{\"instrumentId\":\"$IID\",\"side\":\"buy\",\"type\":\"market\",\"amount\":\"100\"}" "$TOKEN" "p6-buy-1-$RUN"
# idempotent replay of the same key
req POST /api/v1/practice/orders "{\"instrumentId\":\"$IID\",\"side\":\"buy\",\"type\":\"market\",\"amount\":\"100\"}" "$TOKEN" "p6-buy-1-$RUN"
ORDER_ID=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['id'])")
QTY=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['filledQuantity'])")
echo ">>> order $ORDER_ID filled quantity $QTY"

echo "=== positions: cost basis, returns, sparkline ==="
req GET /api/v1/practice/positions "" "$TOKEN"

echo "=== sell half the position ==="
HALF=$(python3 -c "print(float('$QTY')/2)")
req POST /api/v1/practice/orders "{\"instrumentId\":\"$IID\",\"side\":\"sell\",\"type\":\"market\",\"quantity\":\"$HALF\"}" "$TOKEN" "p6-sell-1-$RUN"

echo "=== positions after partial sell ==="
req GET /api/v1/practice/positions "" "$TOKEN"

echo "=== order history filters ==="
req GET "/api/v1/practice/orders?side=sell" "" "$TOKEN"
req GET "/api/v1/practice/orders?instrumentId=$IID" "" "$TOKEN"
req GET "/api/v1/practice/orders?side=hold" "" "$TOKEN"
req GET "/api/v1/practice/orders?limit=1" "" "$TOKEN"

echo "=== sell more than held is refused ==="
req POST /api/v1/practice/orders "{\"instrumentId\":\"$IID\",\"side\":\"sell\",\"type\":\"market\",\"quantity\":\"999999\"}" "$TOKEN" "p6-sell-big-$RUN"

echo "=== balances ==="
req GET /api/v1/practice/balances "" "$TOKEN"
echo "=== done ==="
