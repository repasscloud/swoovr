#!/bin/sh
# D550: the image's health check, as the Debian image's clamdcheck.sh: healthy when clamd answers PING with PONG
# (through its local socket, so it works whatever TCPAddr is). A container started with CLAMAV_NO_CLAMD=true is healthy.
set -eu
if [ "${CLAMAV_NO_CLAMD:-false}" = "true" ]; then exit 0; fi
clamdscan --ping 1 > /dev/null 2>&1 || { echo "clamd is not answering" >&2; exit 1; }
echo "clamd is up"
