#!/bin/sh
# D467 (#376, D379): ClamAV signature freshness marker, observe-only.
#
# Wraps the pinned ClamAV image's own /init. Instead of freshclam's daemon timer, this script runs freshclam once per
# interval (24 h / FRESHCLAM_CHECKS, so 2 hours with FRESHCLAM_CHECKS=12) and records the result by exit code:
#   0 or 1 (updated, or already up to date) -> $status/.swoovr-last-check   checked_at, daily version, daily_built, result=ok
#   anything else                           -> $status/.swoovr-last-error   failed_at, exit code
# ClamAV 1.5.4 has OnUpdateExecute and OnErrorExecute but no hook for "already up to date", so an unchanged database
# would never refresh the time; the exit code covers both success cases. The API reads the marker (read-only mount) and
# reports Fresh / Stale (24 h) / Expired (96 h). Nothing here blocks scanning or uploads.
#
# The status directory is its own small volume, so the API never needs access to the signature database.
# Usage: swoovr-clamav.sh            start the freshness loop, then exec the image's /init (the container entrypoint)
#        swoovr-clamav.sh check-once run one freshclam check and record it (operators; also used by the deploy tests)
# Plain POSIX sh with the image's own tools only (date, head, tr, cut, mv, chmod, sleep).
set -eu

db="${SWOOVR_CLAMAV_DB:-/var/lib/clamav}"
status="${SWOOVR_CLAMAV_STATUS:-/var/lib/swoovr-freshness}"
freshclam_bin="${SWOOVR_FRESHCLAM:-freshclam}"

utc_now() { date -u +%Y-%m-%dT%H:%M:%SZ; }

# The `daily` database version from its 512-byte header (`ClamAV-VDB:date:VERSION:...`); empty when unreadable.
daily_version() {
  for file in "$db/daily.cld" "$db/daily.cvd"; do
    if [ -f "$file" ]; then
      version=$(head -c 512 "$file" | tr '\n' ' ' | cut -d: -f3 | tr -cd '0-9' | cut -c1-12)
      if [ -n "$version" ]; then printf '%s' "$version"; return 0; fi
    fi
  done
  return 0
}

# When the `daily` database was built (header field 2, `DD Mon YYYY HH-MM +ZZZZ`), so a database that a successful
# check didn't move forward can be told apart from updater errors (#376). Plain characters only; empty when unreadable.
daily_built() {
  for file in "$db/daily.cld" "$db/daily.cvd"; do
    if [ -f "$file" ]; then
      built=$(head -c 512 "$file" | tr '\n' ' ' | cut -d: -f2 | tr -cd 'A-Za-z0-9 +-' | cut -c1-32)
      if [ -n "$built" ]; then printf '%s' "$built"; return 0; fi
    fi
  done
  return 0
}

# Atomic replace, world-readable (the API runs as a different user).
write_marker() {
  name="$1"; shift
  tmp="$status/.$name.tmp.$$"
  printf '%s\n' "$@" > "$tmp"
  chmod 0644 "$tmp"
  mv -f "$tmp" "$status/$name"
}

check_once() {
  mkdir -p "$status"
  chmod 0755 "$status"
  set +e
  "$freshclam_bin" --foreground --stdout --user=clamav
  code=$?
  set -e
  case "$code" in
    # freshclam 1.5.4 exits 0 both after an update and when already up to date (checked 29 November 2026); 1 is
    # accepted too, as libfreshclam's "up to date" code.
    0|1) write_marker .swoovr-last-check "checked_at=$(utc_now)" "daily=$(daily_version)" "daily_built=$(daily_built)" "result=ok" ;;
    *) write_marker .swoovr-last-error "failed_at=$(utc_now)" "exit_code=$code"
       echo "swoovr-clamav: freshclam failed with exit code $code" >&2 ;;
  esac
  return 0
}

interval_seconds() {
  checks="${FRESHCLAM_CHECKS:-1}"
  case "$checks" in ''|*[!0-9]*) checks=1 ;; esac
  if [ "$checks" -lt 1 ]; then checks=1; fi
  if [ "$checks" -gt 50 ]; then checks=50; fi
  echo $((86400 / checks))
}

loop() {
  interval=$(interval_seconds)
  # /init downloads the first database before clamd opens its socket; checking earlier would race that download.
  while [ ! -S /run/clamav/clamd.sock ] && [ ! -S /tmp/clamd.sock ]; do sleep 10; done
  while true; do
    check_once || echo "swoovr-clamav: freshness check could not run" >&2
    sleep "$interval"
  done
}

case "${1:-}" in
  check-once) check_once ;;
  "")
    # The image's own freshclam daemon is replaced by the loop above (same freshclam, same freshclam.conf, so
    # NotifyClamd still reloads clamd after an update).
    export CLAMAV_NO_FRESHCLAMD=true
    loop &
    exec /init
    ;;
  *) exec /init "$@" ;;
esac
