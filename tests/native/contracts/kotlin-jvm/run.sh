#!/usr/bin/env bash
# Compiles the Kotlin SDK + golden against android.* shims and runs the glue test on a plain JVM.
# Needs: JDK 17 (JAVA_HOME), the Kotlin compiler classpath in KOTLIN_COMPILER_CP (compiler-embeddable
# and its dependencies, e.g. from the Gradle cache) and the Kotlin stdlib jar in KOTLIN_STDLIB.
set -euo pipefail
root="$(cd "$(dirname "$0")/../../../.." && pwd)"
out="$(mktemp -d)"
jh="${JAVA_HOME:-$(dirname "$(dirname "$(readlink -f "$(command -v java)")")")}"
platform="$(uname | tr '[:upper:]' '[:lower:]')"
lib=libstubs.so; [[ "$platform" == darwin ]] && lib=libstubs.dylib
cc -shared -fPIC -I"$jh/include" -I"$jh/include/$platform" "$root/tests/native/contracts/kotlin-jvm/jni-stubs.c" -o "$out/$lib"
sdk="$root/native/plugins/android"
here="$root/tests/native/contracts/kotlin-jvm"
java -cp "$KOTLIN_COMPILER_CP" org.jetbrains.kotlin.cli.jvm.K2JVMCompiler -no-stdlib -no-reflect -jvm-target 17 \
  -cp "$KOTLIN_STDLIB" -d "$out/classes" \
  "$here"/android-shims*.kt "$sdk/PluginChannels.kt" "$sdk/EventChannels.kt" "$sdk/ChannelValues.kt" \
  "$sdk/TypedChannels.kt" "$sdk/ThreadCalls.kt" "$root/tests/native/contracts/golden/Contracts.g.kt" "$here/kotlin-glue-test.kt" "$here/thread-calls-test.kt"
java -cp "$out/classes:$KOTLIN_STDLIB" com.dotnative.contractsample.test.Kotlin_glue_testKt "$out/$lib"
