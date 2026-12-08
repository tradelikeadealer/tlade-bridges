#!/usr/bin/env bash
# TLADe Terminal for MotiveWave: compile the calc library and the study into one jar, dist/TLADeTerminalMW.jar.
#
#   bash tools/indicatorV3/mw/build.sh
#
# Java 25 bytecode (class file major 69), compiled with the JDK 26 kept in %LOCALAPPDATA%\tlade-build: MotiveWave on
# macOS ships Java 25 and silently ignores a Java 26 class (no study in the list, no error, no log; found 18/9/2026).
# Overrides: TLADE_JDK (the JDK folder), MW_SDK (mwave_sdk.jar).
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
LOCAL="${LOCALAPPDATA:-$HOME/AppData/Local}"
JDK="${TLADE_JDK:-$LOCAL/tlade-build/jdk-26.0.2+0}"
SDK="${MW_SDK:-/c/Program Files (x86)/MotiveWave/lib/mwave_sdk.jar}"
JAVAC="$JDK/bin/javac"; JAR="$JDK/bin/jar"
[ -x "$JAVAC" ] || [ -x "$JAVAC.exe" ] || { echo "javac not found in $JDK" >&2; exit 1; }
[ -f "$SDK" ] || { echo "mwave_sdk.jar not found: $SDK" >&2; exit 1; }

cd "$HERE"
rm -rf build
mkdir -p build/classes build/check dist

# The calc library (not its tests: calc/test) and the study.
"$JAVAC" --release 25 -encoding UTF-8 -nowarn -cp "$SDK" -d build/classes calc/tlade/calc/*.java TLADeTerminalMW.java
"$JAR" cf dist/TLADeTerminalMW.jar -C build/classes .

# Every class in the jar must be major 69 (Java 25).
(cd build/check && "$JAR" xf ../../dist/TLADeTerminalMW.jar)
bad=0; n=0
while IFS= read -r f; do
  n=$((n + 1))
  major=$(od -An -j6 -N2 -tu1 "$f" | awk '{print $1 * 256 + $2}')
  echo "major $major  ${f#build/check/}"
  [ "$major" = "69" ] || bad=$((bad + 1))
done < <(find build/check -name '*.class' | sort)
rm -rf build/check
echo "classes: $n, not major 69: $bad"
[ "$bad" = "0" ] || { echo "FAIL: a class is not Java 25 bytecode" >&2; exit 1; }
echo "OK dist/TLADeTerminalMW.jar"
