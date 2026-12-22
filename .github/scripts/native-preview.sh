#!/usr/bin/env bash
set -euo pipefail

# Match tools/RestoreNativeLibraries. Hash Git's NUL-delimited index entries
# so checkout line endings and submodule initialization do not affect the tag.
inputs=()
while IFS= read -r path; do
    inputs+=("$path")
done < .github/scripts/native-inputs.txt
pin=$(git rev-parse HEAD:whisper.cpp)
key=$(git ls-files --stage -z -- "${inputs[@]}" | shasum -a 256)
key=${key%% *}
tag="preview-nativelibs-${pin:0:7}-${key:0:12}"
archive=native-runtimes.zip

# Check both engines and the platforms consumed by the managed test jobs.
check_runtimes() {
    local engine runtime file
    for engine in whisper parakeet; do
        runtime=Whisper.net.Runtime
        if [[ $engine == parakeet ]]; then runtime+=.Parakeet; fi
        for file in "$runtime"{,.NoAvx}/win-x64/"$engine.dll" \
                    "$runtime"{,.NoAvx}/linux-x64/"lib$engine.so" \
                    "$runtime"/macos-{arm64,x64}/"lib$engine.dylib" \
                    "$runtime"/android-{arm64-v8a,x86_64}/"lib$engine.so" \
                    "$runtime"/{ios-simulator,browser-wasm}/"lib$engine.a" \
                    dynamic/core/win-x64/"wn-$engine.dll" \
                    dynamic/core/linux-{x64,arm64}/"libwn-$engine.so" \
                    dynamic/core/osx-{x64,arm64}/"libwn-$engine.dylib"; do
            [[ -s "runtime-artifacts/$file" ]] || { echo "Missing $file"; return 1; }
        done
    done
}

restore_preview() {
    local url="$GITHUB_SERVER_URL/$GITHUB_REPOSITORY/releases/download/$tag"
    curl -fsSL --retry 2 --max-time 300 -o "$archive" "$url/$archive" || return 1
    [[ $(unzip -p "$archive" runtime-artifacts/native-inputs) == "$key" ]] || return 1

    # Only distribute the families used by the managed tests to the runners.
    unzip -q "$archive" 'runtime-artifacts/Whisper.net.Runtime*/*' 'runtime-artifacts/dynamic/core/*' \
        -x '*.Vulkan/*' '*.OpenVino/*' '*.CoreML/*' || return 1
    check_runtimes
}

case "$1" in
    pack)
        check_runtimes
        echo "commit=$pin" >> "$GITHUB_OUTPUT"
        echo "tag=$tag" >> "$GITHUB_OUTPUT"
        echo "$key" > runtime-artifacts/native-inputs
        # Keep project files from the checkout and optional CUDA builds out of the preview.
        zip -qr "$archive" runtime-artifacts -x '*.targets' '*.props' '*.Cuda*/*'
        ;;
    restore)
        # On pull_request HEAD is the test merge, with the PR base as its first parent.
        if ! git diff --quiet HEAD^1 HEAD -- "${inputs[@]}"; then
            echo "Native inputs changed or the base is unavailable. Rebuilding."
        elif restore_preview; then
            echo "Reusing $tag."
            echo "reuse=true" >> "$GITHUB_OUTPUT"
            exit 0
        else
            echo "No complete matching archive for $tag. Rebuilding."
        fi
        echo "reuse=false" >> "$GITHUB_OUTPUT"
        ;;
    *) exit 2 ;;
esac
