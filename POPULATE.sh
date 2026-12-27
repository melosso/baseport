#!/bin/bash
# Seeds a running Baseport with a demo workspace. Needs the instance's database
# file: schema goes through the admin API, the rows go straight into SQLite.
#
# On a fresh instance the script reads the one-time credentials from the log
# automatically; override with NAME=value arguments:
#
#   ./POPULATE.sh ADMIN_USER=admin-xxx ADMIN_PASSWORD=xxx
#   BASE_URL=http://localhost:8080 SCALE=0.02 ./POPULATE.sh
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"

REST=()
for arg in "$@"; do
    case "$arg" in
        [A-Za-z_]*=*) export "$arg" ;;
        --*) REST+=("$arg") ;;
        *) echo "Unknown argument: $arg. Overrides are NAME=value, see the header of this script." >&2; exit 2 ;;
    esac
done

BASE_URL="${BASE_URL:-http://localhost:5000}"
ADMIN_USER="${ADMIN_USER:-}"
ADMIN_PASSWORD="${ADMIN_PASSWORD:-}"
ADMIN_NEW_PASSWORD="${ADMIN_NEW_PASSWORD:-baseport-dev-password}"
DB_PATH="${DB_PATH:-$HERE/Source/Baseport/baseport.db}"
SCALE="${SCALE:-1}"

command -v python3 >/dev/null || { echo "python3 is required." >&2; exit 1; }

BASE_URL="$BASE_URL" ADMIN_USER="$ADMIN_USER" ADMIN_PASSWORD="$ADMIN_PASSWORD" \
ADMIN_NEW_PASSWORD="$ADMIN_NEW_PASSWORD" \
python3 "$HERE/Scripts/demo/populate.py" --db "$DB_PATH" --scale "$SCALE" ${REST[@]+"${REST[@]}"}
