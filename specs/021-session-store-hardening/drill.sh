#!/usr/bin/env bash
# Feature 021 live drill (FR-011). Run against a live Aspire stack; the runbook is quickstart.md in this folder.
#
#   drill.sh race   <before|after>
#   drill.sh stall  <before|after>
#   drill.sh busy
#   drill.sh legacy        (after only)
#   drill.sh unreadable    (after only)
#   drill.sh wrongtype     (after only)
#   drill.sh cap           (after only)
#
# Env: BASE (default http://localhost:5186)   REDIS_CONTAINER (default: first container named redis-*)
#      PAUSE_AT (race, default 0.5 s)  PAUSE_FOR (race, default 4.5 s)  RACE_SLACK (race, default 1.0 s)
#      BUSY_N (busy, default 11)
# Chat budget: race 3, stall 5, busy BUSY_N (minus refusals), legacy 1, unreadable 1, wrongtype 1, cap 1.
# No password is ever put on a command line: redis-cli reads it from the container's own env.
set -u

BASE="${BASE:-http://localhost:5186}"
PAUSE_AT="${PAUSE_AT:-0.5}"
PAUSE_FOR="${PAUSE_FOR:-4.5}"
RACE_SLACK="${RACE_SLACK:-1.0}"
BUSY_N="${BUSY_N:-11}"
TMP="$(mktemp -d)"
PAUSED=0

die() { echo "ERROR: $*" >&2; exit 2; }

REDIS="${REDIS_CONTAINER:-$(docker ps --format '{{.Names}}' | grep -E '^redis-' | head -1)}"
[ -n "$REDIS" ] || die "no running container named redis-* (set REDIS_CONTAINER)"

unpause() { if [ "$PAUSED" = 1 ]; then docker unpause "$REDIS" >/dev/null 2>&1 || true; PAUSED=0; fi; }
cleanup() { docker unpause "$REDIS" >/dev/null 2>&1 || true; rm -rf "$TMP"; }
trap cleanup EXIT
trap 'echo "interrupted"; exit 130' INT TERM
pause() { docker pause "$REDIS" >/dev/null && PAUSED=1; }

# redis-cli inside the container. Password comes from the container's REDIS_PASSWORD env
# (Aspire.Hosting.Redis: entrypoint "redis-server --requirepass $REDIS_PASSWORD"), never from argv.
TLSF="--tls --insecure"
rcli() { docker exec "$REDIS" sh -c 'REDISCLI_AUTH="$REDIS_PASSWORD" redis-cli '"$TLSF"' "$@"' _ "$@"; }
if [ "$(rcli PING 2>/dev/null)" != "PONG" ]; then
  TLSF=""
  [ "$(rcli PING 2>/dev/null)" = "PONG" ] || die "redis-cli PING failed with and without TLS in $REDIS"
fi

pyj() { python3 -c "$@"; }
newguid() { python3 -c 'import uuid;print(uuid.uuid4())'; }
now() { python3 -c 'import time;print(f"{time.time():.3f}")'; }

# chat <outfile> <prompt> [sessionId]  -> prints "<http_code> <seconds>"; body in outfile
chat() {
  local out="$1" prompt="$2" sid="${3:-}"
  local body
  body="$(P="$prompt" S="$sid" python3 -c 'import json,os;d={"prompt":os.environ["P"]}
if os.environ["S"]: d["sessionId"]=os.environ["S"]
print(json.dumps(d))')"
  curl -s -m 90 -o "$out" -w '%{http_code} %{time_total}' -X POST "$BASE/api/chat" \
    -H 'Content-Type: application/json' -d "$body"
}
field() { python3 -c 'import json,sys;print(json.load(open(sys.argv[1])).get(sys.argv[2],""))' "$1" "$2"; }

# Prints a history (one JSON ConversationTurn per line on stdin) readably; echoes count to fd 3 via last line.
show_lines() {
  python3 -c '
import sys,json
n=0
for line in sys.stdin:
    line=line.strip()
    if not line: continue
    try: t=json.loads(line)
    except Exception: print("   ?? unreadable element:", line[:60]); n+=1; continue
    n+=1
    print("   %2d. %-9s %s" % (n, t.get("role") or t.get("Role"), str(t.get("content") or t.get("Content"))[:70].replace("\n"," ")))
print("COUNT=%d" % n)'
}
history_v2() { rcli LRANGE "nexusops:session:v2:$1" 0 -1 | show_lines; }
history_legacy() { rcli HGET "nexusops:session:$1" data | python3 -c '
import sys,json
raw=sys.stdin.read().strip()
if not raw: print("COUNT=0"); sys.exit()
for i,t in enumerate(json.loads(raw),1): print("   %2d. %-9s %s" % (i,t.get("role"),str(t.get("content"))[:70].replace("\n"," ")))
print("COUNT=%d" % len(json.loads(raw)))'; }
count_of() { sed -n 's/^COUNT=//p' <<<"$1"; }

# ---------------------------------------------------------------- race
# The racing prompts ask for a one-word reply and call no tool, so both model calls end well inside
# the pause. With tool-calling prompts (7-14 s on the before-run) the model outlasted a 7 s pause and
# the two saves never overlapped. A chat counts as raced only if it finished within RACE_SLACK s
# after the unpause: earlier means its save never queued, later means its model call outlasted the
# pause. On the old code the unpause must also come within 5 s (StackExchange.Redis AsyncTimeout) of
# the first queued GET, or that save times out instead of racing: hence a 4.5 s pause.
cmd_race() {
  local mode="${1:-}"; [ "$mode" = before ] || [ "$mode" = after ] || die "race needs before|after"
  [ "$mode" = after ] && echo "NOTE: for 'after', agent-host should run with Session__StoreTimeoutMilliseconds=6000 so the bound does not fire during the pause."
  echo "== race ($mode): base exchange"
  chat "$TMP/base.json" "Reply with exactly the word base." >/dev/null
  local sid; sid="$(field "$TMP/base.json" sessionId)"
  [ -n "$sid" ] || die "base chat returned no sessionId: $(cat "$TMP/base.json")"
  echo "session $sid"
  echo "== two racing turns; Redis paused at +${PAUSE_AT}s for ${PAUSE_FOR}s"
  ( chat "$TMP/a.json" "Reply with exactly the word alpha." "$sid" > "$TMP/a.t"; now > "$TMP/a.end" ) &
  ( chat "$TMP/b.json" "Reply with exactly the word bravo." "$sid" > "$TMP/b.t"; now > "$TMP/b.end" ) &
  sleep "$PAUSE_AT"; pause
  sleep "$PAUSE_FOR"; local tu; tu="$(now)"; unpause
  wait
  local da db
  da="$(python3 -c 'import sys;print(f"{float(sys.argv[1])-float(sys.argv[2]):+.2f}")' "$(cat "$TMP/a.end")" "$tu")"
  db="$(python3 -c 'import sys;print(f"{float(sys.argv[1])-float(sys.argv[2]):+.2f}")' "$(cat "$TMP/b.end")" "$tu")"
  echo "chat A: $(cat "$TMP/a.t")   chat B: $(cat "$TMP/b.t")   (code seconds); finished vs unpause: A ${da}s  B ${db}s"
  local out n
  if [ "$mode" = before ]; then out="$(history_legacy "$sid")"; else out="$(history_v2 "$sid")"; fi
  echo "== stored history"; echo "$out" | grep -v '^COUNT='
  n="$(count_of "$out")"; n="${n:-0}"
  local expected=6 lost=$(( 6 - ${n:-0} )); [ $lost -lt 0 ] && lost=0
  local missed
  missed="$(python3 -c 'import sys;s=float(sys.argv[3])
print("yes" if any(not (0 <= float(d) <= s) for d in sys.argv[1:3]) else "no")' "$da" "$db" "$RACE_SLACK")"
  if [ "$missed" = yes ]; then
    echo "race missed, rerun (a chat did not finish within ${RACE_SLACK}s after the unpause, so its save did not queue behind the pause)"
  fi
  echo "DRILL-RACE-$mode-RESULT: messages=$n expected=$expected lost=$lost raced=$([ "$missed" = yes ] && echo no || echo yes)"
  [ "$mode" = before ] && [ "$lost" = 0 ] && [ "$missed" = no ] && echo "race missed, rerun (before-run lost nothing)"
  return 0
}

# ---------------------------------------------------------------- stall
cmd_stall() {
  local mode="${1:-}"; [ "$mode" = before ] || [ "$mode" = after ] || die "stall needs before|after"
  chat "$TMP/s0.json" "Hi" >/dev/null
  local sid; sid="$(field "$TMP/s0.json" sessionId)"; [ -n "$sid" ] || die "setup chat failed: $(cat "$TMP/s0.json")"
  # a healthy-store baseline for comparison
  local base; base="$(chat "$TMP/s1.json" "Hi" "$sid")"; echo "healthy baseline (code seconds): $base"
  pause
  local times=() codes=() r i
  for i in 1 2 3; do
    r="$(chat "$TMP/s_$i.json" "Hi" "$sid")"; codes+=("${r% *}"); times+=("${r#* }")
    echo "chat $i under pause: $r  sessionId-echoed=$([ "$(field "$TMP/s_$i.json" sessionId)" = "$sid" ] && echo yes || echo NO)"
  done
  unpause
  local IFS=,
  echo "DRILL-STALL-$mode-RESULT: times=${times[*]} codes=${codes[*]}"
}

# ---------------------------------------------------------------- busy
cmd_busy() {
  echo "NOTE: 429 is counted as busy only when the body says 'busy'. Per-caller rate limit (default 10/60s) is reported separately; raise ChatGuardrails__PerCallerPermitLimit for this drill."
  pause
  local i
  for i in $(seq 1 "$BUSY_N"); do ( chat "$TMP/p_$i.json" "Hi" > "$TMP/p_$i.t" ) & done
  wait
  unpause
  local ok=0 busy=0 other=0 limited=0 maxt=0 code t
  for i in $(seq 1 "$BUSY_N"); do
    code="$(cut -d' ' -f1 "$TMP/p_$i.t")"; t="$(cut -d' ' -f2 "$TMP/p_$i.t")"
    maxt="$(python3 -c 'import sys;print(max(float(sys.argv[1]),float(sys.argv[2])))' "$maxt" "$t")"
    if [ "$code" = 200 ]; then ok=$((ok+1))
    elif [ "$code" = 429 ]; then
      if grep -qi 'busy' "$TMP/p_$i.json"; then busy=$((busy+1)); else limited=$((limited+1)); fi
    else other=$((other+1)); fi
  done
  echo "extra: rate_limited=$limited other=$other slowest=${maxt}s"
  echo "DRILL-BUSY-RESULT: ok=$ok busy=$busy"
}

# ---------------------------------------------------------------- legacy
cmd_legacy() {
  local g; g="$(newguid)"
  rcli HSET "nexusops:session:$g" absexp -1 sldexp 18000000000 \
    data '[{"role":"user","content":"legacy question","timestamp":"2026-12-08T00:00:00+00:00"},{"role":"assistant","content":"legacy answer","timestamp":"2026-12-08T00:00:01+00:00"}]' >/dev/null
  rcli EXPIRE "nexusops:session:$g" 120 >/dev/null
  local before; before="$(rcli TTL "nexusops:session:$g")"
  local r; r="$(chat "$TMP/l.json" "Hi" "$g")"
  local code="${r% *}" new; new="$(field "$TMP/l.json" sessionId)"
  local after; after="$(rcli TTL "nexusops:session:$g")"
  local v2; v2="$(rcli EXISTS "nexusops:session:v2:$g")"
  local ok=yes
  [ "$code" = 200 ] || ok=no
  [ -n "$new" ] && [ "$new" != "$g" ] || ok=no
  # TTL not restarted: after must not exceed before (-2 means the key was removed, also acceptable).
  python3 -c 'import sys;b,a=int(sys.argv[1]),int(sys.argv[2]);sys.exit(0 if a<=b else 1)' "$before" "$after" || ok=no
  echo "DRILL-LEGACY-RESULT: status=$code newSession=$([ "$new" != "$g" ] && [ -n "$new" ] && echo yes || echo no) legacyTtlBefore=$before legacyTtlAfter=$after v2KeyForOldId=$v2 ok=$ok"
}

# ---------------------------------------------------------------- unreadable
cmd_unreadable() {
  local g; g="$(newguid)"
  rcli RPUSH "nexusops:session:v2:$g" 'not-json{' >/dev/null
  rcli EXPIRE "nexusops:session:v2:$g" 120 >/dev/null
  local before; before="$(rcli TTL "nexusops:session:v2:$g")"
  local r; r="$(chat "$TMP/u.json" "Hi" "$g")"
  local code="${r% *}" new; new="$(field "$TMP/u.json" sessionId)"
  local after; after="$(rcli TTL "nexusops:session:v2:$g")"
  local ok=yes
  [ "$code" = 200 ] || ok=no
  [ -n "$new" ] && [ "$new" != "$g" ] || ok=no
  python3 -c 'import sys;b,a=int(sys.argv[1]),int(sys.argv[2]);sys.exit(0 if a<=b else 1)' "$before" "$after" || ok=no
  echo "DRILL-UNREADABLE-RESULT: status=$code newSession=$([ "$new" != "$g" ] && [ -n "$new" ] && echo yes || echo no) ttlBefore=$before ttlAfter=$after (-2 = deleted on encounter) ok=$ok"
  echo "(check agent-host log for one session.degraded with errorCategory serialisation)"
}

# ---------------------------------------------------------------- wrongtype
# The v2 key holds a string, not a list, so LRANGE fails with WRONGTYPE: the read must treat it as unreadable
# data (Missing, logged serialisation with HistoryLoadedBeforeFailure=False, deleted best-effort).
cmd_wrongtype() {
  local g; g="$(newguid)"
  rcli SET "nexusops:session:v2:$g" 'not-a-list' EX 120 >/dev/null
  local before; before="$(rcli TTL "nexusops:session:v2:$g")"
  local r; r="$(chat "$TMP/w.json" "Hi" "$g")"
  local code="${r% *}" new; new="$(field "$TMP/w.json" sessionId)"
  local after; after="$(rcli TTL "nexusops:session:v2:$g")"
  local ok=yes
  [ "$code" = 200 ] || ok=no
  [ -n "$new" ] && [ "$new" != "$g" ] || ok=no
  python3 -c 'import sys;b,a=int(sys.argv[1]),int(sys.argv[2]);sys.exit(0 if a<=b else 1)' "$before" "$after" || ok=no
  echo "DRILL-WRONGTYPE-RESULT: status=$code newSession=$([ "$new" != "$g" ] && [ -n "$new" ] && echo yes || echo no) ttlBefore=$before ttlAfter=$after (-2 = deleted on encounter) ok=$ok"
  echo "(check agent-host log for one session.degraded with errorCategory serialisation, False, 0)"
}

# ---------------------------------------------------------------- cap
cmd_cap() {
  local g k i role; g="$(newguid)"
  k="nexusops:session:v2:$g"
  for i in $(seq 0 18); do
    role=user; [ $((i % 2)) = 1 ] && role=assistant
    rcli RPUSH "$k" "{\"role\":\"$role\",\"content\":\"seed-$i\",\"timestamp\":\"2026-12-08T00:00:00+00:00\"}" >/dev/null
  done
  echo "seeded LLEN=$(rcli LLEN "$k") (19 elements, cap 20; one chat adds 2)"
  local r; r="$(chat "$TMP/c.json" "Hi" "$g")"
  local code="${r% *}" new; new="$(field "$TMP/c.json" sessionId)"
  local len first last
  len="$(rcli LLEN "$k")"
  first="$(rcli LINDEX "$k" 0)"; last="$(rcli LINDEX "$k" -1)"
  echo "== history"; history_v2 "$g" | grep -v '^COUNT='
  local ok=yes
  [ "$code" = 200 ] && [ "$new" = "$g" ] || ok=no
  [ "$len" = 20 ] || ok=no
  case "$first" in *'"seed-1"'*) ;; *) ok=no ;; esac            # seed-0 (the oldest) was the one dropped
  case "$last" in *'"role":"assistant"'*) ;; *) ok=no ;; esac    # the new turn's assistant message is last
  echo "DRILL-CAP-RESULT: status=$code sameSession=$([ "$new" = "$g" ] && echo yes || echo no) llen=$len oldestKept=seed-1:$(case "$first" in *'"seed-1"'*) echo yes;; *) echo no;; esac) ok=$ok"
}

case "${1:-}" in
  race)       shift; cmd_race "$@" ;;
  stall)      shift; cmd_stall "$@" ;;
  busy)       cmd_busy ;;
  legacy)     cmd_legacy ;;
  unreadable) cmd_unreadable ;;
  wrongtype)  cmd_wrongtype ;;
  cap)        cmd_cap ;;
  *) sed -n '2,13p' "$0"; exit 2 ;;
esac
