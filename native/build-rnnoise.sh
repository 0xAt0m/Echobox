#!/bin/sh
# Compile rnnoise.dll (Windows x64) depuis les sources de native/rnnoise (RNNoise v0.1.1, licence BSD,
# voir native/rnnoise/COPYING). Utilisé par le workflow de release ; nécessite gcc-mingw-w64-x86-64.
set -e
cd "$(dirname "$0")/rnnoise"
mkdir -p ../bin
x86_64-w64-mingw32-gcc -O2 -shared -DWIN32 -DRNNOISE_BUILD -DDLL_EXPORT -D_USE_MATH_DEFINES \
  -Iinclude src/*.c -o ../bin/rnnoise.dll -static-libgcc -s -Wl,--no-insert-timestamp
echo "rnnoise.dll : $(wc -c < ../bin/rnnoise.dll) octets"
