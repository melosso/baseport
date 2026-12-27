#!/usr/bin/env bash
# Runs install.sh against stand-ins for systemctl, curl and the Baseport binary. Usage: bash Scripts/tests/test-install.sh
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
ROOT=$(mktemp -d)
trap 'rm -rf "$ROOT"' EXIT
mkdir -p "$ROOT/fake"

cat > "$ROOT/fake/id" <<'EOF'
#!/bin/sh
[ "${1:-}" = "-u" ] && echo 0
EOF
cat > "$ROOT/fake/curl" <<'EOF'
#!/bin/bash
OUT=""; for ((I=1; I<=$#; I++)); do [ "${!I}" = "-o" ] && { N=$((I+1)); OUT="${!N}"; }; done
case "$*" in
  *readyz*) [ "$(cat "$T/state")" = "running" ] ;;
  *api.github.com*) echo '"tag_name": "v2",' ;;
  *github.com*) [ ! -e "$T/offline" ] && cp "$T/release/$(basename "${!#}")" "$OUT" ;;
  *) exit 22 ;;
esac
EOF
cat > "$ROOT/fake/systemctl" <<'EOF'
#!/bin/bash
echo "$*" >> "$T/calls"
case "$*" in
  "show baseport.service -p WorkingDirectory --value") echo "$T/dir" ;;
  show*) case "$(cat "$T/state")" in
    running) echo "ActiveState=active SubState=running NRestarts=0" ;;
    crashed) echo "ActiveState=activating SubState=auto-restart NRestarts=1" ;; esac ;;
  start*) if grep -q CRASHES "$T/dir/Baseport"; then echo migrated > "$T/dir/baseport.db"; echo crashed > "$T/state"; else echo running > "$T/state"; fi ;;
  stop*) echo stopped > "$T/state" ;;
esac
EOF
chmod +x "$ROOT/fake/"*

binary() {
  cat <<EOF
#!/bin/sh
# $1
case "\$1" in
  version) [ "$1" = "SAME" ] && echo 2; [ "$1" = "NOICU" ] && { echo "Couldn't find a valid ICU package installed on the system." >&2; exit 134; }; exit 0 ;;
  help) echo "        backup    save" ;;
  backup) [ "$1" = "NOBACKUP" ] && { echo "Backup failed: disk"; exit 1; }
    cp baseport.db saved.db; echo "Backup created: \$PWD/saved.db" ;;
  restore) cp "\$2" baseport.db ;;
esac
EOF
}

update() {
  T="$ROOT/$1"; export T
  mkdir -p "$T/dir" "$T/bin" "$T/release" "$T/payload"
  binary "${2:-OLD}" > "$T/dir/Baseport"; chmod +x "$T/dir/Baseport"
  echo original > "$T/dir/baseport.db"; echo running > "$T/state"; : > "$T/calls"
  binary "$1" > "$T/payload/Baseport"
  tar -czf "$T/release/Baseport-v2-linux-x64.tar.gz" -C "$T/payload" .
  ( cd "$T/release" && sha256sum Baseport-v2-linux-x64.tar.gz > Baseport-v2-linux-x64.tar.gz.sha256 )
  if [ "$1" = "OFFLINE" ]; then touch "$T/offline"; fi
  if [ "$1" = "TAMPERED" ]; then echo x >> "$T/release/Baseport-v2-linux-x64.tar.gz"; fi
  RC=0
  PATH="$ROOT/fake:$PATH" BASEPORT_VERSION="${3-v2}" BASEPORT_DIR="$T/dir" BASEPORT_BIN="$T/bin" bash "$HERE/../install.sh" > "$T/out" 2>&1 < /dev/null || RC=$?
}

check() {
  if ! eval "$2"; then echo "FAIL $1: $2"; cat "$T/out"; exit 1; fi
}

update GOOD
check "update installs the new version" '[ $RC = 0 ] && grep -q GOOD "$T/dir/Baseport" && [ "$(cat "$T/state")" = running ]'
check "update backs up while stopped" 'grep -q original "$T/dir/saved.db"'
check "update leaves no spare program" '[ ! -e "$T/dir/Baseport.new" ] && [ ! -e "$T/dir/Baseport.previous" ]'

update CRASHES
check "crash restores program and database" '[ $RC = 1 ] && grep -q OLD "$T/dir/Baseport" && grep -q original "$T/dir/baseport.db"'
check "crash leaves the old version running" '[ "$(cat "$T/state")" = running ]'

update NOBACKUP
check "failed backup keeps the old version running" '[ $RC = 1 ] && grep -q OLD "$T/dir/Baseport" && [ "$(cat "$T/state")" = running ]'

update NOICU
check "missing ICU names the package" '[ $RC = 1 ] && grep -q "apt install libicu-dev" "$T/out"'

update LATEST OLD ""
check "update without a named version installs the latest" '[ $RC = 0 ] && grep -q LATEST "$T/dir/Baseport"'

update AGAIN SAME ""
check "same version changes nothing" '[ $RC = 0 ] && grep -q "already installed" "$T/out" && grep -q SAME "$T/dir/Baseport" && [ ! -e "$T/dir/saved.db" ] && ! grep -q "^stop" "$T/calls"'

update REPAIR SAME v2
check "named version installs again" '[ $RC = 0 ] && grep -q REPAIR "$T/dir/Baseport"'

for CASE in OFFLINE TAMPERED NOICU; do
  update "$CASE"
  check "$CASE never stops the service" '[ $RC = 1 ] && grep -q OLD "$T/dir/Baseport" && ! grep -q "^stop" "$T/calls"'
done

echo "install.sh: all checks passed"
