#!/usr/bin/env bash
# usage: record.sh [OUTPUT], needs the .NET SDK, Node, Python 3 and curl
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/../.." && pwd)
OUT=$(realpath -m "${1:-$ROOT/.github/assets/baseport.gif}")
CACHE=${BASEPORT_RECORD_DIR:-$HOME/.cache/baseport-record}
export PORT=${BASEPORT_RECORD_PORT:-8096} WORK=$CACHE/work
export ADMIN_NEW_PASSWORD=recording-password-2027 BASE_URL=http://localhost:$PORT

curl -s -o /dev/null "$BASE_URL" && { echo "port $PORT is in use, set BASEPORT_RECORD_PORT" >&2; exit 1; }

rm -rf "$WORK"; mkdir -p "$WORK/frames"
dotnet publish "$ROOT/Source/Baseport" -c Release -o "$WORK/app" --nologo -v quiet &
npm install --prefix "$CACHE" --no-audit --no-fund --silent playwright@1.66.1 ffmpeg-static@5.2.0
"$CACHE/node_modules/.bin/playwright" install chromium
wait $!

cp "$ROOT/Source/Baseport/appsettings.json" "$WORK/app/"
cd "$WORK/app"
./Baseport --urls "$BASE_URL" > "$WORK/baseport.log" 2>&1 &
trap 'kill %?urls 2>/dev/null' EXIT
for _ in $(seq 1 60); do curl -sf "$BASE_URL/api/readyz" >/dev/null && break; sleep 0.5; done

seeded=$(grep -m1 'one-time admin account' "$WORK/baseport.log")
ADMIN_USER=$(sed -E 's/.*Username: +([^ ]+) .*/\1/' <<< "$seeded")
ADMIN_PASSWORD=$(sed -E 's/.*Password: +([^ ]+)\. .*/\1/' <<< "$seeded")
export ADMIN_USER ADMIN_PASSWORD
python3 "$ROOT/Scripts/demo/populate.py" --db "$WORK/app/baseport.db" --scale 0.25 > "$WORK/populate.log"
./Baseport accounts rename "$ADMIN_USER" admin

cp "$ROOT/.github/assets/record.mjs" "$CACHE/record.mjs"
node "$CACHE/record.mjs"

FFMPEG=$CACHE/node_modules/ffmpeg-static/ffmpeg
"$FFMPEG" -y -v error -framerate 25 -i "$WORK/frames/%04d.png" \
  -vf "split[a][b];[a]palettegen=stats_mode=full[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle" "$OUT"
for still in "$WORK"/screenshot*.png; do
  "$FFMPEG" -y -v error -i "$still" -quality 92 "$(dirname "$OUT")/$(basename "$still" .png).webp"
done
du -h "$OUT" "$(dirname "$OUT")"/screenshot*.webp
