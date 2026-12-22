#!/usr/bin/env bash
# Invoked by the sample project before native compilation. Platform/ is generated.
set -euo pipefail
cd "$(dirname "$0")"
template=../../templates/DotNative.App/Platform
dest=dotnative-app/Platform
case "$1" in
  ios)
    mkdir -p "$dest/iOS/Runner"
    cp "$template/iOS/Runner/"{main.m,SceneLifecycle.h} "$dest/iOS/Runner/"
    ;;
  macos)
    mkdir -p "$dest/Mac/Runner"
    sed 's/AppName/Cove/g' "$template/Mac/Runner/main.m" > "$dest/Mac/Runner/main.m"
    ;;
  android)
    mkdir -p "$dest/Android"
    cp -R "$template/Android/." "$dest/Android/"
    for f in settings.gradle app/build.gradle app/src/main/AndroidManifest.xml; do
      sed -e 's/com.example.dotnativeapp/dev.dotnative.cove/g' -e 's/AppName/Cove/g' "$template/Android/$f" |
        awk -v live="${COVE_SERVER:+yes}" -v path="$f" '
          { print }
          NR == 1 && live && path ~ /AndroidManifest.xml$/ {
            print "    <uses-permission android:name=\"android.permission.INTERNET\" />"
          }' > "$dest/Android/$f"
    done
    chmod +x "$dest/Android/gradlew"
    ;;
  *) exit 2 ;;
esac
