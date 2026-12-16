#!/usr/bin/env bash
#
# Read-only post-deploy verification for the single-VPS deployment
# (PROMPT-cicd-deploy.md §6; runbook — backend/DEPLOY.md §5).
#
#   bash deploy/verify.sh https://barbersearch.example
#
# The anonymous HTTP checks are GET requests from the host: no credentials, no cookies, no
# writes, so they prove what an anonymous visitor can see through Caddy. When Telegram is
# configured (mode from Telegram__UpdateMode), the script delegates to telegram-webhook.sh
# check (Bot API getWebhookInfo; token and secret stay inside that script and are never
# printed). Only key presence is read from the env file to decide whether that check runs.
#
# What is checked:
#   1. /health/live  → 200, retried for up to VERIFY_RETRY_SECONDS (default 60);
#   2. /health/ready → 200, same retry window (the database is reachable);
#   3. Strict-Transport-Security on the API response (UseHsts in Production);
#   4. http://<host>/ → 308, Location: https://… (Caddy's automatic HTTPS redirect);
#   5. /openapi/v1.json and /swagger are not served in Production (anything but 200;
#      404/401 are fine — the document and Swagger UI are mapped only in Development);
#   6. /api/users/me without a token → 401 (the fallback authorization policy is on);
#   7. X-Frame-Options: DENY, Referrer-Policy present, no Server header (Caddy edge);
#   8. when the SPA build is present (/srv/barbersearch/web/index.html): / and a deep
#      client-side route return 200 text/html (history fallback). Without the build this
#      is a warning, not an error: the frontend is deployed by a separate slice.
#   9. when Telegram is configured in ENV_FILE (mode from Telegram__UpdateMode):
#      telegram-webhook.sh check — webhook mode expects the expected URL and a sane pending
#      queue; polling mode expects no webhook URL (token+username only; secret optional).
#      Telegram problems are advisory warnings only: they never affect verify's exit code
#      or failure count. Strict standalone verification is
#      `bash deploy/telegram-webhook.sh check` (webhook mode: optionally `--endpoint`).
#
# Exit code is 0 only when every blocking check passed. Failures are accumulated, not fatal,
# so one run reports everything that is broken; the final line names each failed check.
#
# The base URL may end with a slash (it is stripped) and must not contain a path. The
# plain-HTTP redirect check assumes the host serves HTTP on port 80; set HTTP_PORT when it
# is published elsewhere (local/staging probes only — production is 80/443).
#
# Environment:
#   WEB_ROOT              SPA build directory (default /srv/barbersearch/web)
#   HTTP_PORT             port for the http→https check (default 80)
#   VERIFY_RETRY_SECONDS  retry window for the two health checks (default 60)
#   VERIFY_ENV_FILE       env file used only to decide whether Telegram is configured
#                         (default: .env.production next to this script; ENV_FILE also works)
#
# The env file is never sourced; Telegram values are never printed.

set -uo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

BASE_URL=""
SCHEME=""
HOST=""
HTTP_BASE_URL=""
FAILED_CHECKS=()
CHECK_COUNT=0

WEB_ROOT="${WEB_ROOT:-/srv/barbersearch/web}"
VERIFY_RETRY_SECONDS="${VERIFY_RETRY_SECONDS:-60}"
HTTP_PORT="${HTTP_PORT:-}"
CURL_TIMEOUT_SECONDS="${CURL_TIMEOUT_SECONDS:-10}"
ENV_FILE="${VERIFY_ENV_FILE:-${ENV_FILE:-${SCRIPT_DIR}/.env.production}}"

log() {
	printf '%s verify: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"
}

pass() {
	CHECK_COUNT=$((CHECK_COUNT + 1))
	log "PASS $*"
}

fail() {
	CHECK_COUNT=$((CHECK_COUNT + 1))
	FAILED_CHECKS+=("$1")
	log "FAIL $*"
}

warn() {
	log "WARN $*"
}

die() {
	log "ERROR $*"
	exit 2
}

# --- HTTP helpers -----------------------------------------------------------
# curl is used with --max-time on every request: a hung edge must not hang the release.
# --location is deliberately NOT used: the checks assert on status codes, so a redirect
# must be visible instead of being followed.

http_status() {
	# Prints the 3-digit status; "000" when the connection failed (curl exit code is
	# swallowed on purpose — the caller reports "000" as a failed check).
	curl -sS --max-time "${CURL_TIMEOUT_SECONDS}" -o /dev/null -w '%{http_code}' "$1" 2>/dev/null || true
}

http_status_and_type() {
	# Prints "<status> <content-type>", e.g. "200 text/html; charset=utf-8".
	curl -sS --max-time "${CURL_TIMEOUT_SECONDS}" -o /dev/null -w '%{http_code} %{content_type}' "$1" 2>/dev/null || true
}

http_headers() {
	# Prints the response header block, CRs stripped for easy matching.
	curl -sS --max-time "${CURL_TIMEOUT_SECONDS}" -o /dev/null -D - "$1" 2>/dev/null | tr -d '\r' || true
}

http_body() {
	curl -sS --max-time "${CURL_TIMEOUT_SECONDS}" "$1" 2>/dev/null || true
}

# Case-insensitive lookup in a captured header block. Prints the trimmed value and returns
# 0; returns 1 when the header is absent. Kept as a function so the parsing can be tested
# against a canned header block without a live host.
header_value() {
	local headers="$1" name line
	name="${2,,}"
	while IFS= read -r line; do
		line="${line%$'\r'}"
		[[ "${line,,}" == "${name}:"* ]] || continue
		line="${line#*:}"
		line="${line#"${line%%[![:space:]]*}"}"
		line="${line%"${line##*[![:space:]]}"}"
		printf '%s' "${line}"
		return 0
	done <<<"${headers}"
	return 1
}

# Reads KEY=value from the env file without sourcing it (the file holds secrets and is not a
# shell script). Used only to decide whether Telegram is configured; values are never
# printed here. The LAST occurrence wins, matching compose; CRLF and matching quotes are
# tolerated.
read_env_value() {
	local key="$1" value="" line
	while IFS= read -r line || [[ -n "${line}" ]]; do
		line="${line%$'\r'}"
		[[ "${line}" == "${key}="* ]] || continue
		value="${line#"${key}="}"
	done <"${ENV_FILE}"
	if [[ "${value}" == \"*\" && "${value}" == *\" ]] || [[ "${value}" == \'*\' && "${value}" == *\' ]]; then
		value="${value:1:${#value}-2}"
	fi
	printf '%s' "${value}"
}

# Parses the base URL into SCHEME/HOST/HTTP_BASE_URL, stripping trailing slashes.
# Rejects anything with a path, query or fragment.
parse_base_url() {
	local raw="${1:-}"
	while [[ "${raw}" == */ ]]; do
		raw="${raw%/}"
	done
	if [[ ! "${raw}" =~ ^(https?)://([^/?#]+)$ ]]; then
		return 1
	fi
	SCHEME="${BASH_REMATCH[1]}"
	local hostport="${BASH_REMATCH[2]}"
	HOST="${hostport%%:*}"
	[[ -n "${HOST}" ]] || return 1
	BASE_URL="${raw}"
	if [[ "${SCHEME}" == "https" ]]; then
		HTTP_BASE_URL="http://${HOST}${HTTP_PORT:+:${HTTP_PORT}}"
	else
		HTTP_BASE_URL="${raw}"
	fi
	return 0
}

# --- Checks -----------------------------------------------------------------

wait_for_health() {
	# name, url: retries GET until 200 or the window expires.
	local name="$1" url="$2" deadline status
	deadline=$((SECONDS + VERIFY_RETRY_SECONDS))
	while :; do
		status="$(http_status "${url}")"
		if [[ "${status}" == "200" ]]; then
			pass "${name} — ${url} → 200"
			return 0
		fi
		if ((SECONDS >= deadline)); then
			fail "${name} — ${url} → ${status:-000} (no 200 within ${VERIFY_RETRY_SECONDS}s)"
			return 1
		fi
		sleep 3
	done
}

check_hsts() {
	local headers value
	headers="$(http_headers "${BASE_URL}/health/live")"
	if value="$(header_value "${headers}" strict-transport-security)" && [[ -n "${value}" ]]; then
		if [[ "${value,,}" == *"max-age="* ]]; then
			pass "hsts — Strict-Transport-Security: ${value}"
		else
			fail "hsts — Strict-Transport-Security has no max-age: ${value}"
		fi
	else
		fail "hsts — Strict-Transport-Security missing on /health/live"
	fi
}

check_http_redirect() {
	local status location
	status="$(http_status "${HTTP_BASE_URL}/")"
	location="$(header_value "$(http_headers "${HTTP_BASE_URL}/")" location || true)"
	if [[ "${status}" != "308" ]]; then
		fail "http-redirect — ${HTTP_BASE_URL}/ → ${status:-000} (expected 308)"
		return 0
	fi
	if [[ "${location}" != https://* ]]; then
		fail "http-redirect — ${HTTP_BASE_URL}/ → 308 but Location is not HTTPS: ${location:-<missing>}"
		return 0
	fi
	pass "http-redirect — ${HTTP_BASE_URL}/ → 308 ${location}"
}

check_openapi_not_public() {
	local status
	status="$(http_status "${BASE_URL}/openapi/v1.json")"
	if [[ "${status}" == "200" ]]; then
		fail "openapi — /openapi/v1.json → 200; the OpenAPI document is public in Production"
	elif [[ "${status}" == "000" ]]; then
		fail "openapi — /openapi/v1.json unreachable (curl could not connect)"
	else
		pass "openapi — /openapi/v1.json → ${status} (not served)"
	fi
}

check_swagger_not_public() {
	local status body
	status="$(http_status "${BASE_URL}/swagger")"
	case "${status}" in
	000)
		fail "swagger — /swagger unreachable (curl could not connect)"
		;;
	200)
		# /swagger is not proxied to the API (Caddy sends /api, /health and /openapi to
		# the backend); with a SPA deployed the history fallback answers it with
		# index.html. That is not Swagger UI, so distinguish by content instead of
		# failing a healthy deploy: a body mentioning Swagger/OpenAPI is exposure, a
		# plain HTML shell without those markers is the SPA.
		body="$(http_body "${BASE_URL}/swagger")"
		if grep -qiE 'swagger|openapi' <<<"${body}"; then
			fail "swagger — /swagger → 200 and the body looks like Swagger UI/OpenAPI"
		elif grep -qi '<html' <<<"${body}"; then
			pass "swagger — /swagger → 200 is the SPA history fallback (index.html, no Swagger markers); the API does not expose Swagger UI"
		else
			fail "swagger — /swagger → 200 with an unrecognised body; treat it as exposed"
		fi
		;;
	*)
		pass "swagger — /swagger → ${status} (not served)"
		;;
	esac
}

check_auth_required() {
	local status
	status="$(http_status "${BASE_URL}/api/users/me")"
	if [[ "${status}" == "401" ]]; then
		pass "auth — /api/users/me without a token → 401"
	elif [[ "${status}" == "000" ]]; then
		fail "auth — /api/users/me unreachable (curl could not connect)"
	else
		fail "auth — /api/users/me without a token → ${status} (expected 401)"
	fi
}

check_security_headers() {
	local root_headers api_headers value

	root_headers="$(http_headers "${BASE_URL}/")"
	api_headers="$(http_headers "${BASE_URL}/health/live")"

	# X-Frame-Options: DENY — set by Caddy for everything it serves or proxies.
	if value="$(header_value "${root_headers}" x-frame-options)" && [[ "${value^^}" == "DENY" ]]; then
		pass "x-frame-options — DENY"
	else
		fail "x-frame-options — expected DENY, got: ${value:-<missing>}"
	fi

	if value="$(header_value "${root_headers}" referrer-policy)" && [[ -n "${value}" ]]; then
		pass "referrer-policy — ${value}"
	else
		fail "referrer-policy — header missing"
	fi

	# No Server header on the edge response, and none leaking from Kestrel through the
	# proxy (Caddy strips it with `-Server` in deploy/Caddyfile).
	if value="$(header_value "${root_headers}" server)"; then
		fail "server-header — Server header leaked: ${value}"
	elif value="$(header_value "${api_headers}" server)"; then
		fail "server-header — Server header leaked from the API: ${value}"
	else
		pass "server-header — absent"
	fi
}

check_spa() {
	local index="${WEB_ROOT}/index.html" code type

	if [[ ! -f "${index}" ]]; then
		warn "spa — ${index} does not exist; skipping SPA checks (the frontend is deployed by a separate slice)"
		return 0
	fi

	read -r code type <<<"$(http_status_and_type "${BASE_URL}/")"
	if [[ "${code}" == "200" && "${type,,}" == text/html* ]]; then
		pass "spa — / → 200 ${type}"
	else
		fail "spa — / → ${code:-000} ${type:-<no content-type>} (expected 200 text/html)"
	fi

	# A deep client-side route must fall back to index.html, otherwise a refresh on
	# /cabinet (or any SPA route) returns 404.
	read -r code type <<<"$(http_status_and_type "${BASE_URL}/some/deep/route")"
	if [[ "${code}" == "200" && "${type,,}" == text/html* ]]; then
		pass "spa — /some/deep/route → 200 ${type} (history fallback)"
	else
		fail "spa — /some/deep/route → ${code:-000} ${type:-<no content-type>} (expected 200 text/html)"
	fi
}

check_telegram_webhook() {
	local token username secret update_mode
	local token_set=0 username_set=0 secret_set=0
	local -a missing=()

	if [[ ! -r "${ENV_FILE}" ]]; then
		warn "telegram — ${ENV_FILE} is not readable; skipping Telegram checks"
		return 0
	fi

	update_mode="$(read_env_value Telegram__UpdateMode)"
	if [[ -z "${update_mode}" ]]; then
		update_mode="webhook"
	else
		update_mode="${update_mode,,}"
	fi
	case "${update_mode}" in
	webhook | polling) ;;
	*)
		warn "telegram — invalid Telegram__UpdateMode in ${ENV_FILE}; expected webhook or polling (non-blocking)"
		return 0
		;;
	esac

	token="$(read_env_value Telegram__BotToken)"
	username="$(read_env_value Telegram__BotUsername)"
	secret="$(read_env_value Telegram__WebhookSecret)"

	if [[ -n "${token//[[:space:]]/}" ]]; then
		token_set=1
	fi
	if [[ -n "${username//[[:space:]]/}" ]]; then
		username_set=1
	fi
	if [[ -n "${secret//[[:space:]]/}" ]]; then
		secret_set=1
	fi

	if [[ "${update_mode}" == "webhook" ]]; then
		if (( token_set + username_set + secret_set == 0 )); then
			log "SKIP telegram — not configured (Telegram__BotToken/Telegram__BotUsername/Telegram__WebhookSecret are empty)"
			return 0
		fi

		if (( token_set + username_set + secret_set < 3 )); then
			(( token_set )) || missing+=("Telegram__BotToken")
			(( username_set )) || missing+=("Telegram__BotUsername")
			(( secret_set )) || missing+=("Telegram__WebhookSecret")
			warn "telegram — partially configured in ${ENV_FILE}; missing: ${missing[*]} (non-blocking; strict check: bash deploy/telegram-webhook.sh check)"
			return 0
		fi
	else
		if (( token_set + username_set == 0 )); then
			log "SKIP telegram — polling not configured (Telegram__BotToken/Telegram__BotUsername are empty)"
			return 0
		fi

		if (( token_set + username_set < 2 )); then
			(( token_set )) || missing+=("Telegram__BotToken")
			(( username_set )) || missing+=("Telegram__BotUsername")
			warn "telegram — polling partially configured in ${ENV_FILE}; missing: ${missing[*]} (non-blocking; strict check: bash deploy/telegram-webhook.sh check)"
			return 0
		fi
	fi

	if [[ ! -f "${SCRIPT_DIR}/telegram-webhook.sh" ]]; then
		warn "telegram — helper script not found: ${SCRIPT_DIR}/telegram-webhook.sh (non-blocking)"
		return 0
	fi

	local mode_label="webhook"
	if [[ "${update_mode}" == "polling" ]]; then
		mode_label="polling"
	fi

	local output line
	if output="$(bash "${SCRIPT_DIR}/telegram-webhook.sh" check "${ENV_FILE}" 2>&1)"; then
		log "telegram — ${mode_label} OK (advisory; strict check: bash deploy/telegram-webhook.sh check)"
		while IFS= read -r line; do
			case "${line}" in
			*WARN*) warn "telegram — ${line}" ;;
			esac
		done <<<"${output}"
	else
		warn "telegram — ${mode_label} check failed (non-blocking; strict check: bash deploy/telegram-webhook.sh check)"
		while IFS= read -r line; do
			if [[ -n "${line}" ]]; then
				warn "telegram — ${line}"
			fi
		done <<<"${output}"
	fi
}

main() {
	if [[ $# -ne 1 ]]; then
		die "usage: verify.sh https://HOST[:PORT] (exactly one argument, no path)"
	fi

	if ! parse_base_url "$1"; then
		die "invalid base URL '${1}': expected https://HOST[:PORT] without a path"
	fi

	if [[ "${SCHEME}" != "https" ]]; then
		warn "base URL is not https; production must be verified over TLS, so the HSTS and redirect checks will likely fail"
	fi

	log "verifying ${BASE_URL} (anonymous HTTP checks: GET only, no credentials, no cookies)"

	wait_for_health "health/live" "${BASE_URL}/health/live"
	wait_for_health "health/ready" "${BASE_URL}/health/ready"
	check_hsts
	check_http_redirect
	check_openapi_not_public
	check_swagger_not_public
	check_auth_required
	check_security_headers
	check_spa
	check_telegram_webhook

	if (( ${#FAILED_CHECKS[@]} > 0 )); then
		log "FAILED: ${#FAILED_CHECKS[@]} of ${CHECK_COUNT} check(s) failed: ${FAILED_CHECKS[*]}"
		exit 1
	fi

	log "OK: all ${CHECK_COUNT} checks passed"
	exit 0
}

# Sourcing the file (tests, ad-hoc header parsing) must not hit the network.
if [[ "${BASH_SOURCE[0]}" == "${0}" ]]; then
	main "$@"
fi
