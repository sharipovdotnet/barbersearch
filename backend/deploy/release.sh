#!/usr/bin/env bash
#
# Release / rollback driver for the single-VPS deployment
# (PROMPT-cicd-deploy.md §5; runbook — backend/DEPLOY.md §5, §6a, §9).
#
# Runs ON THE VPS as the `deploy` user, from anywhere:
#
#   API_IMAGE=ghcr.io/sharipovdotnet/barbersearch-api:sha-<sha> \
#   MIGRATIONS_IMAGE=ghcr.io/sharipovdotnet/barbersearch-migrations:sha-<sha> \
#   SKIP_MIGRATIONS=0 bash /srv/barbersearch/deploy/release.sh
#
#   bash /srv/barbersearch/deploy/release.sh --rollback
#
# `bash <file>` is deliberate: the executable bit is not representable in every checkout
# (working copies on Windows), so the caller does not depend on it.
#
# Deploy order (each step stops the release on failure):
#   1. deploy/backup.sh — MANDATORY; a failed backup aborts before anything changes;
#   2. pull + run the migrations image (unless SKIP_MIGRATIONS=1), one-shot, profile tools;
#   3. pull the API image;
#   4. `up -d --no-deps api` — db and caddy are not recreated;
#   5. deploy/telegram-webhook.sh register — webhook mode: setWebhook (Token+Username+
#      WebhookSecret required); polling mode: deleteWebhook (Token+Username required,
#      WebhookSecret optional); when the required keys are absent it logs
#      "skipped/disabled" and exits 0 (optional Telegram__ApiIpAddress only affects the
#      Bot API transport);
#   6. verify.sh https://$DOMAIN (Telegram checks are advisory warnings; API checks gate);
#   7. record the release in .release.current (and the previous image in .release.previous).
#
# If verification fails, the API is rolled back to the image in .release.previous and
# verified again; migrations are NOT rolled back (they are forward-only), so a database
# restore from the backup taken in step 1 is the only way back. The script then exits 1.
# Telegram problems reported by verify.sh are warnings and do not trigger that rollback;
# the hard Telegram gate is step 5.
#
# If the Telegram step fails (partial configuration for the selected Telegram__UpdateMode,
# a rejected token or an unreachable Bot API), the release stops before verify. The API is
# left running but unverified and .release.current is not advanced, so .release.previous
# (the last verified image) remains the rollback target; a Telegram outage is not a reason
# to roll back a healthy API.
#
# `.release.previous` is advanced to the last verified image right after the backup, before
# the stack is touched. That is what makes "roll back to .release.previous" mean "roll back
# to the image that was running before this attempt"; on the first deploy the file does not
# exist and no automatic rollback is possible.
#
# `--rollback` takes .release.previous, deploys it with SKIP_MIGRATIONS=1, verifies it and
# swaps the two release files. It does not take a backup and does not run migrations.
#
# Secrets: deploy/.env.production is only READ (DOMAIN here; Telegram__* by
# deploy/telegram-webhook.sh), never sourced and never printed. Image names and tags are
# printed; no variable value from that file is logged. Every compose invocation receives the
# validated image variables through the environment, which takes precedence over --env-file,
# so the released tag is exactly the one passed in.
#
# Environment inputs:
#   API_IMAGE         required for a deploy; the immutable sha-<sha> tag
#   MIGRATIONS_IMAGE  required unless SKIP_MIGRATIONS=1
#   SKIP_MIGRATIONS   0 (default) or 1
#   DEPLOY_ROOT       optional; default is the parent of the directory holding this script
#                     (i.e. /srv/barbersearch). Tests only — production does not set it.
#
# Exit codes: 0 success; 1 failure (verify/rollback/migration/backup/Telegram step);
# 75 another release is already running (flock); 2 usage error.

set -Eeuo pipefail
umask 077

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="${SCRIPT_DIR}"
DEPLOY_ROOT="${DEPLOY_ROOT:-$(dirname -- "${DEPLOY_DIR}")}"

COMPOSE_FILE="deploy/compose.prod.yml"
ENV_FILE="deploy/.env.production"
LOG_FILE="${DEPLOY_ROOT}/deploy.log"
LOCK_FILE="${DEPLOY_ROOT}/.deploy.lock"
CURRENT_FILE="${DEPLOY_ROOT}/.release.current"
PREVIOUS_FILE="${DEPLOY_ROOT}/.release.previous"

# Only ever used to satisfy compose interpolation when migrations are skipped: the migrate
# service stays in the "tools" profile and is never pulled or started, but compose
# interpolates the whole file for every command, so ${MIGRATIONS_IMAGE:?...} must be set.
PLACEHOLDER_MIGRATIONS_IMAGE="ghcr.io/sharipovdotnet/barbersearch-migrations:skipped"

MODE="deploy"
SKIP_MIGRATIONS="${SKIP_MIGRATIONS:-0}"
URL=""
DOMAIN=""

# --- logging and failure reporting -----------------------------------------

log() {
	printf '%s release: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"
}

die() {
	log "ERROR: $*"
	exit 1
}

usage() {
	cat >&2 <<'EOF'
Usage: release.sh [--rollback]

Deploy (default):
  API_IMAGE=ghcr.io/sharipovdotnet/barbersearch-api:sha-<sha> \
  MIGRATIONS_IMAGE=ghcr.io/sharipovdotnet/barbersearch-migrations:sha-<sha> \
  SKIP_MIGRATIONS=0 bash /srv/barbersearch/deploy/release.sh

Roll back the API to .release.previous (no migrations, no backup):
  bash /srv/barbersearch/deploy/release.sh --rollback

Exit codes: 0 ok, 1 failure, 75 another release is running, 2 usage.
EOF
}

# Line numbers on unexpected failures. `set -E` makes the trap fire inside functions too.
on_error() {
	local rc=$?
	printf '%s release: ERROR: unexpected failure at %s:%s (exit %s)\n' \
		"$(date -u +%Y-%m-%dT%H:%M:%SZ)" \
		"${BASH_SOURCE[1]:-release.sh}" \
		"${BASH_LINENO[0]:-?}" \
		"${rc}" >&2
	exit "${rc}"
}
trap on_error ERR

setup_logging() {
	[[ -d "${DEPLOY_ROOT}" ]] || {
		printf 'release: ERROR: deploy root %s does not exist\n' "${DEPLOY_ROOT}" >&2
		exit 1
	}
	[[ -w "${DEPLOY_ROOT}" ]] || {
		printf 'release: ERROR: deploy root %s is not writable by %s\n' "${DEPLOY_ROOT}" "${USER:-$(id -un)}" >&2
		exit 1
	}
	# tee keeps the log on the host and in the calling workflow's output. Nothing secret is
	# ever logged, so this file is safe to tail from CI (see the deploy workflow).
	: >>"${LOG_FILE}"
	exec > >(tee -a "${LOG_FILE}") 2>&1
}

# One release at a time. exit 75 (EX_TEMPFAIL) tells the caller "busy, retry later" instead
# of pretending the deploy failed.
acquire_lock() {
	exec 9>"${LOCK_FILE}"
	if ! flock -n 9; then
		log "another release is already running (lock ${LOCK_FILE}); refusing to start (exit 75)"
		exit 75
	fi
}

# --- input validation -------------------------------------------------------

# Reads KEY=value from the env file without sourcing it (it is not a shell script and it
# holds secrets). The LAST occurrence wins, as with compose; surrounding quotes are
# stripped, CRLF is tolerated.
read_env_value() {
	local key="$1" value="" line
	while IFS= read -r line || [[ -n "${line}" ]]; do
		line="${line%$'\r'}"
		[[ "${line}" == "${key}="* ]] || continue
		value="${line#"${key}="}"
	done <"${DEPLOY_ROOT}/${ENV_FILE}"
	if [[ "${value}" == \"*\" && "${value}" == *\" ]] || [[ "${value}" == \'*\' && "${value}" == *\' ]]; then
		value="${value:1:${#value}-2}"
	fi
	printf '%s' "${value}"
}

# Validates a required image variable in place. It must NOT be called through command
# substitution: die() logs through the tee'd stdout, which a substitution would swallow.
validate_image() {
	local name="$1" value="${!1:-}"
	[[ -n "${value}" ]] || die "${name} is required (e.g. ghcr.io/sharipovdotnet/barbersearch-api:sha-<sha>)"
	[[ "${value}" != *CHANGE_ME* ]] || die "${name} still contains the CHANGE_ME placeholder: ${value}"
	[[ "${value}" != *[[:space:]]* ]] || die "${name} contains whitespace: ${value}"
}

load_environment() {
	[[ -r "${DEPLOY_ROOT}/${COMPOSE_FILE}" ]] || die "compose file not readable: ${DEPLOY_ROOT}/${COMPOSE_FILE}"
	[[ -r "${DEPLOY_ROOT}/${ENV_FILE}" ]] || die "env file not readable: ${DEPLOY_ROOT}/${ENV_FILE} (copy deploy/.env.production.example and fill it in)"

	DOMAIN="$(read_env_value DOMAIN)"
	[[ -n "${DOMAIN}" ]] || die "DOMAIN is not set in ${ENV_FILE}"
	[[ "${DOMAIN}" != *[[:space:]]* ]] || die "DOMAIN contains whitespace"
	if [[ "${DOMAIN}" == *"://"* || "${DOMAIN}" == */* ]]; then
		die "DOMAIN must be a bare host name without scheme or path"
	fi
	URL="https://${DOMAIN}"
}

resolve_migrations_image() {
	# Even when migrations are skipped the compose file interpolates MIGRATIONS_IMAGE, so
	# every compose command needs a value. In deploy mode it must be a real image.
	if [[ "${SKIP_MIGRATIONS}" == "1" ]]; then
		if [[ -z "${MIGRATIONS_IMAGE:-}" || "${MIGRATIONS_IMAGE}" == *CHANGE_ME* ]]; then
			MIGRATIONS_IMAGE="${PLACEHOLDER_MIGRATIONS_IMAGE}"
			log "SKIP_MIGRATIONS=1: migrations are not applied; using ${MIGRATIONS_IMAGE} only to satisfy compose interpolation (the migrate service is never started)"
		else
			validate_image MIGRATIONS_IMAGE
		fi
	else
		validate_image MIGRATIONS_IMAGE
	fi
	export MIGRATIONS_IMAGE
}

# --- release state ----------------------------------------------------------

write_release_file() {
	local file="$1" value="$2" tmp="${1}.tmp.$$"
	printf '%s\n' "${value}" >"${tmp}"
	chmod 600 "${tmp}" 2>/dev/null || true
	mv -f -- "${tmp}" "${file}"
}

release_file_value() {
	local file="$1"
	[[ -s "${file}" ]] || return 1
	head -n 1 -- "${file}"
}

# After the backup, before the stack is touched: the image that is running now becomes the
# rollback target for this attempt. On the first deploy there is no current release and no
# target — handled explicitly below.
record_previous_release() {
	local current
	current="$(release_file_value "${CURRENT_FILE}" || true)"
	if [[ -z "${current}" ]]; then
		log "no .release.current yet (first deploy): a failed verification will not be rolled back automatically"
		return 0
	fi
	write_release_file "${PREVIOUS_FILE}" "${current}"
	log "rollback target for this attempt (.release.previous): ${current}"
}

# --- compose ----------------------------------------------------------------

compose() {
	docker compose -f "${COMPOSE_FILE}" --env-file "${ENV_FILE}" "$@"
}

# --- deploy -----------------------------------------------------------------

verify_release() {
	VERIFY_ENV_FILE="${DEPLOY_ROOT}/${ENV_FILE}" bash "${DEPLOY_DIR}/verify.sh" "${URL}"
}

apply_telegram_update_mode() {
	# The script reads Telegram__UpdateMode itself: webhook mode registers setWebhook,
	# polling mode removes any webhook with deleteWebhook. It exits 0 with a
	# "skipped/disabled" line when the required Telegram keys are absent, so a release
	# without Telegram behaves exactly as before.
	bash "${DEPLOY_DIR}/telegram-webhook.sh" register "${DEPLOY_ROOT}/${ENV_FILE}"
}

# Returns 0 only when the previous image was started AND verified. Every failure path logs
# why, so the release log names the state the host was left in.
rollback_api() {
	local target
	if ! target="$(release_file_value "${PREVIOUS_FILE}")"; then
		log "ERROR: verification failed and ${PREVIOUS_FILE} does not exist (first deploy): there is no previous image to roll back to"
		return 1
	fi
	if [[ -z "${target}" ]]; then
		log "ERROR: verification failed and ${PREVIOUS_FILE} is empty: nothing to roll back to"
		return 1
	fi
	if [[ "${target}" == *CHANGE_ME* ]]; then
		log "ERROR: verification failed and ${PREVIOUS_FILE} holds a placeholder: ${target}"
		return 1
	fi
	if [[ "${target}" == "${API_IMAGE}" ]]; then
		log "ERROR: verification failed and .release.previous names the same image (${target}); nothing to roll back to"
		return 1
	fi

	log "verification failed for ${API_IMAGE}; rolling the API back to ${target}"
	export API_IMAGE="${target}"

	if ! compose pull api; then
		log "WARN: could not pull ${target}; continuing with the local image if present"
	fi
	if ! compose up -d --no-deps api; then
		log "ERROR: rollback could not start ${target}; the failing image may still be running — manual intervention required"
		return 1
	fi
	if ! verify_release; then
		log "ERROR: rollback started ${target} but verification failed again; manual intervention required"
		return 1
	fi

	log "rollback OK: api=${target} is running and verified"
	log "WARNING: migrations were NOT rolled back — they are forward-only. The database has the schema of the failed release; if ${target} cannot serve it, restore the backup taken at the start of this run (DEPLOY.md §7) and deploy the previous image again"
	return 0
}

deploy() {
	local api_image
	validate_image API_IMAGE
	export API_IMAGE
	api_image="${API_IMAGE}"
	resolve_migrations_image

	log "release start: api=${api_image} migrations=${MIGRATIONS_IMAGE} skip_migrations=${SKIP_MIGRATIONS} url=${URL}"

	log "step 1/7: backup (mandatory; a failed backup stops the release before anything changes)"
	if ! bash "${DEPLOY_DIR}/backup.sh"; then
		die "backup failed; the stack was not touched (fix the backup first, then release again)"
	fi

	record_previous_release

	if [[ "${SKIP_MIGRATIONS}" == "1" ]]; then
		log "step 2/7: migrations skipped (SKIP_MIGRATIONS=1)"
	else
		log "step 2/7: pull and run migrations image ${MIGRATIONS_IMAGE}"
		if ! compose --profile tools pull migrate; then
			die "cannot pull ${MIGRATIONS_IMAGE}: if the registry returned 401, log the VPS in to ghcr.io (DEPLOY.md §6a.4). Nothing was applied"
		fi
		# -T: no pseudo-TTY; the caller is CI over SSH without a terminal.
		if ! compose --profile tools run --rm -T migrate; then
			die "migration job failed; the API was not touched. Migrations are forward-only — inspect deploy.log, and restore from the backup if the schema is inconsistent"
		fi
		log "migrations applied (re-running the bundle is a no-op)"
	fi

	log "step 3/7: pull api image ${api_image}"
	if ! compose pull api; then
		die "cannot pull ${api_image}: if the registry returned 401, log the VPS in to ghcr.io (DEPLOY.md §6a.4). The previous container is still running"
	fi

	# --no-deps: db and caddy must keep running; --remove-orphans is deliberately absent so
	# an unrelated container is never removed by a release.
	log "step 4/7: recreate api only (db and caddy are not recreated)"
	if ! compose up -d --no-deps api; then
		die "docker compose up -d --no-deps api failed for ${api_image}: the API may be stopped — check deploy.log and \`docker compose ps\`"
	fi

	log "step 5/7: apply Telegram update mode (webhook: setWebhook; polling: deleteWebhook; skipped when not configured)"
	if ! apply_telegram_update_mode; then
		die "Telegram update-mode step failed (setWebhook in webhook mode, deleteWebhook in polling mode): the API may be running but has not been verified and .release.current was not advanced. Fix Telegram__* in ${ENV_FILE} or the Telegram Bot API availability, then run the release again (the backup is repeated and migrations are idempotent)"
	fi

	log "step 6/7: verify ${URL}"
	if ! verify_release; then
		rollback_api || true
		exit 1
	fi

	log "step 7/7: record the release"
	write_release_file "${CURRENT_FILE}" "${api_image}"
	log "release complete: ${api_image} is live and verified"

	# Plain warning, not a mutation: deploy/.env.production is the operator's secrets file
	# and is not rewritten by an automated release. Its API_IMAGE may lag behind; passing
	# API_IMAGE explicitly keeps manual compose runs in sync.
	log "note: ${ENV_FILE} was not modified (it holds secrets); this release is recorded in .release.current"
}

# --- manual rollback --------------------------------------------------------

manual_rollback() {
	local target old_current
	SKIP_MIGRATIONS=1
	if ! target="$(release_file_value "${PREVIOUS_FILE}")"; then
		die "--rollback: ${PREVIOUS_FILE} is missing (first deploy): there is no previous release to return to. Deploy a known-good image explicitly instead"
	fi
	[[ -n "${target}" ]] || die "--rollback: ${PREVIOUS_FILE} is empty"
	[[ "${target}" != *CHANGE_ME* ]] || die "--rollback: ${PREVIOUS_FILE} holds a placeholder: ${target}"

	old_current="$(release_file_value "${CURRENT_FILE}" || true)"
	if [[ "${old_current}" == "${target}" ]]; then
		die "--rollback: .release.current and .release.previous both name ${target}; nothing to do"
	fi

	export API_IMAGE="${target}"
	resolve_migrations_image

	log "manual rollback start: ${old_current:-<none>} -> ${target} (migrations skipped, no backup)"
	if ! compose pull api; then
		log "WARN: could not pull ${target}; continuing with the local image if present"
	fi
	if ! compose up -d --no-deps api; then
		die "manual rollback: could not start ${target}; release files were not swapped — manual intervention required"
	fi

	if ! verify_release; then
		die "manual rollback: verification failed for ${target}; release files were not swapped, the API is left on ${target}"
	fi

	write_release_file "${CURRENT_FILE}" "${target}"
	if [[ -n "${old_current}" ]]; then
		write_release_file "${PREVIOUS_FILE}" "${old_current}"
	fi
	log "manual rollback complete: current=${target} previous=${old_current:-<none>}"
	log "WARNING: this rollback changed only the API image. No migration was run and no backup was taken; if the schema is newer than the image, restore a backup (DEPLOY.md §7)"
}

# --- entry point ------------------------------------------------------------

main() {
	local arg
	for arg in "$@"; do
		case "${arg}" in
		--rollback)
			MODE="rollback"
			;;
		-h | --help)
			usage
			exit 0
			;;
		*)
			usage
			exit 2
			;;
		esac
	done

	setup_logging

	[[ "${SKIP_MIGRATIONS}" =~ ^[01]$ ]] || die "SKIP_MIGRATIONS must be 0 or 1 (got: ${SKIP_MIGRATIONS})"

	acquire_lock

	cd "${DEPLOY_ROOT}" || die "cannot cd to ${DEPLOY_ROOT}"

	load_environment

	log "invocation: mode=${MODE} host=$(hostname 2>/dev/null || echo unknown) pid=$$ user=${USER:-$(id -un)}"

	if [[ "${MODE}" == "rollback" ]]; then
		manual_rollback
	else
		deploy
	fi
}

main "$@"
