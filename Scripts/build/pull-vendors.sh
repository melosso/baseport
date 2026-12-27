#!/usr/bin/env bash
# Refreshes the third-party assets served from wwwroot.
#
# Vendors third-party scripts locally so internet-facing pages stay independent.
# To update: bump a version below, run, review diff, and commit (SRI hashes verified).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
VENDOR_DIR="$ROOT/Source/Baseport/wwwroot/js/vendor"
mkdir -p "$VENDOR_DIR"

SCALAR_VERSION="1.77.0"
OAS_SCHEMA_URL="https://spec.openapis.org/oas/3.2/schema/2026-08-30"
OAS_SCHEMA_SHA256="ec53db6e114b768ff2d273b232bda210f51b70c5e57d57ac8daf7e8496a6e073"
PREACT_VERSION="10.29.8"
HTM_VERSION="3.1.1"
DOMPURIFY_VERSION="3.5.1"
INTER_VERSION="5.3.2"
PHOSPHOR_VERSION="2.1.1"

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

vendor() {
    local name="$1" version="$2" path="$3" out="$4" tarball integrity
    read -r tarball integrity < <(curl -fsSL "https://registry.npmjs.org/$name/$version" \
        | python3 -c "import sys,json; d=json.load(sys.stdin)['dist']; print(d['tarball'], d.get('integrity', ''))")
    curl -fsSL "$tarball" -o "$TMP/package.tgz"
    python3 - "$TMP/package.tgz" "$integrity" <<'PY'
import base64, hashlib, sys
algorithm, _, expected = sys.argv[2].partition("-")
if algorithm != "sha512":
    sys.exit(f"no sha512 integrity published, refusing: {sys.argv[2]!r}")
actual = base64.b64encode(hashlib.sha512(open(sys.argv[1], "rb").read()).digest()).decode()
if actual != expected:
    sys.exit("tarball does not match the registry integrity, refusing")
PY
    tar -xzf "$TMP/package.tgz" -C "$TMP" "package/$path"
    mv "$TMP/package/$path" "$VENDOR_DIR/$out"
    rm -rf "$TMP/package" "$TMP/package.tgz"
    echo "   $name@$version verified, saved wwwroot/js/vendor/$out"
}

echo "[Scalar API Reference]"
vendor "@scalar/api-reference" "$SCALAR_VERSION" "dist/browser/standalone.js" "scalar-api-reference.js"

echo "[Preact + htm]"
vendor preact "$PREACT_VERSION" "dist/preact.min.js" "preact.min.js"
vendor htm "$HTM_VERSION" "dist/htm.js" "htm.js"

echo "[DOMPurify]"
vendor dompurify "$DOMPURIFY_VERSION" "dist/purify.min.js" "purify.min.js"

echo "[OpenAPI 3.2 schema]"
curl -fsSL "$OAS_SCHEMA_URL" -o "$TMP/oas.json"
echo "$OAS_SCHEMA_SHA256  $TMP/oas.json" | sha256sum -c --quiet - || { echo "OpenAPI schema does not match its pinned hash, refusing" >&2; exit 1; }
mv "$TMP/oas.json" "$ROOT/Source/Baseport.Tests/Fixtures/oas-3.2-schema.json"
echo "   verified, saved Baseport.Tests/Fixtures/oas-3.2-schema.json"

echo "[Inter font]"
FONTS_DIR="../../fonts"
mkdir -p "$VENDOR_DIR/$FONTS_DIR"
vendor "@fontsource-variable/inter" "$INTER_VERSION" "files/inter-latin-wght-normal.woff2" "$FONTS_DIR/inter-latin.woff2"
vendor "@fontsource-variable/inter" "$INTER_VERSION" "files/inter-latin-ext-wght-normal.woff2" "$FONTS_DIR/inter-latin-ext.woff2"
vendor "@fontsource-variable/inter" "$INTER_VERSION" "LICENSE" "$FONTS_DIR/LICENSE-inter.txt"

echo "[Phosphor icons]"
vendor "@phosphor-icons/core" "$PHOSPHOR_VERSION" "assets" "../../.phosphor"
vendor "@phosphor-icons/core" "$PHOSPHOR_VERSION" "LICENSE" "$FONTS_DIR/LICENSE-phosphor.txt"
python3 "$ROOT/Scripts/build/build-icons.py" "$VENDOR_DIR/../../.phosphor" "$VENDOR_DIR/../../icons.css"
rm -rf "$VENDOR_DIR/../../.phosphor"
