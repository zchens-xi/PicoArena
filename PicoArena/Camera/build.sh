#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
root=$(cd ../../.. && pwd)
player="$root/unity/2022.3.62f1/Editor/Data/PlaybackEngines/AndroidPlayer"
export JAVA_HOME="${JAVA_HOME_OVERRIDE:-$player/OpenJDK}"
sdk="${ANDROID_SDK_ROOT:-$player/SDK}"
export PATH="$JAVA_HOME/bin:$sdk/build-tools/34.0.0:$PATH"
mkdir -p build
cd build
if [ ! -f ar.aar ]; then curl -fLsS --retry 3 https://dl.google.com/dl/android/maven2/com/google/ar/core/1.58.0/core-1.58.0.aar -o ar.aar; fi
if [ ! -f opencv.aar ]; then curl -fLsS --retry 3 https://repo.maven.apache.org/maven2/org/opencv/opencv/4.10.0/opencv-4.10.0.aar -o opencv.aar; fi
echo '250533f8e8a3190db715bdb704ae6c757d3fe9dac094690c35351d98ddc4a567  ar.aar
eb2bdae229c761769d459bd42c991bdcecb4da04f7b54dcb2aa9e2cb1dc68ec0  opencv.aar' | sha256sum -c -
unzip -oq ar.aar -d ar
unzip -oq opencv.aar 'classes.jar' 'jni/arm64-v8a/*' -d cv
mkdir -p lib/arm64-v8a src out dex
cp ar/jni/arm64-v8a/*.so cv/jni/arm64-v8a/*.so lib/arm64-v8a/
android=$sdk/platforms/android-34/android.jar
aapt2 compile --dir ar/res -o data.zip
aapt2 link -I "$android" --manifest ../AndroidManifest.xml --java src --custom-package com.google.ar.core -o raw.apk data.zip
javac -source 8 -target 8 -encoding UTF-8 -classpath "$android:ar/classes.jar:cv/classes.jar" -d out ../src/*.java src/com/google/ar/core/R.java
d8 --lib "$android" --min-api 26 --output dex ar/classes.jar cv/classes.jar $(find out -name '*.class')
cp dex/*.dex .
zip -q raw.apk classes*.dex lib/arm64-v8a/*.so
zipalign -f 4 raw.apk aligned.apk
if [ ! -f local.jks ]; then keytool -genkeypair -keystore local.jks -alias camera -storepass android -keypass android -dname 'CN=PicoArena Camera local test' -validity 3650 -keyalg RSA -keysize 2048; fi
apksigner sign --ks local.jks --ks-pass pass:android --out PicoArena-Camera.apk aligned.apk
apksigner verify PicoArena-Camera.apk
aapt dump permissions PicoArena-Camera.apk
