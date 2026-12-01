#!/usr/bin/env bash
# Lightweight load probe for AskVest hot paths.
# Usage: bash scripts/load-probe.sh [base_url] [requests] [concurrency]
# Prints per-path status counts and latency percentiles (requires curl + awk).
# This is a smoke-level probe, not a load test platform; for real capacity
# numbers run k6/locust against a staging environment.
set -u
BASE="${1:-http://localhost:5081}"
REQUESTS="${2:-200}"
CONCURRENCY="${3:-20}"
OUT="$(mktemp)"

probe() {
  local name="$1"; shift
  local tmp; tmp="$(mktemp)"
  seq "$REQUESTS" | xargs -P "$CONCURRENCY" -I{} curl -s -o /dev/null \
    -w "%{http_code} %{time_total}\n" "$@" >> "$tmp"
  echo "=== $name ==="
  awk '{c[$1]++; t[NR]=$2} END {
    for (k in c) printf "status %s: %d\n", k, c[k];
    for (i=1;i<=NR;i++) print t[i] | "sort -n";
  }' "$tmp" | awk '
    /^status/ {print; next}
    {a[NR]=$1}
    END {
      n=NR;
      if (n>0) printf "latency p50=%.3fs p95=%.3fs max=%.3fs\n", a[int(n*0.5)+1], a[int(n*0.95)+1], a[n];
    }'
  rm -f "$tmp"
}

probe "health/ready (anonymous)" "$BASE/health/ready"
probe "catalog instruments (anonymous -> 401 expected)" "$BASE/api/v1/catalog/instruments?limit=20"
probe "metrics scrape" "$BASE/metrics"
rm -f "$OUT"
echo "done"
