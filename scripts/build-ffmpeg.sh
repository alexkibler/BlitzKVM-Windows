#!/usr/bin/env bash
# Reproducibly cross-build the minimal LGPL FFmpeg the Windows client redistributes:
# only avcodec/avutil/swscale with the H.264/HEVC decoders and D3D11VA. No external
# libraries are linked, so the corresponding source is the FFmpeg release tarball
# plus this script. Runs on x86_64 Linux (WSL is fine); needs make, a host C
# compiler, perl, curl, xz and sha256sum. Nothing is installed system-wide.
#
#   scripts/build-ffmpeg.sh [output-dir]
#
# Environment: BLITZKVM_FFMPEG_WORK (default ~/.local/share/blitzkvm-ffmpeg)
# holds downloads/ and build trees. Existing downloads are reused only if the
# pinned SHA-256 matches.
set -euo pipefail

FFMPEG_VERSION=8.1.3
FFMPEG_SHA256=7138d28c96d9d3e3af4ee3d8cad72741f8ffb40da90c1112235dea3ecd3178a3
# Signed by the FFmpeg release signing key FCF986EA15E6E293A5644F10B4322F04D67658D8 (verified when pinned).
NASM_VERSION=3.02
NASM_SHA256=87336eba53b4acfe917424ab5d500d2b0054d9f5148d35c2273ccf2cfb712f0d
LLVM_MINGW_TAG=20261117
LLVM_MINGW=llvm-mingw-$LLVM_MINGW_TAG-ucrt-ubuntu-22.04-x86_64
LLVM_MINGW_SHA256=e7a15a49a2ea95e9f3d8a9d0cfabe5052a4b10fb4777cc54de5a8c27b64bb701

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
work=${BLITZKVM_FFMPEG_WORK:-$HOME/.local/share/blitzkvm-ffmpeg}
out=$(realpath -m "${1:-$work/out}")
downloads=$work/downloads
mkdir -p "$downloads" "$work/build"

fetch() { # url sha256
    local file=$downloads/$(basename "$1")
    if [[ ! -f $file ]] || ! echo "$2  $file" | sha256sum -c --status; then
        curl -fsSL "$1" -o "$file.partial" && mv "$file.partial" "$file"
    fi
    echo "$2  $file" | sha256sum -c --quiet || { echo "Checksum mismatch for $file; refusing to build." >&2; exit 1; }
}
fetch "https://ffmpeg.org/releases/ffmpeg-$FFMPEG_VERSION.tar.xz" "$FFMPEG_SHA256"
fetch "https://www.nasm.us/pub/nasm/releasebuilds/$NASM_VERSION/nasm-$NASM_VERSION.tar.xz" "$NASM_SHA256"
fetch "https://github.com/mstorsjo/llvm-mingw/releases/download/$LLVM_MINGW_TAG/$LLVM_MINGW.tar.xz" "$LLVM_MINGW_SHA256"

build=$work/build
toolchain=$build/$LLVM_MINGW
if [[ ! -x $toolchain/bin/x86_64-w64-mingw32-clang ]]; then
    rm -rf "$toolchain"; tar -xJf "$downloads/$LLVM_MINGW.tar.xz" -C "$build"
fi
nasm=$build/nasm-install/bin/nasm
if [[ ! -x $nasm ]]; then
    rm -rf "$build/nasm-$NASM_VERSION"; tar -xJf "$downloads/nasm-$NASM_VERSION.tar.xz" -C "$build"
    (cd "$build/nasm-$NASM_VERSION" && ./configure --prefix="$build/nasm-install" >/dev/null && make -j"$(nproc)" >/dev/null && make install >/dev/null)
fi

src=$build/ffmpeg-$FFMPEG_VERSION
rm -rf "$src" "$out"; tar -xJf "$downloads/ffmpeg-$FFMPEG_VERSION.tar.xz" -C "$build"
export PATH=$toolchain/bin:$PATH
export SOURCE_DATE_EPOCH=$(stat -c %Y "$src/VERSION" 2>/dev/null || echo 0)
config=(
    --prefix="$out" --target-os=mingw32 --arch=x86_64 --enable-cross-compile
    --cross-prefix=x86_64-w64-mingw32- --cc=x86_64-w64-mingw32-clang --cxx=x86_64-w64-mingw32-clang++
    --x86asmexe="$nasm" --pkg-config=false --extra-version=blitzkvm
    --disable-everything --disable-autodetect --disable-debug --disable-doc --disable-programs
    --disable-network --disable-avformat --disable-avdevice --disable-avfilter --disable-swresample
    --enable-shared --disable-static --enable-w32threads
    --enable-avcodec --enable-avutil --enable-swscale
    --enable-decoder=h264,hevc --enable-d3d11va
    --enable-hwaccel=h264_d3d11va,h264_d3d11va2,hevc_d3d11va,hevc_d3d11va2
)
(cd "$src" && ./configure "${config[@]}" >"$build/configure.log" 2>&1) || { tail -40 "$build/configure.log" >&2; exit 1; }
grep -q '^CONFIG_GPL=yes' "$src/ffbuild/config.mak" && { echo "GPL components enabled; refusing." >&2; exit 1; }
grep -q '^CONFIG_NONFREE=yes' "$src/ffbuild/config.mak" && { echo "Nonfree components enabled; refusing." >&2; exit 1; }
make -C "$src" -j"$(nproc)" >"$build/make.log" 2>&1 || { tail -40 "$build/make.log" >&2; exit 1; }
make -C "$src" install >/dev/null

# Licence, exact build description and the complete corresponding source.
mkdir -p "$out/licenses" "$out/source"
cp "$src/COPYING.LGPLv2.1" "$out/licenses/COPYING.LGPLv2.1"
cp "$src/LICENSE.md" "$out/licenses/LICENSE.md"
cp "$downloads/ffmpeg-$FFMPEG_VERSION.tar.xz" "$out/source/"
cp "${BASH_SOURCE[0]}" "$out/source/build-ffmpeg.sh"
{
    echo "FFmpeg $FFMPEG_VERSION (LGPL v2.1 or later), built by BlitzKVM Windows from the unmodified release tarball."
    echo "Source: https://ffmpeg.org/releases/ffmpeg-$FFMPEG_VERSION.tar.xz"
    echo "Source SHA-256: $FFMPEG_SHA256"
    echo "Toolchain: $LLVM_MINGW (SHA-256 $LLVM_MINGW_SHA256); NASM $NASM_VERSION (SHA-256 $NASM_SHA256)"
    echo "No patches were applied. No third-party libraries are linked."
    echo "Rebuild: run source/build-ffmpeg.sh on x86_64 Linux; replace the DLLs next to BlitzKvm.App.exe to use a modified build."
    echo
    echo "configure ${config[*]//$out/<prefix>}" | sed "s#$nasm#<nasm>#"
} >"$out/licenses/BUILD-INFO.txt"
echo "FFmpeg $FFMPEG_VERSION installed to $out"
