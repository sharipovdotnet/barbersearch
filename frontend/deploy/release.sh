#!/usr/bin/env bash
#
# Release / rollback driver for the frontend SPA on the single VPS
# (.github/workflows/frontend-deploy.yml is the caller).
#
# Runs ON THE VPS as the `deploy` user, from anywhere:
#
#   RELEASE_SHA=<full sha> \
#   ARCHIVE=/srv/barbersearch/frontend/incoming/frontend-dist-<full sha>.tgz \
#   ARCHIVE_SHA256_FILE=/srv/barbersearch/frontend/incoming/frontend-dist-<full sha>.tgz.sha256 \
#   DOMAIN=barbersearch.example \
#   bash /srv/barbersearch/frontend/deploy/release.sh
#
#   DOMAIN=barbersearch.example bash /srv/barbersearch/frontend/deploy/release.sh --rollback
#
# `bash <file>` is deliberate: the executable bit is not representable in every checkout
# (working copies on Windows), so the caller does not depend on it.
#
# Layout on the VPS:
#
#   /srv/barbersearch/frontend/
#     deploy/              this script and verify.sh, synced by the workflow
#     incoming/            dist archives uploaded by the workflow
#     releases/<sha>/      extracted dist, kept for rollback and retention
#     deploy.log, .deploy.lock, .release.current, .release.previous
#   /srv/barbersearch/web/ the live SPA served by Caddy (Caddyfile root)
#
# Publishing is two-phase: new hashed assets are copied into the live root first, then
# index.html is replaced with rename(2). The live root never runs `rsync --delete`: an old
# index.html must keep working while a new release arrives, and a new index.html must never
# point at assets that are not there yet. After a successful verification files from the
# current and previous releases are kept, everything else is pruned.
#
# Deploy order (each step stops the release on failure):
#   1. validate inputs and the archive checksum;
#   2. extract the archive into releases/<sha>;
#   3. publish assets, then atomically replace index.html;
#   4. verify over HTTPS (index sha256, deep route, every referenced asset);
#   5. on success record .release.current/.release.previous, prune, delete the archive;
#      on failure republish the previously live release and verify it again, then exit 1.
#
# `.release.current` is the verified release that is live. `.release.previous` is the
# release that was live before the last successful deploy; `--rollback` republishes it,
# verifies it and then swaps the two files. A rollback runs without an archive and does not
# contact GitHub: the release directories stay on the VPS.
#
# Environment inputs:
#   RELEASE_SHA          required for a deploy; full 40-character lowercase commit sha
#   ARCHIVE              required for a deploy; path to the uploaded dist archive
#   ARCHIVE_SHA256_FILE  optional; file holding the expected archive sha256
#   DOMAIN               required; production host (optionally host:port for local probes);
#                        the URL is always https://<DOMAIN>
#   WEB_ROOT             optional; default /srv/barbersearch/web
#   KEEP_RELEASES        optional; release directories to keep, default 5 (the current and
#                        previous releases are always kept)
#   VERIFY_RETRY_SECONDS optional; passed to verify.sh, default 30
#   DEPLOY_ROOT          optional; default is the parent of the directory holding this
#                        script (i.e. /srv/barbersearch/frontend). Tests only.
#
# Exit codes: 0 success; 1 failure (extraction/publish/verify/rollback);
# 75 another release is already running (flock); 2 usage error.

set -Eeuo pipefail
export LC_ALL=C
umask 022

# A trailing slash on WEB_ROOT would break the allowlist comparison in prune_live_root
# (find prints paths without it) and could delete every live file except index.html.
# Normalize the two directories before deriving anything from them.
normalize_dir() {
	local value="$1"
	while [[ "${value}" == */ && "${value}" != "/" ]]; do
		value="${value%/}"
	done
	printf '%s' "${value}"
}

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_DIR="${SCRIPT_DIR}"
DEPLOY_ROOT="$(normalize_dir "${DEPLOY_ROOT:-$(dirname -- "${DEPLOY_DIR}")}")"
RELEASES_DIR="${DEPLOY_ROOT}/releases"
INCOMING_DIR="${DEPLOY_ROOT}/incoming"
WEB_ROOT="$(normalize_dir "${WEB_ROOT:-/srv/barbersearch/web}")"
LOG_FILE="${DEPLOY_ROOT}/deploy.log"
LOCK_FILE="${DEPLOY_ROOT}/.deploy.lock"
CURRENT_FILE="${DEPLOY_ROOT}/.release.current"
PREVIOUS_FILE="${DEPLOY_ROOT}/.release.previous"

KEEP_RELEASES="${KEEP_RELEASES:-5}"
VERIFY_RETRY_SECONDS="${VERIFY_RETRY_SECONDS:-30}"

MODE="deploy"
RELEASE_SHA="${RELEASE_SHA:-}"
ARCHIVE="${ARCHIVE:-}"
ARCHIVE_SHA256_FILE="${ARCHIVE_SHA256_FILE:-}"
DOMAIN="${DOMAIN:-}"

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
  RELEASE_SHA=<full sha> ARCHIVE=<path> DOMAIN=<host> \
    bash /srv/barbersearch/frontend/deploy/release.sh

Roll back the SPA to .release.previous (no archive, no GitHub request):
  DOMAIN=<host> bash /srv/barbersearch/frontend/deploy/release.sh --rollback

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
	if [[ ! -d "${DEPLOY_ROOT}" ]]; then
		if ! mkdir -p -- "${DEPLOY_ROOT}"; then
			printf 'release: ERROR: cannot create deploy root %s\n' "${DEPLOY_ROOT}" >&2
			exit 1
		fi
	fi
	[[ -w "${DEPLOY_ROOT}" ]] || {
		printf 'release: ERROR: deploy root %s is not writable by %s\n' "${DEPLOY_ROOT}" "${USER:-$(id -un)}" >&2
		exit 1
	}
	if ! mkdir -p -- "${RELEASES_DIR}" "${INCOMING_DIR}" "${WEB_ROOT}"; then
		printf 'release: ERROR: cannot create release/web directories (%s, %s)\n' "${RELEASES_DIR}" "${WEB_ROOT}" >&2
		exit 1
	fi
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

validate_sha() {
	local name="$1" value="${2:-}"
	[[ "${value}" =~ ^[0-9a-f]{40}$ ]] || die "${name} must be a full 40-character lowercase hex commit sha (got: ${value:-<empty>})"
}

validate_domain() {
	[[ -n "${DOMAIN}" ]] || die "DOMAIN is required (e.g. barbersearch.example)"
	# The value is interpolated into the verify URL and into the SSH command line; allow only
	# a host name and an optional port, no scheme, path, quotes or whitespace.
	[[ "${DOMAIN}" =~ ^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?(:[0-9]{1,5})?$ ]] ||
		die "DOMAIN must be a bare host name with an optional port, without scheme or path (got: ${DOMAIN})"
}

validate_keep_releases() {
	[[ "${KEEP_RELEASES}" =~ ^[1-9][0-9]*$ ]] || die "KEEP_RELEASES must be a positive integer (got: ${KEEP_RELEASES})"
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

# --- archive and release directories ---------------------------------------

verify_archive_checksum() {
	local archive="$1" expected actual
	if [[ -z "${ARCHIVE_SHA256_FILE}" ]]; then
		log "no ARCHIVE_SHA256_FILE: skipping the archive checksum"
		return 0
	fi
	[[ -r "${ARCHIVE_SHA256_FILE}" ]] || die "archive checksum file is not readable: ${ARCHIVE_SHA256_FILE}"
	expected="$(tr -d '[:space:]' <"${ARCHIVE_SHA256_FILE}")"
	[[ "${expected}" =~ ^[0-9a-f]{64}$ ]] || die "archive checksum file does not hold one sha256: ${ARCHIVE_SHA256_FILE}"
	actual="$(sha256sum -- "${archive}" | awk '{print $1}')"
	if [[ "${actual}" != "${expected}" ]]; then
		die "archive checksum mismatch for ${archive} (expected ${expected}, got ${actual})"
	fi
	log "archive checksum OK: ${expected}"
}

extract_release() {
	local sha="$1" archive="$2" staging target
	[[ -f "${archive}" ]] || die "archive not found: ${archive}"
	verify_archive_checksum "${archive}"

	# Reject absolute paths and parent escapes before extraction. The archive is produced by
	# our own CI, but the check keeps a broken upload from writing outside the release dir.
	if tar -tzf "${archive}" | grep -Eq '(^/|(^|/)\.\.(/|$))'; then
		die "archive contains an absolute or parent-escaping path: ${archive}"
	fi

	staging="${RELEASES_DIR}/.staging-${sha}-$$"
	rm -rf -- "${staging}"
	mkdir -p -- "${staging}"
	if ! tar -xzf "${archive}" -C "${staging}" --no-same-owner --no-same-permissions; then
		rm -rf -- "${staging}"
		die "cannot extract archive: ${archive}"
	fi
	if [[ ! -f "${staging}/index.html" ]]; then
		rm -rf -- "${staging}"
		die "archive has no top-level index.html: ${archive}"
	fi
	# Public static files: directories 755, files 644 (Caddy reads them as root in the
	# container, but 700/600 would still break static serving).
	find "${staging}" -type d -exec chmod 755 {} +
	find "${staging}" -type f -exec chmod 644 {} +

	target="${RELEASES_DIR}/${sha}"
	rm -rf -- "${target}"
	mv -- "${staging}" "${target}"
	RELEASE_DIR="${target}"
	log "extracted ${sha} into ${target}"
}

# --- publishing and retention ----------------------------------------------

publish_release() {
	local dir="$1" tmp_index
	[[ -d "${dir}" && -f "${dir}/index.html" ]] || die "release directory is incomplete: ${dir}"

	# Phase 1: assets and other files. No --delete here: files of the currently served
	# release must survive until the new index.html has replaced the old one.
	if ! rsync -a --exclude='/index.html' "${dir}/" "${WEB_ROOT}/"; then
		die "cannot publish assets from ${dir} to ${WEB_ROOT}"
	fi

	# Phase 2: index.html. cp to a temporary name in the same directory, then rename(2) —
	# readers see either the old or the new index, never a partial file.
	tmp_index="${WEB_ROOT}/.index.html.new.$$"
	if ! cp -- "${dir}/index.html" "${tmp_index}"; then
		die "cannot stage index.html in ${WEB_ROOT}"
	fi
	chmod 644 "${tmp_index}"
	if ! mv -f -- "${tmp_index}" "${WEB_ROOT}/index.html"; then
		rm -f -- "${tmp_index}"
		die "cannot replace index.html atomically"
	fi

	find "${WEB_ROOT}" -type d -exec chmod 755 {} +
	find "${WEB_ROOT}" -type f -exec chmod 644 {} +
	log "published $(basename -- "${dir}") to ${WEB_ROOT}"
}

# Deletes files in the live root that are in neither the current nor the previous release.
# The two releases are exactly what a rollback and an already-open tab can still ask for;
# everything older is dead weight. .well-known is left alone in case the operator keeps
# ACME or verification files there.
prune_live_root() {
	local current_dir="$1" previous_dir="${2:-}" allow_list file rel removed=0
	allow_list="$(mktemp)"
	(cd -- "${current_dir}" && find . -type f -printf '%P\n') >>"${allow_list}"
	if [[ -n "${previous_dir}" && -d "${previous_dir}" && "${previous_dir}" != "${current_dir}" ]]; then
		(cd -- "${previous_dir}" && find . -type f -printf '%P\n') >>"${allow_list}"
	fi
	sort -u -o "${allow_list}" "${allow_list}"

	while IFS= read -r -d '' file; do
		rel="${file#"${WEB_ROOT}"/}"
		case "${rel}" in
		index.html | .well-known/*) continue ;;
		esac
		if ! grep -Fxq -- "${rel}" "${allow_list}"; then
			rm -f -- "${file}"
			removed=$((removed + 1))
		fi
	done < <(find "${WEB_ROOT}" -type f -print0)
	find "${WEB_ROOT}" -mindepth 1 -depth -type d -empty -delete
	rm -f -- "${allow_list}"
	log "pruned live root: removed ${removed} file(s) not present in the kept releases"
}

# Keeps the current and previous releases plus the newest KEEP_RELEASES directories.
prune_releases() {
	local current_sha="$1" previous_sha="${2:-}" name count=0 removed=0
	local -A keep=()
	local -a dirs=()
	keep["${current_sha}"]=1
	if [[ -n "${previous_sha}" ]]; then
		keep["${previous_sha}"]=1
	fi

	# Newest first. Staging directories (dot-prefixed) are not releases and are skipped.
	mapfile -t dirs < <(find "${RELEASES_DIR}" -mindepth 1 -maxdepth 1 -type d ! -name '.*' -printf '%T@ %f\n' | sort -rn | cut -d' ' -f2-)
	for name in "${dirs[@]}"; do
		[[ -n "${name}" ]] || continue
		if ((count < KEEP_RELEASES)) || [[ -n "${keep[${name}]:-}" ]]; then
			keep["${name}"]=1
			count=$((count + 1))
		fi
	done

	for name in "${dirs[@]}"; do
		if [[ -z "${keep[${name}]:-}" ]]; then
			rm -rf -- "${RELEASES_DIR}/${name}"
			removed=$((removed + 1))
		fi
	done
	local remaining
	remaining="$(find "${RELEASES_DIR}" -mindepth 1 -maxdepth 1 -type d ! -name '.*' | wc -l)"
	log "retention: kept ${remaining} release(s), removed ${removed}"
}

# --- verification and rollback ---------------------------------------------

verify_release() {
	local dir="$1"
	VERIFY_RETRY_SECONDS="${VERIFY_RETRY_SECONDS}" bash "${DEPLOY_DIR}/verify.sh" "https://${DOMAIN}" "${dir}"
}

# Called after a failed verification. The state files are NOT changed: .release.current
# still names the release that was live before this attempt. Before the first automated
# deploy there is no target and the script says so instead of pretending to roll back.
rollback_failed_deploy() {
	local target="$1" failed_sha="$2" target_dir
	if [[ -z "${target}" ]]; then
		log "ERROR: no previously live release is recorded; cannot roll back (first deploy). The failed release remains live"
		return 0
	fi
	if [[ "${target}" == "${failed_sha}" ]]; then
		log "ERROR: the previously live release is the same sha (${target}); nothing to roll back to"
		return 0
	fi
	target_dir="${RELEASES_DIR}/${target}"
	if [[ ! -d "${target_dir}" || ! -f "${target_dir}/index.html" ]]; then
		log "ERROR: rollback target ${target_dir} is missing; manual intervention required"
		return 0
	fi
	log "rolling the SPA back to ${target} (the release that was live before this attempt)"
	if publish_release "${target_dir}" && verify_release "${target_dir}"; then
		log "rollback OK: ${target} is live again; .release.current was not changed"
	else
		log "ERROR: rollback to ${target} failed; manual intervention required"
	fi
}

# --- modes ------------------------------------------------------------------

deploy() {
	validate_sha RELEASE_SHA "${RELEASE_SHA}"
	validate_domain
	validate_keep_releases
	[[ -n "${ARCHIVE}" ]] || die "ARCHIVE is required for a deploy"

	local current_before previous_before new_dir previous_target
	current_before="$(release_file_value "${CURRENT_FILE}" || true)"
	previous_before="$(release_file_value "${PREVIOUS_FILE}" || true)"
	if [[ -n "${current_before}" ]]; then
		validate_sha "the value in ${CURRENT_FILE}" "${current_before}"
	fi

	log "release start: sha=${RELEASE_SHA} domain=${DOMAIN} web_root=${WEB_ROOT}"

	log "step 1/3: extract and publish ${RELEASE_SHA}"
	extract_release "${RELEASE_SHA}" "${ARCHIVE}"
	new_dir="${RELEASE_DIR}"
	publish_release "${new_dir}"

	log "step 2/3: verify https://${DOMAIN}"
	if ! verify_release "${new_dir}"; then
		log "ERROR: verification failed for ${RELEASE_SHA}"
		rollback_failed_deploy "${current_before}" "${RELEASE_SHA}"
		exit 1
	fi

	log "step 3/3: record the release"
	if [[ -n "${current_before}" && "${current_before}" != "${RELEASE_SHA}" ]]; then
		previous_target="${current_before}"
	elif [[ "${current_before}" == "${RELEASE_SHA}" ]]; then
		# Re-deploying the live release: keep the older .release.previous.
		previous_target="${previous_before}"
	else
		previous_target=""
	fi
	# .release.current first: the live root already serves the verified release, so a crash
	# between the two renames must leave current matching what is live (previous may then
	# still name an older known-good release, which is a valid rollback target).
	write_release_file "${CURRENT_FILE}" "${RELEASE_SHA}"
	if [[ -n "${current_before}" && "${current_before}" != "${RELEASE_SHA}" ]]; then
		write_release_file "${PREVIOUS_FILE}" "${current_before}"
	fi

	local previous_dir=""
	if [[ -n "${previous_target}" ]]; then
		previous_dir="${RELEASES_DIR}/${previous_target}"
	fi
	prune_live_root "${new_dir}" "${previous_dir}"
	prune_releases "${RELEASE_SHA}" "${previous_target}"

	rm -f -- "${ARCHIVE}" 2>/dev/null || true
	if [[ -n "${ARCHIVE_SHA256_FILE}" ]]; then
		rm -f -- "${ARCHIVE_SHA256_FILE}" 2>/dev/null || true
	fi
	log "release complete: ${RELEASE_SHA} is live and verified"
}

manual_rollback() {
	validate_domain
	validate_keep_releases

	local target current target_dir current_dir
	target="$(release_file_value "${PREVIOUS_FILE}" || true)"
	current="$(release_file_value "${CURRENT_FILE}" || true)"

	if [[ -z "${target}" ]]; then
		die "--rollback: ${PREVIOUS_FILE} is missing or empty: there is no previous release to return to. Deploy a known-good archive explicitly instead"
	fi
	validate_sha "the value in ${PREVIOUS_FILE}" "${target}"
	if [[ -z "${current}" ]]; then
		die "--rollback: ${CURRENT_FILE} is missing or empty; the release state is incomplete. Deploy explicitly instead"
	fi
	validate_sha "the value in ${CURRENT_FILE}" "${current}"
	if [[ "${target}" == "${current}" ]]; then
		die "--rollback: .release.current and .release.previous both name ${target}; nothing to do"
	fi

	target_dir="${RELEASES_DIR}/${target}"
	current_dir="${RELEASES_DIR}/${current}"
	if [[ ! -d "${target_dir}" || ! -f "${target_dir}/index.html" ]]; then
		die "--rollback: release directory for ${target} is missing: ${target_dir}"
	fi

	log "manual rollback start: ${current} -> ${target}"
	publish_release "${target_dir}"
	if ! verify_release "${target_dir}"; then
		log "ERROR: manual rollback verification failed for ${target}"
		# Keep the live root on the release that was live before this rollback attempt.
		if [[ -d "${current_dir}" && -f "${current_dir}/index.html" ]]; then
			if publish_release "${current_dir}"; then
				if verify_release "${current_dir}"; then
					log "restored ${current} after the failed rollback; release files were not swapped"
				else
					log "ERROR: restored ${current} but its verification failed too; manual intervention required"
				fi
			else
				log "ERROR: could not restore ${current}; manual intervention required"
			fi
		else
			log "ERROR: cannot restore ${current}: release directory ${current_dir} is missing"
		fi
		exit 1
	fi

	write_release_file "${CURRENT_FILE}" "${target}"
	write_release_file "${PREVIOUS_FILE}" "${current}"
	prune_live_root "${target_dir}" "${current_dir}"
	prune_releases "${target}" "${current}"
	log "manual rollback complete: current=${target} previous=${current}"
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

	[[ "${DEPLOY_ROOT}" == /* ]] || die "DEPLOY_ROOT must be an absolute path (got: ${DEPLOY_ROOT})"
	[[ "${WEB_ROOT}" == /* && "${WEB_ROOT}" != "/" ]] || die "WEB_ROOT must be an absolute directory other than / (got: ${WEB_ROOT})"

	setup_logging
	acquire_lock

	log "invocation: mode=${MODE} host=$(hostname 2>/dev/null || echo unknown) pid=$$ user=${USER:-$(id -un)}"

	if [[ "${MODE}" == "rollback" ]]; then
		manual_rollback
	else
		deploy
	fi
}

main "$@"
