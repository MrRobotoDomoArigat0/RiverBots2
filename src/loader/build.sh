#!/usr/bin/env bash
# Cross-compile the River Bots winhttp.dll proxy loader (x64) with llvm-mingw/clang.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
# Optional: set MINGW to an unpacked llvm-mingw folder if the cross compiler is not already on PATH.
if [ -n "${MINGW:-}" ]; then
    export PATH="$MINGW/bin:$PATH"
fi

CC="${CC:-x86_64-w64-mingw32-clang}"
WINDRES="${WINDRES:-x86_64-w64-mingw32-windres}"
OUT="${OUT:-$ROOT/../../build/winhttp.dll}"

mkdir -p "$(dirname "$OUT")"
TMP="$(dirname "$OUT")"
"$WINDRES" --codepage=1252 -O coff -i "$ROOT/winhttp.rc" -o "$TMP/winhttp.res"

"$CC" -shared -O2 -Wall -Wextra -Wno-unused-parameter \
    -fno-strict-aliasing \
    -Wl,--enable-stdcall-fixup \
    -Wl,--out-implib,"$TMP/libwinhttp_proxy.a" \
    -o "$OUT" \
    "$ROOT/winhttp.c" \
    "$ROOT/log.c" \
    "$ROOT/path.c" \
    "$ROOT/iat.c" \
    "$ROOT/mono.c" \
    "$ROOT/exports.c" \
    "$TMP/winhttp.res" \
    "$ROOT/winhttp.def" \
    -lkernel32 -luser32

echo "Built $OUT"
ls -la "$OUT"
# Show imports so we can confirm we didn't pull unexpected deps
if command -v llvm-readobj >/dev/null; then
    llvm-readobj --coff-imports "$OUT" | head -80
elif command -v x86_64-w64-mingw32-objdump >/dev/null; then
    x86_64-w64-mingw32-objdump -p "$OUT" | sed -n '/DLL Name/,/DLL Name/p; /DLL Name/p' | head
fi
