#!/usr/bin/env bash
#
# Read-only post-deploy verification for the frontend SPA
# (called by deploy/release.sh after every publish and rollback).
#
#   bash deploy/verify.sh https://HOST[:PORT] /srv/barbersearch/frontend/releases/<sha>
#
# It checks what an anonymous visitor sees through Caddy, without credentials or cookies:
#   1. / → 200 text/html and the body is byte-for-byte the released index.html (sha256);
#   2. a deep client-side route → 200 text/html with that same index.html (history fallback);
#   3. every same-origin file referenced by index.html (src/href) is served with 200 and
#      the same sha256 as the file in the release directory.
#
# The index check retries for VERIFY_RETRY_SECONDS so a slow edge reload does not fail an
# otherwise healthy release; the asset checks run once after it. Failures are accumulated,
# so one run reports everything that is wrong; exit code 0 only when every check passed.
#
# Environment:
#   VERIFY_RETRY_SECONDS  retry window for the index check (default 30)
#   CURL_TIMEOUT_SECONDS  per-request timeout (default 10)
#
# The base URL may end with a slash and must not contain a path. HTTP is accepted for local
# probes; production verification must use HTTPS (release.sh always passes https://).

set -uo pipefail

BASE_URL=""
RELEASE_DIR=""
EXPECTED_INDEX_SHA=""
TMP_DIR=""
FAILED_CHECKS=()
CHECK_COUNT=0

VERIFY_RETRY_SECONDS="${VERIFY_RETRY_SECONDS:-30}"
CURL_TIMEOUT_SECONDS="${CURL_TIMEOUT_SECONDS:-10}"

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

die() {
	log "ERROR $*"
	exit 2
}

cleanup() {
	if [[ -n "${TMP_DIR}" && -d "${TMP_DIR}" ]]; then
		rm -rf -- "${TMP_DIR}"
	fi
}
trap cleanup EXIT

sha256_file() {
	sha256sum -- "$1" 2>/dev/null | awk '{print $1}'
}

# Fetches URL into OUT and prints "<status> <content-type>". curl errors are swallowed on
# purpose: the caller reports "000"/empty values as a failed check.
fetch() {
	local url="$1" out="$2"
	curl -sS --max-time "${CURL_TIMEOUT_SECONDS}" -o "${out}" -w '%{http_code} %{content_type}' "${url}" 2>/dev/null || true
}

parse_base_url() {
	local raw="${1:-}"
	while [[ "${raw}" == */ ]]; do
		raw="${raw%/}"
	done
	if [[ ! "${raw}" =~ ^(https?)://([^/?#]+)$ ]]; then
		return 1
	fi
	BASE_URL="${raw}"
	return 0
}

# Every same-origin src/href from index.html, one per line. Duplicates do not need a second
# request.
extract_refs() {
	grep -oE '(src|href)="[^"]+"' "${RELEASE_DIR}/index.html" |
		sed -E 's/^(src|href)="//; s/"$//' |
		awk '!seen[$0]++'
}

check_index() {
	local deadline=$((SECONDS + VERIFY_RETRY_SECONDS))
	local out="${TMP_DIR}/index.body" meta code type actual=""
	while :; do
		meta="$(fetch "${BASE_URL}/" "${out}")"
		read -r code type <<<"${meta}"
		actual=""
		if [[ "${code}" == "200" && "${type,,}" == text/html* ]]; then
			actual="$(sha256_file "${out}")"
			if [[ "${actual}" == "${EXPECTED_INDEX_SHA}" ]]; then
				pass "index — / → 200 text/html, sha256 matches the release (${EXPECTED_INDEX_SHA})"
				return 0
			fi
		fi
		if ((SECONDS >= deadline)); then
			fail "index — / → ${code:-000} ${type:-<no content-type>}, sha256 ${actual:-<none>} does not match the release (${EXPECTED_INDEX_SHA}) after ${VERIFY_RETRY_SECONDS}s"
			return 1
		fi
		sleep 2
	done
}

check_deep_route() {
	local out="${TMP_DIR}/deep.body" meta code type actual=""
	meta="$(fetch "${BASE_URL}/some/deep/route" "${out}")"
	read -r code type <<<"${meta}"
	if [[ "${code}" == "200" && "${type,,}" == text/html* ]]; then
		actual="$(sha256_file "${out}")"
		if [[ "${actual}" == "${EXPECTED_INDEX_SHA}" ]]; then
			pass "deep-route — /some/deep/route → 200 text/html, history fallback returns the released index"
			return 0
		fi
	fi
	fail "deep-route — /some/deep/route → ${code:-000} ${type:-<no content-type>}, sha256 ${actual:-<none>} (expected the released index ${EXPECTED_INDEX_SHA})"
	return 1
}

check_referenced_assets() {
	local ref rel local_file out meta code type actual expected checked=0
	local -a refs=()
	mapfile -t refs < <(extract_refs)
	if (( ${#refs[@]} == 0 )); then
		fail "assets — index.html references no files"
		return 1
	fi

	for ref in "${refs[@]}"; do
		# Only same-origin absolute paths can map to a file of this release.
		[[ "${ref}" == /* ]] || continue
		rel="${ref#/}"
		rel="${rel%%\?*}"
		rel="${rel%%#*}"
		# href="/" is the site root, not a file to verify.
		if [[ -z "${rel}" ]]; then
			continue
		fi
		if [[ "${rel}" == *".."* ]]; then
			fail "asset — ${ref} is not a safe same-origin path"
			continue
		fi
		local_file="${RELEASE_DIR}/${rel}"
		# Links to SPA routes are not files of the release; only files that exist locally
		# are deployed assets and must be served as-is. A missing file-like path (under
		# /assets/ or with an extension) is a broken build, not a route: fail instead of
		# skipping it, otherwise Caddy's history fallback would turn a missing JS file into
		# a 200 index.html and a broken page could pass verification.
		if [[ ! -f "${local_file}" ]]; then
			if [[ "${rel}" == assets/* || "${rel}" == *.* ]]; then
				fail "asset — /${rel} is referenced by index.html but missing from the release directory"
			fi
			continue
		fi

		out="${TMP_DIR}/asset.${checked}"
		meta="$(fetch "${BASE_URL}/${rel}" "${out}")"
		read -r code type <<<"${meta}"
		actual="$(sha256_file "${out}")"
		expected="$(sha256_file "${local_file}")"
		checked=$((checked + 1))
		if [[ "${code}" == "200" && "${actual}" == "${expected}" ]]; then
			pass "asset — /${rel} → 200, sha256 matches (${expected})"
		else
			fail "asset — /${rel} → ${code:-000} ${type:-<no content-type>}, sha256 ${actual:-<none>} (expected ${expected})"
		fi
	done

	if ((checked == 0)); then
		fail "assets — index.html references no files from the release directory"
		return 1
	fi
	pass "assets — checked ${checked} referenced file(s)"
	return 0
}

main() {
	if [[ $# -ne 2 ]]; then
		die "usage: verify.sh https://HOST[:PORT] RELEASE_DIR (exactly two arguments)"
	fi

	if ! parse_base_url "$1"; then
		die "invalid base URL '$1': expected https://HOST[:PORT] without a path"
	fi
	RELEASE_DIR="$2"
	if [[ ! -d "${RELEASE_DIR}" ]]; then
		die "release directory does not exist: ${RELEASE_DIR}"
	fi
	if [[ ! -f "${RELEASE_DIR}/index.html" ]]; then
		die "release has no index.html: ${RELEASE_DIR}"
	fi
	if [[ "${BASE_URL}" != https://* ]]; then
		log "WARN base URL is not https; production must be verified over TLS"
	fi

	EXPECTED_INDEX_SHA="$(sha256_file "${RELEASE_DIR}/index.html")"
	if [[ ! "${EXPECTED_INDEX_SHA}" =~ ^[0-9a-f]{64}$ ]]; then
		die "cannot compute sha256 of ${RELEASE_DIR}/index.html"
	fi
	TMP_DIR="$(mktemp -d)" || die "cannot create a temporary directory"

	log "verifying ${BASE_URL} against ${RELEASE_DIR} (anonymous GET requests only)"
	log "expected index sha256: ${EXPECTED_INDEX_SHA}"

	check_index
	check_deep_route
	check_referenced_assets

	if (( ${#FAILED_CHECKS[@]} > 0 )); then
		log "FAILED: ${#FAILED_CHECKS[@]} of ${CHECK_COUNT} check(s) failed: ${FAILED_CHECKS[*]}"
		exit 1
	fi

	log "OK: all ${CHECK_COUNT} checks passed"
	exit 0
}

# Sourcing the file (tests, ad-hoc checks) must not hit the network.
if [[ "${BASH_SOURCE[0]}" == "${0}" ]]; then
	main "$@"
fi
