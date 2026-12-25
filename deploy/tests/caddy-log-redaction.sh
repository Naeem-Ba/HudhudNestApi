#!/usr/bin/env bash
# Regression test for security audit finding B-04 / T04-07 (NEW-3): the SignalR access token (?access_token=...) must not appear in ANY Caddy log line.
#
# Runs the REAL deploy/Caddyfile (only the upstream address `api:8080` is pointed at a local test upstream) on a real Caddy binary, sends requests that
# carry a synthetic token, and fails if the token shows up anywhere in Caddy's stdout/stderr. It changes nothing outside a temp directory, binds
# 127.0.0.1 ports 18444/18445 plus the ports the Caddyfile itself uses (2019 admin, 9180 metrics), and needs no secret.
#
#   CADDY_BIN=/path/to/caddy bash deploy/tests/caddy-log-redaction.sh
#   CADDYFILE=<other file> ...   run the checks against another Caddyfile (used for the mutation check against the pre-fix file)
# Exit 0 only when every check passed. Takes about 40 seconds: one case waits for the 30 s lb_try_duration of the real Caddyfile.
set -uo pipefail
cd "$(dirname "$0")/../.."
CADDY_BIN="${CADDY_BIN:-caddy}"; CADDYFILE="${CADDYFILE:-deploy/Caddyfile}"
command -v "$CADDY_BIN" >/dev/null 2>&1 || [ -x "$CADDY_BIN" ] || { echo "SKIP  no Caddy binary (set CADDY_BIN)"; exit 3; }
command -v node >/dev/null 2>&1 || { echo "SKIP  node is needed for the test upstream"; exit 3; }
# The behaviour of the log filters is version specific: the project pins caddy:2.10.2-alpine (deploy/docker-compose.yml). Another version must be a conscious choice.
caddy_is_2_10_2() { "$CADDY_BIN" version 2>/dev/null | head -1 | grep -q '^v2\.10\.2\b' || "$CADDY_BIN" build-info 2>/dev/null | grep -q 'caddyserver/caddy/v2[[:space:]]v2\.10\.2[[:space:]]'; }   # a self-built binary prints "unknown" for `version`
caddy_is_2_10_2 || { [ -n "${ALLOW_OTHER_CADDY:-}" ] && echo "WARN  Caddy is not v2.10.2 (ALLOW_OTHER_CADDY set)"; } || { echo "FAIL  this is not Caddy v2.10.2 (the version pinned in deploy/docker-compose.yml); set ALLOW_OTHER_CADDY=1 to run anyway"; exit 2; }
TOKEN="SYNTHETIC-TOKEN-7f3a9c41d2"; SITE=18444; UP=18445
# Header probes (NEW-3, second review round): every address, secret and credential below is synthetic.
HDRS=(-H "X-Forwarded-For: 203.0.113.9"
  -H "X-Real-IP: 203.0.113.10"
  -H "Forwarded: for=203.0.113.11"
  -H "X-HN-Client-IP: 203.0.113.12"
  -H "CF-Connecting-IP: 203.0.113.13"
  -H "True-Client-IP: 203.0.113.14"
  -H "X-Client-IP: 203.0.113.15"
  -H "X-NF-Client-Connection-IP: 203.0.113.16"
  -H "X-Original-Forwarded-For: 203.0.113.17"
  -H "X-Api-Key: APIKEYVAL-4c1"
  -H "X-Auth-Token: AUTHTOKVAL-4c1"
  -H "X-CSRF-Token: CSRFVAL-4c1"
  -H "Sec-WebSocket-Protocol: WSPROTOVAL-4c1"
  -H "X-HN-Edge-Secret: EDGESECRET-4c1"
  -H "X-XSRF-TOKEN: XSRFVAL-4c1"
  -H "X-Staging-Smoke-Secret: SMOKEVAL-4c1"
  -H "X-Observability-Test-Key: OBSKEY-4c1"
  -H "X-Test-Signature: SIGVAL-4c1"
  -H "Referer: https://hudhudnest.com/auth/reset-password?email=a%40example.invalid&token=RESETTOKEN-4c1&access_token=REFTOKEN-4c1&k=1"
  -H "Origin: https://hudhudnest.com"
  -H "Cookie: hn_session=COOKIEVAL-4c1"
  -H "Authorization: Bearer BEARERVAL-4c1"
  -H "Proxy-Authorization: Basic PROXYVAL-4c1")
SECRET_VALUES="UNSUBTOKEN-4c1 UPPERTOK-4c1 MIXEDTOK-4c1 APIKEYVAL-4c1 AUTHTOKVAL-4c1 CSRFVAL-4c1 WSPROTOVAL-4c1 EDGESECRET-4c1 XSRFVAL-4c1 SMOKEVAL-4c1 OBSKEY-4c1 SIGVAL-4c1 COOKIEVAL-4c1 BEARERVAL-4c1 PROXYVAL-4c1 SETCOOKIEVAL-4c1 REFTOKEN-4c1 RESETTOKEN-4c1 a%40example.invalid"
ADDRESS_VALUES="203.0.113.9 203.0.113.10 203.0.113.11 203.0.113.12 203.0.113.13 203.0.113.14 203.0.113.15 203.0.113.16 203.0.113.17"
TMP="$(mktemp -d)"; FAIL=0; CADDY_PID=""; UP_PID=""
# Caddy writes autosave and storage under the XDG folders: keep them inside the temp directory so the test touches nothing of the user's
export XDG_CONFIG_HOME="$TMP/xdg-config" XDG_DATA_HOME="$TMP/xdg-data"
cleanup() { [ -n "$CADDY_PID" ] && kill "$CADDY_PID" 2>/dev/null; [ -n "$UP_PID" ] && kill "$UP_PID" 2>/dev/null; wait 2>/dev/null; rm -rf "$TMP"; }
trap cleanup EXIT
ok() { echo "PASS  $*"; }; bad() { echo "FAIL  $*"; FAIL=1; }

# the real file, with the one upstream address redirected to the local test upstream
sed "s#api:8080#127.0.0.1:$UP#" "$CADDYFILE" > "$TMP/Caddyfile"
grep -q "127.0.0.1:$UP" "$TMP/Caddyfile" || { echo "FAIL  the Caddyfile has no api:8080 upstream to redirect"; exit 2; }
export API_DOMAINS="http://127.0.0.1:$SITE"
"$CADDY_BIN" validate --config "$TMP/Caddyfile" --adapter caddyfile >"$TMP/validate.log" 2>&1 && ok "caddy validate" || { bad "caddy validate: $(tail -3 "$TMP/validate.log")"; exit 1; }

# test upstream: /missing -> 404, /reset -> closes the connection without an answer, everything else -> 200. Started later and stopped on demand.
cat > "$TMP/up.mjs" <<'JS'
import http from 'node:http';
http.createServer((req, res) => {
  if (req.url.startsWith('/reset')) { req.socket.destroy(); return; }
  if (req.url.startsWith('/missing')) { res.writeHead(404, { 'content-type': 'text/plain' }); res.end('missing'); return; }
  res.writeHead(200, { 'content-type': 'text/plain', 'set-cookie': 'sess=SETCOOKIEVAL-4c1; Path=/; HttpOnly' }); res.end('ok');
}).listen(Number(process.argv[2]), '127.0.0.1');
JS

"$CADDY_BIN" run --config "$TMP/Caddyfile" --adapter caddyfile >"$TMP/caddy.log" 2>&1 & CADDY_PID=$!
for i in $(seq 1 40); do kill -0 "$CADDY_PID" 2>/dev/null || break; (exec 3<>"/dev/tcp/127.0.0.1/$SITE") 2>/dev/null && break; sleep 0.25; done
kill -0 "$CADDY_PID" 2>/dev/null || { echo "FAIL  Caddy did not start:"; tail -5 "$TMP/caddy.log"; exit 1; }
req() { curl -s -o /dev/null -w '%{http_code}' --max-time 45 "$@" 2>/dev/null; }

# A. upstream DOWN (nothing listens on $UP): SignalR-style requests, an ordinary request, a request with normal query parameters
echo "== upstream stopped"
req "http://127.0.0.1:$SITE/hubs/notifications?id=abc&access_token=$TOKEN" > "$TMP/A1" & P1=$!
req -H "Authorization: Bearer $TOKEN" "http://127.0.0.1:$SITE/api/properties?page=2&sort=price" > "$TMP/A2" & P2=$!
req -H "Upgrade: websocket" -H "Connection: Upgrade" "http://127.0.0.1:$SITE/hubs/chat?access_token=$TOKEN&x=1" > "$TMP/A3" & P3=$!
req "${HDRS[@]}" "http://127.0.0.1:$SITE/hubs/probe?access_token=$TOKEN&keep=1" > "$TMP/A4" & P4=$!
curl -s -o /dev/null --max-time 45 -X POST "http://127.0.0.1:$SITE/api/newsletter/unsubscribe/one-click?token=UNSUBTOKEN-4c1&keep=1" 2>/dev/null & P5=$!   # a credential in a query string other than access_token
req "http://127.0.0.1:$SITE/hubs/case?ACCESS_TOKEN=UPPERTOK-4c1&Access_Token=MIXEDTOK-4c1&TOKEN=UPPERTOK-4c1&keep=1" > "$TMP/A6" & P6=$!   # ASP.NET Core reads query names case-insensitively
wait "$P1" "$P2" "$P3" "$P4" "$P5" "$P6"
echo "   answers with the upstream down: SignalR=$(cat "$TMP/A1") api=$(cat "$TMP/A2") websocket=$(cat "$TMP/A3")"

# B. upstream UP: normal success, a 404 from the API, a connection reset (incomplete response)
node "$TMP/up.mjs" "$UP" & UP_PID=$!
for i in $(seq 1 40); do curl -s -o /dev/null "http://127.0.0.1:$UP/" 2>/dev/null && break; sleep 0.25; done
sleep 2
echo "== upstream running"
B1=$(req "http://127.0.0.1:$SITE/hubs/notifications?access_token=$TOKEN&id=abc")
B2=$(req "http://127.0.0.1:$SITE/missing?access_token=$TOKEN")
B3=$(req "http://127.0.0.1:$SITE/reset?access_token=$TOKEN")
B5=$(req "${HDRS[@]}" "http://127.0.0.1:$SITE/reset?access_token=$TOKEN&keep=1")
B6=$(req "${HDRS[@]}" "http://127.0.0.1:$SITE/missing?keep=1")
B7=$(req "${HDRS[@]}" "http://127.0.0.1:$SITE/hubs/ok?keep=1")   # 200 with a Set-Cookie response header
B8=$(req -X POST "http://127.0.0.1:$SITE/reset/one-click?token=UNSUBTOKEN-4c1&keep=1")
B4=$(req "http://127.0.0.1:$SITE/api/properties?page=2&sort=price&city=damascus")
echo "   ok=$B1 api404=$B2 reset=$B3 plain-query=$B4"
sleep 1
kill "$CADDY_PID" 2>/dev/null; wait "$CADDY_PID" 2>/dev/null; CADDY_PID=""   # flush

LOG="$TMP/caddy.log"; cp "$LOG" "${KEEP_LOG:-$TMP/keep.log}" 2>/dev/null
# 1. the token must not appear in any line, whatever logger wrote it (also not percent-encoded)
if grep -q "$TOKEN" "$LOG"; then bad "synthetic access token appears in Caddy output ($(grep -c "$TOKEN" "$LOG") lines, loggers: $(grep "$TOKEN" "$LOG" | grep -o '"logger":"[^"]*"' | sort -u | tr '\n' ' '))"; else ok "access token never appears in any Caddy output line"; fi
# 2. error lines were really produced (the test is vacuous otherwise) and are still useful: status, method, path, message
ERR=$(grep -c '"logger":"http.log.error' "$LOG"); [ "$ERR" -gt 0 ] && ok "error lines were produced by the failing requests ($ERR)" || bad "no error line was produced: the test would prove nothing"
grep '"logger":"http.log.error' "$LOG" | grep -q '/hubs/notifications' && grep '"logger":"http.log.error' "$LOG" | grep -q '"msg":"[^"]\+' && ok "error lines keep the path and a message (operationally useful)" || bad "error lines lost the path or the message"
grep '"logger":"http.log.error' "$LOG" | grep -q '"status":502\|"status":503' && ok "error lines keep the status" || bad "error lines lost the status"
# 3. the error-logger lines carry no visitor address (the site ACCESS log is a separate logger and keeps its fields; it is out of scope here)
if grep '"logger":"http.log.error' "$LOG" | grep -q '"remote_ip"\|"remote_port"\|"client_ip"'; then bad "an error line still carries remote_ip/remote_port/client_ip"; else ok "no visitor address in error lines"; fi
# 4. normal query parameters survive in the access log (only access_token is replaced)
grep -q 'city=damascus&page=2&sort=price' "$LOG" && ok "ordinary query parameters are still logged" || bad "ordinary query parameters disappeared from the access log"
grep -q 'access_token=REDACTED' "$LOG" && ok "access_token value is replaced by REDACTED in the access log" || bad "no REDACTED marker found in the access log"
grep '"logger":"http.log.error' "$LOG" | grep -q 'access_token=REDACTED' && ok "the marker is present in an error-logger line itself (not only in the access log)" || bad "no error-logger line carries the REDACTED marker"
# 4b. headers (second review round). Caddy logs ALL request headers; it redacts only Authorization, Cookie, Set-Cookie, Proxy-Authorization by itself.
ERRL="$TMP/errlines.log"; ACCL="$TMP/accesslines.log"
grep '"logger":"http.log.error' "$LOG" > "$ERRL"; grep '"logger":"http.log.access' "$LOG" > "$ACCL"
LEAKED=""; for v in $SECRET_VALUES; do grep -q "$v" "$LOG" && LEAKED="$LEAKED $v"; done
[ -z "$LEAKED" ] && ok "no header secret, cookie, bearer or Referer token appears in any log line (error or access)" || bad "header values leaked:$LEAKED"
grep -q '"Set-Cookie":\["REDACTED"\]' "$LOG" && grep -q '"Proxy-Authorization":\["REDACTED"\]' "$LOG" && ok "(sanity) Set-Cookie (response) and Proxy-Authorization are logged redacted by Caddy itself" || bad "Set-Cookie/Proxy-Authorization were not exercised or not redacted"
grep -q '"Cookie":\["REDACTED"\]' "$LOG" && ok "(sanity) the probe reached the logs: its Cookie header is there, redacted by Caddy itself" || bad "the probe did not reach the logs: the header checks above would prove nothing"
LEAKED=""; for a in $ADDRESS_VALUES; do grep -q "$a" "$ERRL" && LEAKED="$LEAKED $a"; done
[ -z "$LEAKED" ] && ok "no visitor address comes back through X-Forwarded-For, X-Real-Ip, Forwarded or X-Hn-Client-Ip in error lines" || bad "addresses in error lines:$LEAKED"
grep -q 'X-Forwarded-For' "$ERRL" && bad "an error line still has the X-Forwarded-For header key" || ok "the address headers are removed, not just their values"
grep -q '203.0.113.9' "$ACCL" && ok "the ACCESS log still records the forwarded visitor address (kept on purpose for abuse analysis)" || bad "the access log lost the forwarded visitor address"
grep -q '"client_ip"' "$ACCL" && ok "the access log still carries client_ip" || bad "the access log lost client_ip"
grep -q '/auth/reset-password?REDACTED' "$ACCL" && ! grep -q 'reset-password?email' "$LOG" && ok "Referer: origin and path stay, the whole query string is replaced (a reset-password page URL carries a token; the same-origin auth proxy forwards it)" || bad "Referer query not replaced as a whole"
grep -q '/auth/reset-password?REDACTED' "$ERRL" && grep -q 'User-Agent' "$ERRL" && grep -q '"Origin"' "$ERRL" && ok "error lines keep Referer path, User-Agent and Origin (operationally useful)" || bad "error lines lost Referer/User-Agent/Origin"
# a request that did not send a secret header must not get a made-up REDACTED field
PLAIN=$(grep '"logger":"http.log.access' "$LOG" | grep 'city=damascus' | head -1)
[ -n "$PLAIN" ] && ! printf '%s' "$PLAIN" | grep -q 'X-Hn-Edge-Secret\|X-Xsrf-Token\|Referer' && ok "a request without those headers gets no invented redaction field" || bad "redaction invented fields on a plain request"
grep -q '[?&]token=REDACTED' "$ACCL" && grep '"logger":"http.log.error' "$LOG" | grep -q '[?&]token=REDACTED' && ok "a ?token= value (newsletter one-click unsubscribe) is replaced in the access log and in error lines" || bad "?token= is not redacted in both loggers"
# 5. behaviour is unchanged: answers and headers
[ "$B1" = 200 ] && [ "$B2" = 404 ] && [ "$B4" = 200 ] && ok "proxy answers unchanged (200 / 404 / 200)" || bad "proxy answers changed: $B1 $B2 $B4"
[ "$(cat "$TMP/A1")" = 502 ] || [ "$(cat "$TMP/A1")" = 503 ] && ok "a stopped upstream still answers 502/503 ($(cat "$TMP/A1"))" || bad "stopped upstream answer: $(cat "$TMP/A1")"
[ "$FAIL" = 0 ] && echo "ALL PASS" || echo "SOME FAILED"; exit "$FAIL"
