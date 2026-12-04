#!/bin/sh
# D550 (#230, D395): the entrypoint of Swoovr's ClamAV image, standing in for the Debian clamav/clamav image's /init with
# the parts of its contract the stack uses. The D467 freshness wrapper (swoovr-clamav.sh) sets CLAMAV_NO_FRESHCLAMD=true
# and execs this.
#   CLAMD_CONF_<Option>=<value>, FRESHCLAM_CONF_<Option>=<value>  set clamd.conf / freshclam.conf options
#   CLAMAV_NO_FRESHCLAMD=true   don't start freshclam's own update daemon (the D467 loop runs freshclam instead)
#   CLAMAV_NO_CLAMD=true        don't start clamd
#   FRESHCLAM_CHECKS=<n>        update checks a day for freshclam's daemon (default 1)
#   CLAMD_STARTUP_TIMEOUT=<s>   how long to wait for clamd's socket (default 1800)
#   /init <command> [args]      run that command instead (for example `clamscan --version`)
#   /init -<clamd option> ...   run clamd with those options
# Runs as the unprivileged `clamav` user. Unlike the Debian image, the configuration is rebuilt from the image's base
# files on every start (a restart never repeats an option), and the container ends when clamd ends, so the restart
# policy restarts a crashed scanner instead of leaving a running container that can't scan.
set -eu

conf=/etc/clamav

# Copies the base file and applies the PREFIX* variables: each replaces any line for that option, commented or not.
configure() {
  prefix="$1"; base="$2"; target="$3"
  tmp="$target.tmp.$$"
  cp "$base" "$tmp"
  env | grep "^$prefix" | while IFS='=' read -r key value; do
    option="${key#"$prefix"}"
    case "$option" in ''|*[!A-Za-z0-9]*) echo "init: ignoring $key (not an option name)" >&2; continue ;; esac
    grep -v -E "^#?$option( |\$)" "$tmp" > "$tmp.next" || true
    printf '%s %s\n' "$option" "$value" >> "$tmp.next"
    mv -f "$tmp.next" "$tmp"
  done
  mv -f "$tmp" "$target"
}

configure CLAMD_CONF_ "$conf/clamd.conf.base" "$conf/clamd.conf"
configure FRESHCLAM_CONF_ "$conf/freshclam.conf.base" "$conf/freshclam.conf"

# A command (not an option): run it in place of the servers.
if [ "$#" -gt 0 ] && [ "${1#-}" = "$1" ] && command -v "$1" > /dev/null 2>&1; then
  exec "$@"
fi
if [ "$#" -gt 0 ]; then
  exec clamd "$@"
fi

# clamd refuses to start without signatures: download them first (a new volume), without testing or notifying clamd.
if [ ! -f /var/lib/clamav/main.cvd ] && [ ! -f /var/lib/clamav/main.cld ]; then
  echo "init: downloading the initial signature database"
  sed -e 's|^\(TestDatabases \)|#\1|' -e 's|^\(NotifyClamd \)|#\1|' -e '$a TestDatabases no' "$conf/freshclam.conf" > /tmp/freshclam-initial.conf
  freshclam --foreground --stdout --config-file=/tmp/freshclam-initial.conf
  rm -f /tmp/freshclam-initial.conf
fi

pids=""
# shellcheck disable=SC2329 # called by the trap below
stop() {
  # Only the servers started here; the D467 loop (inherited from the wrapper) ends with the container.
  # shellcheck disable=SC2086
  if [ -n "$pids" ]; then kill -TERM $pids 2> /dev/null; wait $pids; fi
  exit 0
}
trap stop TERM INT

if [ "${CLAMAV_NO_FRESHCLAMD:-false}" != "true" ]; then
  echo "init: starting freshclam (${FRESHCLAM_CHECKS:-1} checks a day)"
  freshclam --checks="${FRESHCLAM_CHECKS:-1}" --daemon --foreground --stdout &
  pids="$pids $!"
fi

if [ "${CLAMAV_NO_CLAMD:-false}" = "true" ]; then
  # Nothing to wait for but freshclam (or nothing at all): keep the container up until it's stopped.
  while true; do sleep 3600 & wait $!; done
fi

rm -f /tmp/clamd.sock /run/clamav/clamd.sock
echo "init: starting clamd"
clamd --foreground &
clamd_pid=$!
pids="$pids $clamd_pid"
waited=0
while [ ! -S /tmp/clamd.sock ] && [ ! -S /run/clamav/clamd.sock ]; do
  if ! kill -0 "$clamd_pid" 2> /dev/null; then echo "init: clamd stopped before it opened its socket" >&2; exit 1; fi
  if [ "$waited" -ge "${CLAMD_STARTUP_TIMEOUT:-1800}" ]; then echo "init: clamd didn't open its socket in time" >&2; exit 1; fi
  sleep 1; waited=$((waited + 1))
done
echo "init: clamd is listening"

# The container lives as long as clamd does.
set +e
wait "$clamd_pid"
code=$?
echo "init: clamd exited with code $code" >&2
stop_others=""
for pid in $pids; do [ "$pid" != "$clamd_pid" ] && stop_others="$stop_others $pid"; done
# shellcheck disable=SC2086
[ -n "$stop_others" ] && kill -TERM $stop_others 2> /dev/null
exit "$code"
