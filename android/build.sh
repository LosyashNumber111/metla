#!/usr/bin/env bash
# Gradle-free reproducible build: aapt2 + javac + d8 + zipalign + apksigner.
# Usage: bash build.sh   (from Git Bash). Output: out/Metla-Android.apk and ../docs/Metla-Android.zip
set -euo pipefail
cd "$(dirname "$0")"

SDK="${METLA_SDK:-$LOCALAPPDATA/Android/Sdk}"
BT="$SDK/build-tools/35.0.0"
JAR="$SDK/platforms/android-35/android.jar"
[ -f "$JAR" ] || { echo "android.jar not found under $SDK" >&2; exit 1; }

rm -rf build && mkdir -p build/gen build/classes build/dex out
# aapt2 cannot open non-ASCII absolute paths (user profile is Cyrillic): use local copies via relative paths.
cp "$JAR" build/android.jar && JAR=build/android.jar
cp "$BT/core-lambda-stubs.jar" build/lambda-stubs.jar

# Release keystore (created once; password is generated and kept in keystore/keystore.properties — never publish).
PROPS=keystore/keystore.properties
if [ ! -f "$PROPS" ]; then
  mkdir -p keystore
  PASS=$(python -c "import secrets;print(secrets.token_urlsafe(24))")
  keytool -genkeypair -keystore keystore/metla-release.p12 -storetype PKCS12 -alias metla \
    -keyalg RSA -keysize 3072 -validity 10000 -storepass "$PASS" -keypass "$PASS" \
    -dname "CN=Metla, O=Metla, C=RU" >/dev/null
  printf 'storeFile=metla-release.p12\nkeyAlias=metla\nstorePassword=%s\nkeyPassword=%s\n' "$PASS" "$PASS" > "$PROPS"
fi
PASS=$(sed -n 's/^storePassword=//p' "$PROPS" | tr -d '\r')

"$BT/aapt2" compile --dir res -o build/res.zip
"$BT/aapt2" link -I "$JAR" --manifest AndroidManifest.xml --java build/gen \
  --min-sdk-version 26 --target-sdk-version 35 --version-code 1 --version-name 1.0 -o build/base.apk build/res.zip

javac -nowarn -Xlint:-options -encoding UTF-8 -source 8 -target 8 -bootclasspath "$JAR;build/lambda-stubs.jar" -d build/classes \
  $(find src build/gen -name '*.java')
"$BT/d8.bat" --release --min-api 26 --lib "$JAR" --output build/dex $(find build/classes -name '*.class')

cp build/base.apk build/unsigned.apk
jar -u -M -f build/unsigned.apk -C build/dex classes.dex
"$BT/zipalign.exe" -p -f 4 build/unsigned.apk build/aligned.apk
"$BT/apksigner.bat" sign --ks keystore/metla-release.p12 --ks-key-alias metla --ks-pass "pass:$PASS" \
  --out out/Metla-Android.apk build/aligned.apk
"$BT/apksigner.bat" verify out/Metla-Android.apk

rm -f ../docs/Metla-Android.zip
jar -c -M -f ../docs/Metla-Android.zip -C out Metla-Android.apk
ls -l out/Metla-Android.apk ../docs/Metla-Android.zip
