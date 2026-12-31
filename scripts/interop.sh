#!/bin/sh
set -e
cd "$(dirname "$0")/.."
log=$(mktemp)
(cd android && gradle -q :core:fakePhone >"$log" 2>&1) &
phone=$!
until grep -q ready "$log"; do kill -0 $phone 2>/dev/null || { cat "$log"; exit 1; }; sleep 1; done
DOCKLINE_INTEROP=1 dotnet test windows/Dockline.Core.Tests --filter TalksToTheKotlinPhone
wait $phone
