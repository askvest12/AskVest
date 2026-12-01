#!/usr/bin/env bash
# Raw HTTP evidence for Phase 13 market insights.
# Usage: bash scripts/phase-13-insights-evidence.sh > docs/verification/addon-phase-13-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke13"
RUN="$(date +%s)"
EMAIL="insights-$RUN@smoke.test"
J='-H Content-Type:application/json'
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
  head -c 2500 /tmp/askvest-resp.json; echo; echo
}

jget() { python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))$1)"; }

signup_user() {
  local email="$1" prefix="$2"
  req POST /api/v1/auth/sign-up "{\"email\":\"$email\",\"password\":\"$PASS\"}" "" "p13-signup-$prefix-$RUN" >/dev/null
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
  req POST /api/v1/auth/verify-email "{\"email\":\"$email\",\"code\":\"$vcode\"}" "" "p13-verify-$prefix-$RUN" >/dev/null
  curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p13-login-$prefix-$RUN" \
    -d "{\"email\":\"$email\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-$prefix\",\"platform\":\"android\",\"deviceName\":\"Insights\",\"appVersion\":\"1.0.0\"}}" \
    | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])"
}

req GET /health/live

echo "=== unauthenticated feed is refused ==="
req GET "/api/v1/insights"

echo "=== user signup, verify, login ==="
TOKEN=$(signup_user "$EMAIL" "a")
echo ">>> login ok"

echo "=== insights table after ingestion job ==="
echo ">>> psql insights.insights:"
$PSQL -c "SELECT kind, label, status, source_ref, instrument_ids, percent_move FROM insights.insights ORDER BY published_at DESC;"

echo "=== feed: disclaimer, labels, sources, tickers ==="
req GET "/api/v1/insights" "" "$TOKEN"
cp /tmp/askvest-resp.json /tmp/p13-feed.json
python3 -c "
import json
d=json.load(open('/tmp/p13-feed.json'))['data']
print('>>> disclaimer:', d['disclaimer'])
for i in d['items']:
    print('>>> item:', i['kind'], '|', i['label'], '|', i['headline'][:60], '| src:', i['sourceName'], '| ids:', i['instrumentIds'], '| pct:', i.get('percentMove'))"

echo "=== kind filter ==="
req GET "/api/v1/insights?kind=earnings" "" "$TOKEN"
req GET "/api/v1/insights?kind=price_move" "" "$TOKEN"
req GET "/api/v1/insights?kind=bogus" "" "$TOKEN"

echo "=== ticker filter (SAPL instrument id from catalog) ==="
SAPL_ID=$(curl -s "$BASE/api/v1/catalog/instruments?limit=100" $J -H "Authorization: Bearer $TOKEN" | python3 -c "
import json,sys
d=json.load(sys.stdin)
items=d.get('data',{}).get('items') or d.get('data',{}).get('instruments') or []
for i in items:
    if i.get('symbol')=='SAPL': print(i['id']); break
")
echo ">>> SAPL_ID=$SAPL_ID"
req GET "/api/v1/insights?instrumentId=$SAPL_ID" "" "$TOKEN"

echo "=== cursor pagination limit=2 ==="
req GET "/api/v1/insights?limit=2" "" "$TOKEN"
CURSOR=$(python3 -c "import json; print(json.load(open('/tmp/askvest-resp.json'))['data'].get('nextCursor') or '')")
echo ">>> nextCursor: $CURSOR"
[ -n "$CURSOR" ] && req GET "/api/v1/insights?limit=2&cursor=$(python3 -c "import urllib.parse;print(urllib.parse.quote('$CURSOR',safe=''))")" "" "$TOKEN"

echo "=== detail endpoint ==="
ITEM_ID=$(python3 -c "import json; print(json.load(open('/tmp/p13-feed.json'))['data']['items'][0]['id'])")
req GET "/api/v1/insights/$ITEM_ID" "" "$TOKEN"
req GET "/api/v1/insights/00000000-0000-0000-0000-000000000000" "" "$TOKEN"

echo "=== personalized feed boosts watchlist ticker ==="
req PUT "/api/v1/watchlist/$SAPL_ID" "" "$TOKEN" >/dev/null
req GET "/api/v1/insights?personalized=true" "" "$TOKEN"
python3 -c "
import json
d=json.load(open('/tmp/askvest-resp.json'))['data']
for i in d['items'][:3]:
    print('>>> boosted:', i['boosted'], '|', i['kind'], '|', i['instrumentIds'])"
req DELETE "/api/v1/watchlist/$SAPL_ID" "" "$TOKEN" >/dev/null

echo "=== operator unpublish hides item (via DB flip; operator is contract-only) ==="
$PSQL -c "UPDATE insights.insights SET status='unpublished' WHERE source_ref='fake-note-1';"
req GET "/api/v1/insights?kind=other" "" "$TOKEN"
$PSQL -c "UPDATE insights.insights SET status='published' WHERE source_ref='fake-note-1';"
req GET "/api/v1/insights?kind=other" "" "$TOKEN"

echo "=== integrity: fact without source link is rejected by check constraint ==="
$PSQL -c "INSERT INTO insights.insights (id, kind, label, headline, headline_key, summary, source_name, source_ref, instrument_ids, status, published_at, created_at, updated_at) VALUES (gen_random_uuid(), 'other', 'fact', 'no link fact', 'nolinkfact', 's', 'src', 'ref-x', '{}'::text[], 'published', now(), now(), now());" 2>&1 | head -3

echo "=== dedup: source_ref unique ==="
$PSQL -c "SELECT source_ref, count(*) FROM insights.insights GROUP BY source_ref HAVING count(*) > 1;" | head -5
echo ">>> (empty above = no duplicates)"
