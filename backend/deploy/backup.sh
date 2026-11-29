#!/usr/bin/env bash
#
# Daily PostgreSQL backup for the single-VPS deployment (runbook — backend/DEPLOY.md §7).
#
# What it does, in order:
#   1. pg_dump -Fc inside the db container via `docker compose exec -T db`.
#   2. Verifies that the archive is readable (pg_restore --list) and not empty.
#   3. Uploads it to S3-compatible object storage with rclone in a throwaway container.
#   4. Confirms the object exists remotely, then applies retention:
#        local  — keep at most LOCAL_RETENTION_DAYS (default 2) days
#        remote — keep REMOTE_RETENTION_DAYS (default 14) days
#
# Non-negotiables this script encodes:
#   * no gzip: the custom format (-Fc) is already compressed;
#   * the only copy is never left on the VPS disk — upload failure fails the run;
#   * no secret is printed: passwords stay inside the containers, rclone reads its own
#     config file, and the log names files and sizes only;
#   * any failure exits non-zero (set -euo pipefail + explicit checks), so cron and the
#     monitoring check (`systemctl status` / cron mail) can see it.
#
# Why rclone and not aws-cli: one static binary that speaks every S3-compatible provider
# (Yandex Object Storage, Selectel, MinIO, AWS) with the same config file, and it can apply
# age-based retention (`delete --min-age`) without a shell loop. The aws-cli container is
# tied to AWS semantics and needs the credentials passed as environment variables, which
# end up in `docker inspect` output.
#
# Install (root, once):
#   install -m 0755 deploy/backup.sh /usr/local/bin/barbersearch-backup
#   mkdir -p /etc/barbersearch && install -m 0600 /dev/null /etc/barbersearch/backup.env
#   # /etc/barbersearch/backup.env (root:root, 0600):
#   #   BACKUP_REMOTE=s3:barbersearch-backups/postgres
#   #   RCLONE_CONFIG=/etc/rclone/rclone.conf
#   #   BACKUP_DIR=/srv/barbersearch/backups
#   #   COMPOSE_FILE=/opt/barbersearch/backend/deploy/compose.prod.yml   # optional
#   #   ENV_FILE=/opt/barbersearch/backend/deploy/.env.production         # optional
# The last two are only needed when the checkout is not at /opt/barbersearch/backend: an
# installed copy looks next to itself first, then in that default directory.
# Cron (/etc/cron.d/barbersearch-backup):
#   17 2 * * * root /usr/local/bin/barbersearch-backup >> /var/log/barbersearch-backup.log 2>&1
#
# Restore procedure: DEPLOY.md §7. A backup that was never restored is a hypothesis.

set -euo pipefail
umask 077

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

# The deployment directory: running from deploy/ the compose and env files sit next to this
# script; installed in /usr/local/bin (the recommended cron setup) they live in the checkout.
# Explicit COMPOSE_FILE / ENV_FILE values always win.
DEPLOY_DIR="${SCRIPT_DIR}"
if [[ ! -r "${DEPLOY_DIR}/compose.prod.yml" ]]; then
	DEPLOY_DIR="${BARSERSEARCH_BACKEND_DIR:-/opt/barbersearch/backend}/deploy"
fi

# Defaults; every value can be overridden by the environment or by the env file below.
COMPOSE_FILE="${COMPOSE_FILE:-${DEPLOY_DIR}/compose.prod.yml}"
ENV_FILE="${ENV_FILE:-${DEPLOY_DIR}/.env.production}"
BACKUP_DIR="${BACKUP_DIR:-/srv/barbersearch/backups}"
BACKUP_REMOTE="${BACKUP_REMOTE:-}"
RCLONE_CONFIG="${RCLONE_CONFIG:-/etc/rclone/rclone.conf}"
RCLONE_IMAGE="${RCLONE_IMAGE:-rclone/rclone:1.71.2}"
LOCAL_RETENTION_DAYS="${LOCAL_RETENTION_DAYS:-2}"
REMOTE_RETENTION_DAYS="${REMOTE_RETENTION_DAYS:-14}"

# Optional root-owned file with the values above (mode 0600). It is read as shell
# assignments, so keep it to simple KEY=value lines.
BACKUP_ENV_FILE="${BACKUP_ENV_FILE:-/etc/barbersearch/backup.env}"
if [[ -r "${BACKUP_ENV_FILE}" ]]; then
	# shellcheck disable=SC1090
	. "${BACKUP_ENV_FILE}"
fi

log() {
	printf '%s backup: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"
}

die() {
	printf '%s backup: ERROR: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2
	exit 1
}

# Reads KEY=value from .env.production without sourcing it: the file contains secrets and
# is not a shell script. Only the database name/user are read; the password is never needed
# here because pg_dump connects over the container's local socket.
read_env_value() {
	local key="$1" fallback="$2" value
	value="$(grep -E "^${key}=" "${ENV_FILE}" | tail -n 1 | cut -d= -f2- || true)"
	printf '%s' "${value:-${fallback}}"
}

[[ -r "${COMPOSE_FILE}" ]] || die "compose file not readable: ${COMPOSE_FILE}"
[[ -r "${ENV_FILE}" ]] || die "env file not readable: ${ENV_FILE}"
[[ -n "${BACKUP_REMOTE}" ]] || die "BACKUP_REMOTE is not set (e.g. s3:barbersearch-backups/postgres)"
[[ "${LOCAL_RETENTION_DAYS}" =~ ^[1-9][0-9]*$ ]] || die "LOCAL_RETENTION_DAYS must be a positive number"
[[ "${REMOTE_RETENTION_DAYS}" =~ ^[1-9][0-9]*$ ]] || die "REMOTE_RETENTION_DAYS must be a positive number"

POSTGRES_USER="$(read_env_value POSTGRES_USER barbersearch)"
POSTGRES_DB="$(read_env_value POSTGRES_DB barbersearch)"

compose() {
	docker compose -f "${COMPOSE_FILE}" --env-file "${ENV_FILE}" "$@"
}

# One run at a time: a long pg_dump overlapping the next scheduled one would only add load.
mkdir -p "${BACKUP_DIR}"
exec 9>"${BACKUP_DIR}/.backup.lock"
if ! flock -n 9; then
	die "another backup is already running (lock: ${BACKUP_DIR}/.backup.lock)"
fi

compose ps --status running --services | grep -qx 'db' \
	|| die "service 'db' is not running; start the stack before backing up"

STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
DUMP_NAME="barbersearch-${STAMP}.dump"
DUMP_PATH="${BACKUP_DIR}/${DUMP_NAME}"
PARTIAL_PATH="${DUMP_PATH}.part"

cleanup() {
	# A failed run must not leave a half-written file that looks like a backup.
	rm -f -- "${PARTIAL_PATH}"
}
trap cleanup EXIT

log "dumping database '${POSTGRES_DB}' as role '${POSTGRES_USER}'"
compose exec -T db \
	pg_dump \
	--format=custom \
	--compress=6 \
	--no-password \
	--username="${POSTGRES_USER}" \
	--dbname="${POSTGRES_DB}" \
	> "${PARTIAL_PATH}"

[[ -s "${PARTIAL_PATH}" ]] || die "pg_dump produced an empty file"

# pg_restore --list parses the archive: a truncated or corrupt dump fails here, while the
# stack is still available to retry.
compose exec -T db pg_restore --list < "${PARTIAL_PATH}" > /dev/null \
	|| die "the dump is not a readable custom-format archive"

mv -- "${PARTIAL_PATH}" "${DUMP_PATH}"
chmod 600 "${DUMP_PATH}"
log "wrote ${DUMP_NAME} ($(wc -c < "${DUMP_PATH}") bytes)"

# Upload. rclone in a container keeps the host clean and makes the storage provider a
# config detail; the config file holds the S3 keys and stays root-only on the host.
[[ -r "${RCLONE_CONFIG}" ]] || die "rclone config not readable: ${RCLONE_CONFIG}"

log "uploading to ${BACKUP_REMOTE}"
docker run --rm \
	--volume "${BACKUP_DIR}:/backups:ro" \
	--volume "${RCLONE_CONFIG}:/config/rclone.conf:ro" \
	--env RCLONE_CONFIG=/config/rclone.conf \
	"${RCLONE_IMAGE}" \
	copy "/backups/${DUMP_NAME}" "${BACKUP_REMOTE}" --s3-no-check-bucket

# Verify the object exists remotely before deleting anything locally.
docker run --rm \
	--volume "${RCLONE_CONFIG}:/config/rclone.conf:ro" \
	--env RCLONE_CONFIG=/config/rclone.conf \
	"${RCLONE_IMAGE}" \
	lsjson "${BACKUP_REMOTE}/${DUMP_NAME}" > /dev/null \
	|| die "uploaded object is not visible in ${BACKUP_REMOTE}"
log "uploaded and verified ${DUMP_NAME}"

# Local retention: the VPS keeps a short window for a quick restore; S3 keeps the history.
find "${BACKUP_DIR}" -maxdepth 1 -type f -name 'barbersearch-*.dump' \
	-mtime "+$((LOCAL_RETENTION_DAYS - 1))" -print -delete \
	| while read -r removed; do log "removed local ${removed}"; done

# Remote retention: whole days since the object was written.
docker run --rm \
	--volume "${RCLONE_CONFIG}:/config/rclone.conf:ro" \
	--env RCLONE_CONFIG=/config/rclone.conf \
	"${RCLONE_IMAGE}" \
	delete "${BACKUP_REMOTE}" --min-age "${REMOTE_RETENTION_DAYS}d" --include '*.dump'

log "done: ${DUMP_NAME} lives ${LOCAL_RETENTION_DAYS} day(s) locally and ${REMOTE_RETENTION_DAYS} day(s) in ${BACKUP_REMOTE}"
