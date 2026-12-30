#!/bin/sh
# Runs the test groups side by side (they share nothing), four at a time or as many as JOBS says, and prints failures and totals.
# Each argument is one group: a test class, or part of a test name.
cd "$(dirname "$0")/BaseDeck.Tests" || exit 1
export exe=bin/Release/net10.0-windows/${RID:-win-x64}/BaseDeck.Tests.exe out=$(mktemp -d)
[ $# -gt 0 ] || set -- WindowTests:1/3 WindowTests:2/3 WindowTests:3/3 LongRunTests DeviceTests PipeTests VolumeTests EqTests PresetTests DialogTests TrayTests AccessTests InstallTests EarlierAppTests SetupFileTests StoreTests LayoutTests BlindTests ModelTests:1/2 ModelTests:2/2 WriteTests HotkeyTests StationTests StationPresetTests LastReviewTests SoundTests VoiceTests MixTests GameTests:1/2 GameTests:2/2 SpatialTests WeekTests:1/2 WeekTests:2/2 UxReviewTests
printf '%s\n' "$@" | xargs -P "${JOBS:-4}" -I{} sh -c 'f="$out/$(echo {} | tr ":/" "__").txt"; "$exe" "{}" > "$f" 2>&1 || echo "{}" >> "$out/failed"'
# Some tests are about timing and fail on a busy PC. A group that failed gets a second chance, alone.
if [ -f "$out/failed" ]; then
  mv "$out/failed" "$out/again"
  while read -r g; do
    f="$out/$(echo "$g" | tr ":/" "__").txt"; echo "$g failed, once more alone:"; grep -A1 '^FAIL' "$f"
    "$exe" "$g" > "$f" 2>&1 < /dev/null || echo "$g" >> "$out/failed"
  done < "$out/again"
fi
grep -h -A3 '^FAIL' "$out"/*.txt; grep -h ' passed, ' "$out"/*.txt | awk '{p+=$1; f+=$3} END {print p " passed, " f " failed"}'
status=0; [ -f "$out/failed" ] && { echo "groups not clean: $(tr '\n' ' ' < "$out/failed")"; status=1; }
rm -r "$out"; exit $status
