#!/usr/bin/env bash
# Raw HTTP evidence for Phase 5 watchlist verification.
# Usage: bash scripts/phase-5-watchlist-evidence.sh > docs/verification/addon-phase-5-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke9"
RUN="$(date +%s)"
EMAIL="watchlist-$RUN@smoke.test"
J='-H Content-Type:application/json'

echo "=== Phase 5 watchlist raw HTTP evidence ==="
echo "base: $BASE  mailpit: $MAILPIT  at $(date -u +%FT%TZ)"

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
  head -c 2000 /tmp/askvest-resp.json; echo; echo
}

req POST /api/v1/auth/sign-up "{\"email\":\"$EMAIL\",\"password\":\"$PASS\"}" "" "wl-signup-1-$RUN"
sleep 2
CODE=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='$EMAIL' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
VCODE=$(curl -s "$MAILPIT/api/v1/message/$CODE" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))")
req POST /api/v1/auth/verify-email "{\"email\":\"$EMAIL\",\"code\":\"$VCODE\"}" "" "wl-verify-1-$RUN"
LOGIN=$(curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: wl-login-1-$RUN" -d "{\"email\":\"$EMAIL\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-watchlist-1\",\"platform\":\"android\",\"deviceName\":\"Watchlist\",\"appVersion\":\"1.0.0\"}}")
TOKEN=$(echo "$LOGIN" | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])")
echo ">>> login ok, token acquired"

# find three listed instruments via discovery search
SEARCH=$(curl -s "$BASE/api/v1/marketdata/explore?limit=10" -H "Authorization: Bearer $TOKEN")
IDS=$(echo "$SEARCH" | python3 -c "
import json,sys
items=json.load(sys.stdin)['data']['items']
print(' '.join(i['instrumentId'] for i in items[:3]))")
read -r ID1 ID2 ID3 <<< "$IDS"
echo ">>> instruments: $ID1 $ID2 $ID3"
[ -z "${ID1:-}" ] && { echo "no instruments found"; exit 1; }

# seed prices so watchlist rows carry price/change/sparkline
req POST /api/v1/diagnostics/marketdata-scenario '{"scenario":"normal"}' "$TOKEN" "wl-scenario-1-$RUN"

# add three instruments; idempotent re-add
req PUT "/api/v1/watchlist/$ID1" "" "$TOKEN"
req PUT "/api/v1/watchlist/$ID2" "" "$TOKEN"
req PUT "/api/v1/watchlist/$ID3" "" "$TOKEN"
req PUT "/api/v1/watchlist/$ID1" "" "$TOKEN"

# full list with new fields
req GET "/api/v1/watchlist" "" "$TOKEN"

# paged variant
req GET "/api/v1/watchlist/page?limit=2" "" "$TOKEN"
CURSOR=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data']['nextCursor'] or '')" 2>/dev/null || true)
[ -n "$CURSOR" ] && req GET "/api/v1/watchlist/page?limit=2&cursor=$(python3 -c "import urllib.parse,sys; print(urllib.parse.quote(sys.argv[1]))" "$CURSOR")" "" "$TOKEN"

# watched flags on discovery surfaces
req GET "/api/v1/marketdata/explore?limit=50" "" "$TOKEN"
req GET "/api/v1/marketdata/popular" "" "$TOKEN"

# unknown instrument is not found; remove is idempotent
req PUT "/api/v1/watchlist/instr-does-not-exist" "" "$TOKEN"
req DELETE "/api/v1/watchlist/$ID2" "" "$TOKEN"
req DELETE "/api/v1/watchlist/$ID2" "" "$TOKEN"
req GET "/api/v1/watchlist" "" "$TOKEN"
echo "=== done ==="
