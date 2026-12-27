#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
# ./scripts/check.sh runs everything. Name sections to run only those: scripts, images, dotnet. .github/workflows/checks.yml
# runs one section per job (D560); together they are the whole gate.
for section in "$@"; do
  case "$section" in scripts|images|dotnet) ;; *) echo "Usage: $(basename "$0") [scripts] [images] [dotnet]" >&2; exit 2 ;; esac
done
sections=" ${*:-scripts images dotnet} "
wants() { [[ "$sections" == *" $1 "* ]]; }
# D501: anything the gate skipped or could not run is printed again at the very end, pass or fail, so it can't scroll away.
# Bash 3.2-compatible (macOS /bin/bash): no negative array subscripts, and no "${notices[@]}" while the array is empty.
notices=()
notice() { notices+=("$1"); echo "$1"; }
print_notices() { if ((${#notices[@]})); then echo; echo '==== check.sh notices (not run, or run without full data) ===='; printf '%s\n' "${notices[@]}"; fi; }
trap print_notices EXIT

if wants scripts; then
python3 scripts/check_naming.py
python3 -m unittest discover -s tests/backups -p 'test_*.py'
python3 -m unittest discover -s tests/zammad -p 'test_*.py'
python3 -m unittest discover -s tests/deploy -p 'test_*.py'
python3 -m unittest discover -s tests/uat -p 'test_*.py'
python3 scripts/check_design.py --check
python3 scripts/check_version.py
python3 -m unittest discover -s tests/release -p 'test_*.py'
python3 scripts/keycloak_realms.py
node --test tests/auth/owned-runner.test.cjs tests/local-platform/*.test.mjs tests/auth-harness/*.test.mjs tests/appearance/*.test.cjs tests/meeting/*.test.cjs
fi

if wants images; then
# Photo screening service (services/image-moderation, Python). Its tests use fake engines (no models, no network) but need
# its own virtual environment (services/image-moderation/README.md, "Native setup and tests").
# D501: the skip is loud and repeated in the final summary; SWOOVR_REQUIRE_IMAGE_MODERATION=1 makes it a failure.
if [[ -x services/image-moderation/.venv/bin/python ]]; then
  (cd services/image-moderation && .venv/bin/python -m ruff check app tests scripts && .venv/bin/python -m pytest -q)
else
  venv='cd services/image-moderation && python3.12 -m venv .venv && .venv/bin/pip install -r requirements.in -r requirements-dev.txt'
  if [[ "${SWOOVR_REQUIRE_IMAGE_MODERATION:-}" == 1 ]]; then
    notice "FAILED: image-moderation tests are required (SWOOVR_REQUIRE_IMAGE_MODERATION=1) but there is no venv — create it with: $venv"
    exit 1
  fi
  notice "SKIPPED: image-moderation tests (no venv) — create it with: $venv"
fi
fi

if wants dotnet; then
# D501: the NuGet vulnerability audit is on. A known moderate, high or critical vulnerability in any package, direct or
# transitive, fails the gate (NU1902-NU1904 are errors). If the vulnerability data can't be fetched (offline: NU1900, or
# NU1905 for a source without data), restore goes on and the gate prints a WARN, here and in the final summary.
restore_log=$(mktemp)
dotnet restore Swoovr.Local.sln --ignore-failed-sources -p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=moderate \
  '-p:WarningsAsErrors=NU1902%3BNU1903%3BNU1904' '-p:WarningsNotAsErrors=NU1900%3BNU1905' 2>&1 | tee "$restore_log"
if grep -Eq 'NU190[05]' "$restore_log"; then
  notice 'WARN: NuGet audit could not run (offline): no vulnerability data, so vulnerable packages were NOT checked'
fi
rm -f "$restore_log"
dotnet build Swoovr.Local.sln --no-restore --configuration Release
node --test tests/policies/startup.test.cjs tests/hosting/*.test.cjs
# Persistence checks use the local PostgreSQL container when it is running (./scripts/docker-local.sh up);
# otherwise Swoovr.Checks prints a SKIP line. Each run uses its own throwaway database.
# SWOOVR_CHECK_PERSISTENCE=0 skips them regardless (the release gate, D383: a release must not depend on the state of
# this machine's local Docker stack, which GitHub and a clean checkout do not have).
if [[ "${SWOOVR_CHECK_PERSISTENCE:-}" == 0 ]]; then
  unset SWOOVR_TEST_DATABASE
elif [[ -z "${SWOOVR_TEST_DATABASE:-}" && -f .local/docker.env ]] && grep -q '^SWOOVR_DB_PASSWORD=' .local/docker.env \
  && (exec 3<>/dev/tcp/127.0.0.1/5433) 2>/dev/null; then
  SWOOVR_TEST_DATABASE="Host=127.0.0.1;Port=5433;Database=swoovr;Username=swoovr;Password=$(grep '^SWOOVR_DB_PASSWORD=' .local/docker.env | cut -d= -f2)"
  export SWOOVR_TEST_DATABASE
fi
dotnet run --project tests/Swoovr.Checks --no-build --configuration Release
python3 scripts/smoke.py
python3 scripts/prototype_smoke.py
python3 scripts/connection_smoke.py
fi

git diff --check
git diff --cached --check
