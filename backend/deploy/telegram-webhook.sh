#!/usr/bin/env bash
#
# Telegram webhook registration and verification for the single-VPS deployment
# (runbook — backend/DEPLOY.md §4.8).
#
# Usage (ENV_FILE defaults to the .env.production next to this script):
#   bash deploy/telegram-webhook.sh [register|check] [ENV_FILE] [--endpoint]
#   ENV_FILE=/path/to/.env.production bash deploy/telegram-webhook.sh check
#
# register (default):
#   * reads DOMAIN, Telegram__BotToken, Telegram__BotUsername, Telegram__WebhookSecret,
#     optional Telegram__UpdateMode and Telegram__ApiIpAddress from ENV_FILE without
#     sourcing it (the file is not a shell script and holds secrets);
#   * webhook mode (default): Token, Username and WebhookSecret are required; all three
#     empty -> "skipped/disabled", exit 0; partially configured -> error naming the missing
#     keys, exit 1; calls Bot API setWebhook with url=https://$DOMAIN/api/telegram/webhook
#     and secret_token; repeating it on every release with the same values is idempotent;
#   * polling mode: Token and Username are required (WebhookSecret is optional); both empty
#     -> "skipped/disabled", exit 0; partially configured -> error naming the missing keys,
#     exit 1; calls Bot API deleteWebhook (idempotent) so the app can use getUpdates.
#
# check:
#   * webhook mode: calls getWebhookInfo and asserts the expected URL and a
#     pending_update_count <= TELEGRAM_PENDING_MAX (default 100); a non-empty
#     last_error_message is a warning (Telegram retains historical webhook errors);
#   * polling mode: calls getWebhookInfo and passes only when no webhook URL is set;
#   * Telegram disabled -> skip, exit 0; network/API failures -> error, exit 1;
#   * --endpoint additionally probes https://$DOMAIN/api/telegram/webhook: no secret -> 403,
#     wrong secret -> 403, configured secret -> 200 (an empty JSON update; no state change);
#     it is only valid in webhook mode.
#
# Optional Telegram__UpdateMode: "webhook" (default when absent/empty) or "polling"
# (case-insensitive); any other value is a config error. Polling mode needs no inbound
# webhook: the app calls deleteWebhook on startup and uses getUpdates over outbound HTTPS.
#
# Optional Telegram__ApiIpAddress (IPv4/IPv6 literal): when non-empty, Bot API connections
# go to that IP via curl `resolve`, while the URL host stays in the request for Host/SNI and
# TLS verification. Empty means normal DNS. Both register and check use the pin; the public
# endpoint probe (--endpoint) does not. With TELEGRAM_API_BASE overridden for tests/staging,
# the resolve host and port are derived from that URL.
#
# Secrets: the token and the webhook secret never appear in curl command-line arguments and
# are never printed. The request config (token in the Bot API URL, secret in the form/header)
# is passed to `curl --config -` through stdin, not written to disk, so it is not visible in
# `ps`; curl/Telegram diagnostics are redacted before logging. ENV_FILE is parsed with a
# `while read` loop only — it is never sourced or eval'ed.
#
# Exit codes: 0 ok or intentionally skipped (Telegram off); 1 config/registration/
# verification/network failure; 2 usage error.
#
# Environment:
#   ENV_FILE               production env file (a positional argument wins)
#   TELEGRAM_API_BASE      Bot API origin; default https://api.telegram.org (staging/tests)
#   TELEGRAM_PENDING_MAX   max accepted pending_update_count in check mode (default 100)
#   CURL_TIMEOUT_SECONDS   per-request timeout (default 15)

set -Eeuo pipefail
umask 077

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

ACTION="register"
ENV_FILE_ARG=""
CHECK_ENDPOINT=0
UPDATE_MODE="webhook"

ENV_FILE="${ENV_FILE:-}"
DOMAIN=""
BOT_TOKEN=""
BOT_USERNAME=""
WEBHOOK_SECRET=""
TELEGRAM_API_IP=""
API_RESOLVE=""
WEBHOOK_URL=""
TELEGRAM_API_BASE="${TELEGRAM_API_BASE:-https://api.telegram.org}"
CURL_TIMEOUT_SECONDS="${CURL_TIMEOUT_SECONDS:-15}"
TELEGRAM_PENDING_MAX="${TELEGRAM_PENDING_MAX:-100}"
TMP_DIR=""
API_RESPONSE=""
ENDPOINT_STATUS=""

# Remove secrets even from diagnostics that come from curl or the Bot API. The token and
# secret are validated to a safe alphabet before any request; quoting the pattern keeps the
# substitution literal.
redact() {
	local text="$1"
	if [[ -n "${BOT_TOKEN}" ]]; then
		text="${text//"${BOT_TOKEN}"/[redacted]}"
	fi
	local encoded_token="${BOT_TOKEN/:/%3A}"
	if [[ -n "${encoded_token}" && "${encoded_token}" != "${BOT_TOKEN}" ]]; then
		text="${text//"${encoded_token}"/[redacted]}"
	fi
	if [[ -n "${WEBHOOK_SECRET}" ]]; then
		text="${text//"${WEBHOOK_SECRET}"/[redacted]}"
	fi
	printf '%s' "${text}"
}

log() {
	printf '%s telegram-webhook: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$(redact "$*")"
}

die() {
	log "ERROR: $*"
	exit 1
}

usage() {
	cat >&2 <<'EOF'
Usage: telegram-webhook.sh [register|check] [ENV_FILE] [--endpoint]

  register   default action; webhook mode: setWebhook; polling mode: deleteWebhook
  check      webhook mode: expected URL and sane pending queue; polling mode: webhook absent
  --endpoint with check in webhook mode: also probe the public endpoint (403 without/wrong
             secret, 200 with the configured secret); rejected in polling mode

ENV_FILE defaults to .env.production next to this script and can also be set through the
ENV_FILE environment variable. Exit codes: 0 ok/skipped, 1 failure, 2 usage.
EOF
}

usage_error() {
	if [[ $# -gt 0 ]]; then
		printf 'telegram-webhook: %s\n' "$*" >&2
	fi
	usage
	exit 2
}

cleanup() {
	if [[ -n "${TMP_DIR}" ]]; then
		rm -rf -- "${TMP_DIR}" 2>/dev/null || true
	fi
}
trap cleanup EXIT

parse_args() {
	local arg
	while [[ $# -gt 0 ]]; do
		arg="$1"
		case "${arg}" in
		register | check)
			ACTION="${arg}"
			shift
			;;
		--endpoint)
			CHECK_ENDPOINT=1
			shift
			;;
		--env-file)
			[[ $# -ge 2 ]] || usage_error
			ENV_FILE_ARG="$2"
			shift 2
			;;
		--env-file=*)
			ENV_FILE_ARG="${arg#*=}"
			shift
			;;
		-h | --help)
			usage
			exit 0
			;;
		--)
			shift
			[[ $# -eq 0 ]] || ENV_FILE_ARG="$1"
			[[ $# -le 1 ]] || usage_error
			break
			;;
		-*)
			usage_error
			;;
		*)
			if [[ -n "${ENV_FILE_ARG}" ]]; then
				usage_error
			fi
			ENV_FILE_ARG="${arg}"
			shift
			;;
		esac
	done

	ENV_FILE="${ENV_FILE_ARG:-${ENV_FILE:-${SCRIPT_DIR}/.env.production}}"
	if (( CHECK_ENDPOINT == 1 )) && [[ "${ACTION}" != "check" ]]; then
		usage_error
	fi
}

# Reads KEY=value from the env file without sourcing it. The LAST occurrence wins, as with
# compose; matching quotes are stripped and CRLF is tolerated. Comments cannot match because
# the key must start at the beginning of the line.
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

is_valid_ipv4() {
	local ip="$1" octet
	[[ "${ip}" =~ ^([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})$ ]] || return 1
	local -a octets=("${BASH_REMATCH[1]}" "${BASH_REMATCH[2]}" "${BASH_REMATCH[3]}" "${BASH_REMATCH[4]}")
	for octet in "${octets[@]}"; do
		[[ "${octet}" == "0" || "${octet}" != 0* ]] || return 1
		(( 10#${octet} <= 255 )) || return 1
	done
	return 0
}

is_valid_ipv6() {
	local ip="$1" hex='[0-9A-Fa-f]{1,4}'
	[[ -n "${ip}" ]] || return 1
	[[ "${ip}" != *"%"* ]] || return 1
	if [[ "${ip}" == *.* ]]; then
		[[ "${ip}" == *:* ]] || return 1
		local v4="${ip##*:}"
		is_valid_ipv4 "${v4}" || return 1
		# An embedded IPv4 tail stands for two 16-bit groups.
		ip="${ip%:*}:0:0"
	fi
	[[ "${ip}" =~ ^[0-9A-Fa-f:]+$ ]] || return 1
	[[ "${ip}" =~ ^(${hex}:){7}${hex}$ ]] && return 0
	[[ "${ip}" =~ ^(${hex}:){1,7}:$ ]] && return 0
	[[ "${ip}" =~ ^(${hex}:){1,6}:${hex}$ ]] && return 0
	[[ "${ip}" =~ ^(${hex}:){1,5}(:${hex}){1,2}$ ]] && return 0
	[[ "${ip}" =~ ^(${hex}:){1,4}(:${hex}){1,3}$ ]] && return 0
	[[ "${ip}" =~ ^(${hex}:){1,3}(:${hex}){1,4}$ ]] && return 0
	[[ "${ip}" =~ ^(${hex}:){1,2}(:${hex}){1,5}$ ]] && return 0
	[[ "${ip}" =~ ^${hex}:((:${hex}){1,6})$ ]] && return 0
	[[ "${ip}" =~ ^:((:${hex}){1,7}|:)$ ]] && return 0
	return 1
}

load_config() {
	[[ -r "${ENV_FILE}" ]] || die "env file not readable: ${ENV_FILE}"

	DOMAIN="$(read_env_value DOMAIN)"
	BOT_TOKEN="$(read_env_value Telegram__BotToken)"
	BOT_USERNAME="$(read_env_value Telegram__BotUsername)"
	WEBHOOK_SECRET="$(read_env_value Telegram__WebhookSecret)"
	TELEGRAM_API_IP="$(read_env_value Telegram__ApiIpAddress)"
	API_RESOLVE=""

	local raw_update_mode
	raw_update_mode="$(read_env_value Telegram__UpdateMode)"
	if [[ -z "${raw_update_mode}" ]]; then
		UPDATE_MODE="webhook"
	else
		UPDATE_MODE="${raw_update_mode,,}"
		case "${UPDATE_MODE}" in
		webhook | polling) ;;
		*) die "Telegram__UpdateMode must be 'webhook' or 'polling' (value not shown)" ;;
		esac
	fi

	if (( CHECK_ENDPOINT == 1 )) && [[ "${UPDATE_MODE}" == "polling" ]]; then
		usage_error "--endpoint is only available with Telegram__UpdateMode=webhook (polling has no webhook endpoint to check)"
	fi

	if [[ -n "${TELEGRAM_API_IP}" ]]; then
		if ! is_valid_ipv4 "${TELEGRAM_API_IP}" && ! is_valid_ipv6 "${TELEGRAM_API_IP}"; then
			die "Telegram__ApiIpAddress must be an IPv4 or IPv6 literal without brackets (value not shown)"
		fi
	fi

	local token_set=0 username_set=0 secret_set=0
	local -a missing=()
	if [[ -n "${BOT_TOKEN//[[:space:]]/}" ]]; then token_set=1; fi
	if [[ -n "${BOT_USERNAME//[[:space:]]/}" ]]; then username_set=1; fi
	if [[ -n "${WEBHOOK_SECRET//[[:space:]]/}" ]]; then secret_set=1; fi

	if [[ "${UPDATE_MODE}" == "webhook" ]]; then
		if (( token_set + username_set + secret_set == 0 )); then
			log "Telegram is not configured (Telegram__BotToken, Telegram__BotUsername, Telegram__WebhookSecret are all empty) — skipped/disabled"
			exit 0
		fi

		if (( token_set + username_set + secret_set < 3 )); then
			(( token_set )) || missing+=("Telegram__BotToken")
			(( username_set )) || missing+=("Telegram__BotUsername")
			(( secret_set )) || missing+=("Telegram__WebhookSecret")
			die "Telegram is partially configured; missing: ${missing[*]} (set all three Telegram__* keys or leave all three empty)"
		fi
	else
		if (( token_set + username_set == 0 )); then
			log "Telegram polling is not configured (Telegram__BotToken and Telegram__BotUsername are empty) — skipped/disabled"
			exit 0
		fi

		if (( token_set + username_set < 2 )); then
			(( token_set )) || missing+=("Telegram__BotToken")
			(( username_set )) || missing+=("Telegram__BotUsername")
			die "Telegram is partially configured for polling mode; missing: ${missing[*]} (set Telegram__BotToken and Telegram__BotUsername together)"
		fi
	fi

	if [[ "${UPDATE_MODE}" == "webhook" ]]; then
		[[ -n "${DOMAIN}" ]] || die "DOMAIN is not set in ${ENV_FILE}"
		[[ "${DOMAIN}" != *[[:space:]]* ]] || die "DOMAIN contains whitespace"
		[[ "${DOMAIN}" != *"://"* && "${DOMAIN}" != */* ]] || die "DOMAIN must be a bare host name without scheme or path"
		[[ "${DOMAIN}" =~ ^[A-Za-z0-9.-]+(:[0-9]{1,5})?$ ]] || die "DOMAIN has unexpected characters"
	fi

	[[ "${BOT_TOKEN}" != *[[:space:]]* ]] || die "Telegram__BotToken contains whitespace"
	[[ "${BOT_TOKEN}" != *CHANGE_ME* ]] || die "Telegram__BotToken still contains a CHANGE_ME placeholder"
	[[ "${BOT_TOKEN}" =~ ^[A-Za-z0-9:._-]+$ ]] || die "Telegram__BotToken has unexpected characters (value not shown)"

	[[ "${BOT_USERNAME}" != *[[:space:]]* ]] || die "Telegram__BotUsername contains whitespace"
	[[ "${BOT_USERNAME}" != *CHANGE_ME* ]] || die "Telegram__BotUsername still contains a CHANGE_ME placeholder"

	if [[ "${UPDATE_MODE}" == "webhook" ]]; then
		[[ "${WEBHOOK_SECRET}" != *CHANGE_ME* ]] || die "Telegram__WebhookSecret still contains a CHANGE_ME placeholder"
		[[ "${WEBHOOK_SECRET}" =~ ^[A-Za-z0-9_-]{1,256}$ ]] || die "Telegram__WebhookSecret must be 1-256 characters from [A-Za-z0-9_-] (Telegram Bot API requirement; value not shown)"
	fi

	[[ "${TELEGRAM_API_BASE}" =~ ^https?://[^[:space:]\"\\]+$ ]] || die "TELEGRAM_API_BASE must be an http(s) URL without whitespace or quotes"
	TELEGRAM_API_BASE="${TELEGRAM_API_BASE%/}"

	if [[ -n "${TELEGRAM_API_IP}" ]]; then
		local api_scheme api_host api_port api_address
		if [[ "${TELEGRAM_API_BASE}" =~ ^(https?)://(\[[^]]+\]|[^/:]+)(:([0-9]+))?(/.*)?$ ]]; then
			api_scheme="${BASH_REMATCH[1]}"
			api_host="${BASH_REMATCH[2]}"
			api_port="${BASH_REMATCH[4]:-}"
		else
			die "cannot derive the Bot API host and port from TELEGRAM_API_BASE (value not shown)"
		fi
		if [[ -z "${api_port}" ]]; then
			if [[ "${api_scheme}" == "https" ]]; then
				api_port=443
			else
				api_port=80
			fi
		fi
		if [[ ! "${api_port}" =~ ^[0-9]+$ ]] || (( 10#${api_port} < 1 || 10#${api_port} > 65535 )); then
			die "TELEGRAM_API_BASE has an invalid port (value not shown)"
		fi
		if [[ "${TELEGRAM_API_IP}" == *:* ]]; then
			api_address="[${TELEGRAM_API_IP}]"
		else
			api_address="${TELEGRAM_API_IP}"
		fi
		API_RESOLVE="${api_host}:${api_port}:${api_address}"
	fi

	[[ "${CURL_TIMEOUT_SECONDS}" =~ ^[1-9][0-9]*$ ]] || die "CURL_TIMEOUT_SECONDS must be a positive integer"
	[[ "${TELEGRAM_PENDING_MAX}" =~ ^[0-9]+$ ]] || die "TELEGRAM_PENDING_MAX must be a non-negative integer"

	if [[ "${UPDATE_MODE}" == "webhook" ]]; then
		WEBHOOK_URL="https://${DOMAIN}/api/telegram/webhook"
	else
		WEBHOOK_URL=""
	fi
}

ensure_tmp_dir() {
	if [[ -z "${TMP_DIR}" ]]; then
		TMP_DIR="$(mktemp -d "${TMPDIR:-/tmp}/barbersearch-telegram.XXXXXX")" || die "cannot create a temporary directory"
		chmod 700 "${TMP_DIR}" 2>/dev/null || true
	fi
}

json_unescape() {
	printf '%s' "$1" | sed -e 's#\\/#/#g' -e 's/\\"/"/g'
}

json_ok() {
	[[ "$1" =~ \"ok\"[[:space:]]*:[[:space:]]*true ]]
}

json_string() {
	local json="$1" key="$2"
	if [[ "${json}" =~ \"${key}\"[[:space:]]*:[[:space:]]*\"([^\"]*)\" ]]; then
		json_unescape "${BASH_REMATCH[1]}"
		return 0
	fi
	return 1
}

telegram_api_error() {
	local response="$1" action="$2" code="" description=""
	if [[ "${response}" =~ \"error_code\"[[:space:]]*:[[:space:]]*([0-9]+) ]]; then
		code="${BASH_REMATCH[1]}"
	fi
	if [[ "${response}" =~ \"description\"[[:space:]]*:[[:space:]]*\"([^\"]*)\" ]]; then
		description="$(json_unescape "${BASH_REMATCH[1]}")"
	fi
	if [[ -n "${code}" && -n "${description}" ]]; then
		die "Telegram Bot API ${action} failed (error_code ${code}): ${description}"
	elif [[ -n "${code}" ]]; then
		die "Telegram Bot API ${action} failed (error_code ${code})"
	elif [[ -n "${description}" ]]; then
		die "Telegram Bot API ${action} failed: ${description}"
	else
		die "Telegram Bot API ${action} failed: unexpected response (body redacted)"
	fi
}

# Runs one Bot API method. The method URL (which contains the token) and form fields are
# passed to curl as a config on stdin, never through argv. The response is kept in a
# mode-600 temp file and only parsed fields are ever logged.
telegram_api_request() {
	local method="$1"
	shift
	ensure_tmp_dir
	local response_file="${TMP_DIR}/response"
	local error_file="${TMP_DIR}/curl-error"
	local rc=0 err=""
	local -a config=(
		"silent"
		"show-error"
		"connect-timeout = 5"
		"max-time = ${CURL_TIMEOUT_SECONDS}"
		"url = \"${TELEGRAM_API_BASE}/bot${BOT_TOKEN}/${method}\""
	)
	# Optional pin: connect to the configured IP while keeping the URL host for Host/SNI
	# and TLS. Only Bot API requests get this; the public endpoint probe never does.
	if [[ -n "${API_RESOLVE}" ]]; then
		config+=("resolve = \"${API_RESOLVE}\"")
	fi
	config+=("$@")

	printf '%s\n' "${config[@]}" | curl --config - >"${response_file}" 2>"${error_file}" || rc=$?
	if (( rc != 0 )); then
		if [[ -s "${error_file}" ]]; then err="$(<"${error_file}")"; fi
		die "Telegram Bot API ${method} request failed (curl exit ${rc})${err:+: ${err}}"
	fi

	API_RESPONSE="$(<"${response_file}")"
}

register_webhook() {
	if [[ "${UPDATE_MODE}" == "polling" ]]; then
		telegram_api_request deleteWebhook
		if ! json_ok "${API_RESPONSE}"; then
			telegram_api_error "${API_RESPONSE}" deleteWebhook
		fi
		log "polling mode: webhook removed (deleteWebhook); the application uses getUpdates and needs no inbound webhook"
		return 0
	fi

	# `data-urlencode` is the curl-config form of --data-urlencode. Both fields are form
	# encoded by curl; the secret never appears in argv.
	telegram_api_request setWebhook \
		"data-urlencode = \"url=${WEBHOOK_URL}\"" \
		"data-urlencode = \"secret_token=${WEBHOOK_SECRET}\""

	if ! json_ok "${API_RESPONSE}"; then
		telegram_api_error "${API_RESPONSE}" setWebhook
	fi

	log "webhook registered: ${WEBHOOK_URL} (secret header configured; value not shown)"
}

check_webhook() {
	telegram_api_request getWebhookInfo

	local response="${API_RESPONSE}" actual_url="" last_error="" last_error_date="" last_error_state="none" pending=""
	if ! json_ok "${response}"; then
		telegram_api_error "${response}" getWebhookInfo
	fi

	if [[ "${UPDATE_MODE}" == "polling" ]]; then
		if ! actual_url="$(json_string "${response}" url)"; then
			actual_url=""
		fi
		if [[ -n "${actual_url}" ]]; then
			die "polling mode expects no webhook, but getWebhookInfo reports '${actual_url}'; run this script's register action (deleteWebhook)"
		fi
		log "polling mode check OK: no webhook URL is registered"
		return 0
	fi

	if ! actual_url="$(json_string "${response}" url)"; then
		die "getWebhookInfo returned no webhook URL"
	fi
	if [[ "${actual_url}" != "${WEBHOOK_URL}" ]]; then
		die "webhook URL is '${actual_url:-<empty>}' but expected '${WEBHOOK_URL}'; run this script's register action"
	fi

	# Telegram retains historical last_error_message/last_error_date values. A stale error
	# is useful diagnostics but must not fail the check when the URL and pending queue are
	# healthy.
	if [[ "${response}" =~ \"last_error_date\"[[:space:]]*:[[:space:]]*([0-9]+) ]]; then
		last_error_date="${BASH_REMATCH[1]}"
	fi
	if [[ "${response}" =~ \"last_error_message\"[[:space:]]*:[[:space:]]*\"([^\"]*)\" ]]; then
		last_error="$(json_unescape "${BASH_REMATCH[1]}")"
	fi
	if [[ -n "${last_error}" ]]; then
		last_error_state="present (warning)"
		log "WARN: Telegram reports a historical webhook delivery error${last_error_date:+ (last_error_date=${last_error_date})}: ${last_error} (non-fatal; URL and pending queue are still checked)"
	fi

	if [[ "${response}" =~ \"pending_update_count\"[[:space:]]*:[[:space:]]*([0-9]+) ]]; then
		pending="${BASH_REMATCH[1]}"
	else
		die "getWebhookInfo response has no pending_update_count"
	fi
	if (( 10#${pending} > TELEGRAM_PENDING_MAX )); then
		die "webhook has ${pending} pending updates (limit ${TELEGRAM_PENDING_MAX}); inspect the API endpoint and last_error_message"
	fi

	log "webhook OK: ${WEBHOOK_URL} (pending=${pending}, last_error_message=${last_error_state})"

	if (( CHECK_ENDPOINT == 1 )); then
		check_endpoint
	fi
}

probe_endpoint() {
	local secret_header="$1"
	ensure_tmp_dir
	local error_file="${TMP_DIR}/curl-error"
	local rc=0 err=""
	local -a config=(
		"silent"
		"show-error"
		"connect-timeout = 5"
		"max-time = ${CURL_TIMEOUT_SECONDS}"
		"request = \"POST\""
		"url = \"${WEBHOOK_URL}\""
		"output = \"/dev/null\""
		"write-out = \"%{http_code}\""
		"header = \"Content-Type: application/json\""
		"data = \"{}\""
	)
	if [[ -n "${secret_header}" ]]; then
		config+=("header = \"X-Telegram-Bot-Api-Secret-Token: ${secret_header}\"")
	fi

	ENDPOINT_STATUS="$(printf '%s\n' "${config[@]}" | curl --config - 2>"${error_file}")" || rc=$?
	if (( rc != 0 )); then
		if [[ -s "${error_file}" ]]; then err="$(<"${error_file}")"; fi
		die "API endpoint probe ${WEBHOOK_URL} failed (curl exit ${rc})${err:+: ${err}}"
	fi
}

check_endpoint() {
	probe_endpoint ""
	if [[ "${ENDPOINT_STATUS}" != "403" ]]; then
		die "API endpoint without secret returned ${ENDPOINT_STATUS:-000}, expected 403"
	fi

	probe_endpoint "wrong-secret-probe"
	if [[ "${ENDPOINT_STATUS}" != "403" ]]; then
		die "API endpoint with a wrong secret returned ${ENDPOINT_STATUS:-000}, expected 403"
	fi

	probe_endpoint "${WEBHOOK_SECRET}"
	if [[ "${ENDPOINT_STATUS}" != "200" ]]; then
		die "API endpoint with the configured secret returned ${ENDPOINT_STATUS:-000}, expected 200"
	fi

	log "endpoint OK: 403 without/wrong secret, 200 with the configured secret: ${WEBHOOK_URL}"
}

main() {
	parse_args "$@"
	load_config
	case "${ACTION}" in
	register)
		register_webhook
		;;
	check)
		check_webhook
		;;
	*)
		usage_error
		;;
	esac
}

main "$@"
