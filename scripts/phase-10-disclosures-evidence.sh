#!/usr/bin/env bash
# Raw HTTP evidence for Phase 10 disclosures and consents.
# Usage: bash scripts/phase-10-disclosures-evidence.sh > docs/verification/addon-phase-10-raw-http.log 2>&1
set -u
BASE="${ASKVEST_SMOKE_BASE_URL:-http://localhost:5081}"
MAILPIT="${ASKVEST_SMOKE_MAILPIT_URL:-http://localhost:18025}"
PASS="CorrectHorseSmoke9"
RUN="$(date +%s)"
EMAIL="consents-$RUN@smoke.test"
J='-H Content-Type:application/json'
PG_USER="${ASKVEST_PG_USER:-askvest_admin}"
PG_DB="${ASKVEST_PG_DB:-askvest}"
APP_PW="${ASKVEST_APP_PASSWORD:-}"
[ -z "$APP_PW" ] && APP_PW=$(grep '^ASKVEST_APP_PASSWORD=' .env | cut -d= -f2)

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

psql_admin() { docker exec askvest-smoke-postgres-1 psql -U "$PG_USER" -d "$PG_DB" -tA -c "$1"; }
psql_app() { docker exec -e PGPASSWORD="$APP_PW" askvest-smoke-postgres-1 psql -U askvest_app -d "$PG_DB" -tA -c "$1"; }

req GET /health/live

echo "=== signup + verify + login ==="
req POST /api/v1/auth/sign-up "{\"email\":\"$EMAIL\",\"password\":\"$PASS\"}" "" "p10-signup-$RUN"
sleep 2
CODE=$(curl -s "$MAILPIT/api/v1/messages?limit=50" | python3 -c "
import json,sys
msgs=json.load(sys.stdin)['messages']
for m in msgs:
    if any(t['Address']=='$EMAIL' for t in m['To']) and 'Verify' in m.get('Subject',''):
        print(m['ID']); break
")
VCODE=$(curl -s "$MAILPIT/api/v1/message/$CODE" | python3 -c "import json,sys,re; print(re.search(r'code is (\d{6})', json.load(sys.stdin)['Text']).group(1))")
req POST /api/v1/auth/verify-email "{\"email\":\"$EMAIL\",\"code\":\"$VCODE\"}" "" "p10-verify-$RUN"
LOGIN=$(curl -s -X POST "$BASE/api/v1/auth/login" $J -H "Idempotency-Key: p10-login-$RUN" -d "{\"email\":\"$EMAIL\",\"password\":\"$PASS\",\"device\":{\"installationId\":\"dev-consents-1\",\"platform\":\"android\",\"deviceName\":\"Consents\",\"appVersion\":\"1.0.0\"}}")
TOKEN=$(echo "$LOGIN" | python3 -c "import json,sys; print(json.load(sys.stdin)['data']['accessToken'])")
echo ">>> login ok, token acquired"

echo "=== documents for a new user: all current versions unaccepted ==="
req GET /api/v1/compliance/documents "" "$TOKEN"

echo "=== consent abuse: stale version and unknown type -> 409 ==="
req POST /api/v1/compliance/consents '{"documents":[{"type":"terms","version":"stale-9","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]}' "$TOKEN" "p10-badver-$RUN"
req POST /api/v1/compliance/consents '{"documents":[{"type":"issuer_terms:sample-issuer-north","version":"stale-9","sha256":"0123456789abcdeffedcba98765432100123456789abcdeffedcba9876543210"}]}' "$TOKEN" "p10-badissuer-$RUN"

echo "=== accept every current document, then replay identically ==="
req GET /api/v1/compliance/documents "" "$TOKEN"
DOCS=$(python3 -c "
import json
docs=json.load(open('/tmp/askvest-resp.json'))['data']['documents']
items=[{'type':d['type'],'version':d['version'],'sha256':d['sha256']} for d in docs if not d['accepted']]
print(json.dumps({'documents':items}))")
echo ">>> accepting: $DOCS"
req POST /api/v1/compliance/consents "$DOCS" "$TOKEN" "p10-consents-$RUN"
req POST /api/v1/compliance/consents "$DOCS" "$TOKEN" "p10-consents-replay-$RUN"

echo "=== documents now all accepted ==="
req GET /api/v1/compliance/documents "" "$TOKEN"

echo "=== consent_records rows for this user ==="
USER_ID=$(psql_admin "SELECT id FROM identity.users WHERE normalized_email='${EMAIL,,}' LIMIT 1")
echo ">>> user id: $USER_ID"
psql_admin "SELECT document_type, version, accepted_at IS NOT NULL AS has_timestamp, ip IS NOT NULL AS has_ip, user_agent IS NOT NULL AS has_ua FROM compliance.consent_records WHERE user_id='$USER_ID' ORDER BY document_type;"
COUNT1=$(psql_admin "SELECT count(*) FROM compliance.consent_records WHERE user_id='$USER_ID'")
echo ">>> consent_records count after replay: $COUNT1"

echo "=== append-only: app role cannot UPDATE or DELETE consent_records ==="
echo ">>> UPDATE as askvest_app (expect permission denied)"
docker exec -e PGPASSWORD="$APP_PW" askvest-smoke-postgres-1 psql -U askvest_app -d "$PG_DB" -c "UPDATE compliance.consent_records SET user_agent='tampered' WHERE user_id='$USER_ID';" 2>&1 | head -3
echo ">>> DELETE as askvest_app (expect permission denied)"
docker exec -e PGPASSWORD="$APP_PW" askvest-smoke-postgres-1 psql -U askvest_app -d "$PG_DB" -c "DELETE FROM compliance.consent_records WHERE user_id='$USER_ID';" 2>&1 | head -3
COUNT2=$(psql_admin "SELECT count(*) FROM compliance.consent_records WHERE user_id='$USER_ID'")
echo ">>> consent_records count after tamper attempts: $COUNT2"

echo "=== instrument detail exposes tokenized flag and issuer links ==="
req GET "/api/v1/catalog/instruments/sample-nvda" "" "$TOKEN"
req GET "/api/v1/catalog/instruments/sample-aapl" "" "$TOKEN"

echo "=== practice positions carry the same disclosure fields ==="
req PUT /api/v1/compliance/country '{"country":"NG"}' "$TOKEN" "p10-country-$RUN"
req POST /api/v1/practice/account '{}' "$TOKEN" "p10-account-$RUN"
req POST /api/v1/diagnostics/marketdata-scenario '{"scenario":"normal"}' "$TOKEN" "p10-scenario-$RUN"
req POST /api/v1/practice/orders '{"instrumentId":"sample-aapl","side":"buy","type":"market","amount":"50"}' "$TOKEN" "p10-buy-$RUN"
req GET /api/v1/practice/positions "" "$TOKEN"

echo "=== done ==="
