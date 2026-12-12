#!/bin/bash
# macbench.sh: 3 runs per framework of the FNI_BENCH=scroll hook on macOS, sequential.
S=/private/tmp/claude-501/s/881720714852/scratchpad/macbench; mkdir -p $S
declare -a NAMES=(dotnative maui avalonia uno)
declare -a BINS=(
 "/Users/keka/Documents/ChatGPT/dotNative/artifacts/bindings-integration/build/macos/FniSlice/bin/Release/net10.0-macos/osx-arm64/FniSlice.app/Contents/MacOS/FniSlice"
 "/Users/keka/Documents/ChatGPT/dotNative/.claude/worktrees/agent-a48d576a25e65a5f3/comparisons/fni-slice/Maui/bin/Release/net10.0-maccatalyst/maccatalyst-arm64/FNI Slice.app/Contents/MacOS/FniSlice.Maui"
 "/Users/keka/Documents/ChatGPT/dotNative/.claude/worktrees/agent-ac8b37a0df4da7189/comparisons/fni-slice/Avalonia/FniSlice.Avalonia.Desktop/bin/app/FNI Slice.app/Contents/MacOS/FniSlice.Avalonia.Desktop"
 "/Users/keka/Documents/ChatGPT/dotNative/.claude/worktrees/agent-adb7ec0f8c3a5c30d/comparisons/fni-slice/Uno/bin/Release/FniSlice.app/Contents/MacOS/FniSlice.Uno")
for i in 0 1 2 3; do
  n=${NAMES[$i]}; b="${BINS[$i]}"
  app="${b%/Contents/MacOS/*}"; echo "== $n size=$(du -sm "$app" | cut -f1)MB"
  for r in 1 2 3; do
    log=$S/$n-$r.log; : > $log
    FNI_BENCH=scroll "$b" > $log 2>&1 &
    pid=$!
    for t in $(seq 1 60); do grep -q "FNI_SCROLL" $log && break; sleep 1; done
    fp=$(footprint -p $pid 2>/dev/null | grep -m1 -i "phys_footprint:" | awk '{print $2, $3}')
    echo "run $r: $(grep -ho 'since_start_ms=[0-9]*' $log | head -1) $(grep -h 'FNI_SCROLL' $log | sed 's/.*FNI_SCROLL//') footprint=$fp"
    kill $pid 2>/dev/null; wait $pid 2>/dev/null; sleep 3
  done
done
