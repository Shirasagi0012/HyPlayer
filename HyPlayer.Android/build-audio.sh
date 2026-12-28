#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
root="$PWD"
ndk="${ANDROID_NDK_HOME:-${ANDROID_HOME:-$HOME/Android/Sdk}/ndk/27.0.12077973}"
export PATH="$ndk/toolchains/llvm/prebuilt/linux-x86_64/bin:$PATH"
cc=aarch64-linux-android26-clang
work="$root/obj/audio"
mkdir -p "$work"
cd "$work"
if [[ ! -f ffmpeg-7.1.2/libavutil/libavutil.a ]]; then
    if [[ ! -f ffmpeg-7.1.2.tar.xz ]]; then
        curl -fL https://ffmpeg.org/releases/ffmpeg-7.1.2.tar.xz -o ffmpeg-7.1.2.tar.xz
    fi
    echo "089bc60fb59d6aecc5d994ff530fd0dcb3ee39aa55867849a2bbc4e555f9c304  ffmpeg-7.1.2.tar.xz" | sha256sum -c -
    tar xf ffmpeg-7.1.2.tar.xz
    cd ffmpeg-7.1.2
    ./configure --target-os=android --arch=aarch64 --enable-cross-compile --enable-pic \
        --cc="$cc" --ar=llvm-ar --ranlib=llvm-ranlib --strip=llvm-strip --nm=llvm-nm \
        --disable-autodetect --disable-everything --disable-programs --disable-doc --disable-debug \
        --disable-avdevice --disable-avfilter --disable-swscale --disable-postproc \
        --enable-protocol=file,http,tcp --enable-demuxer=mp3,flac,mov,aac,ogg,wav,asf \
        --enable-parser=aac,flac,mpegaudio,opus,vorbis \
        --enable-decoder=mp3float,flac,aac,alac,vorbis,opus,pcm_s16le,pcm_s24le,pcm_s32le,pcm_f32le,wmav2
    make -j"${JOBS:-8}"
fi
cd "$work/ffmpeg-7.1.2"
"$cc" -O2 -fPIC -shared -I. "$root/../HyPlayer.Native/audio/hyplayer_audio.c" \
    libavformat/libavformat.a libavcodec/libavcodec.a libswresample/libswresample.a libavutil/libavutil.a \
    -Wl,--no-undefined,-z,max-page-size=16384,--exclude-libs,ALL -lm -ldl -llog -latomic -o "$work/libhyplayer_audio.so"
