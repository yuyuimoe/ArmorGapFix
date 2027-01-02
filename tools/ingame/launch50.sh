#!/bin/sh
# SPDX-License-Identifier: LGPL-3.0-only
# Copyright (C) 2026 Yui (yuyuimoe)
# Starts an SPT 5.0 test install: native SPT server, then the SPT 5.0 port of SPT AI Bridge under Proton, which starts
# the game client. Needs SPT_TEST_DIR, WINEPREFIX and PROTONPATH. Stays in the foreground with the bridge.
here=$(dirname "$0")
. "$here/wine.env"
export WINEPREFIX="${WINEPREFIX:?set WINEPREFIX to the Wine prefix of the test install}"
export PROTONPATH="${PROTONPATH:?set PROTONPATH to a Proton directory}"
export GAMEID="${GAMEID:-umu-armorgap}"
# version.dll is SPT's own: with Wine's builtin one the game exits before loading.
export WINEDLLOVERRIDES="winhttp,version=n,b"
if curl -sk -o /dev/null https://127.0.0.1:6969/ || curl -s -o /dev/null http://127.0.0.1:6971/; then
    echo "port 6969 or 6971 is already in use: an SPT server or a bridge is running" >&2
    exit 1
fi
profile=$(ls "$T"/SPT_Runtime/user/profiles/*.json | head -n 1)
profile=$(basename "$profile" .json)
mkdir -p "$T/SPT_Runtime/user/spt-ai-bridge"
echo '{"ExternalServer": true}' >"$T/SPT_Runtime/user/spt-ai-bridge/bridge.json"
(cd "$T/SPT_Runtime" && exec ./SPT.Server.Linux >/tmp/armorgap-server.log 2>&1) &
server=$!
(cd "$T" && exec umu-run "$T/SPT_Runtime/tools/SptAiBridge/SptAiBridge.Bridge.exe" --root "Z:$(echo "$T" | tr / '\\')" \
    >/tmp/armorgap-bridge.log 2>&1) &
bridge=$!
trap 'kill $bridge $server 2>/dev/null' EXIT INT TERM
until curl -sk -o /dev/null https://127.0.0.1:6969/ && curl -s -o /dev/null http://127.0.0.1:6971/; do
    kill -0 $server 2>/dev/null && kill -0 $bridge 2>/dev/null || exit 1
    sleep 2
done

# br.sh <command> <target> <args>: waits for the operation and prints its final state.
step() {
    id=$("$here/br.sh" "$@" | jq -r .Data.operationId)
    token=$(cat "$T/SPT_Runtime/user/spt-ai-bridge/auth.token")
    while :; do
        state=$(curl -sS -H "Authorization: Bearer $token" "http://127.0.0.1:6971/api/v1/operations/$id" | jq -r .Data.state)
        case $state in queued | running) sleep 2 ;; *) break ;; esac
    done
    echo "$1 $2: $state"
    [ "$state" = completed ]
}

step launch client "{\"profileId\":\"$profile\"}"
wait $bridge
