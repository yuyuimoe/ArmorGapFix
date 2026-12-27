#!/bin/sh
# SPDX-License-Identifier: LGPL-3.0-only
# Copyright (C) 2026 Yui (yuyuimoe)
# Starts the test install: bridge, SPT server and game client. Needs SPT_TEST_DIR, WINEPREFIX and PROTONPATH.
# Stays in the foreground with the bridge; Ctrl+C ends it.
here=$(dirname "$0")
. "$here/wine.env"
if curl -s -o /dev/null http://127.0.0.1:6971/; then
    echo "port 6971 is already in use: a bridge is running" >&2
    exit 1
fi
profile=$(ls "$T"/SPT_Runtime/user/profiles/*.json | head -n 1)
profile=$(basename "$profile" .json)
"$here/bridge.sh" &
bridge=$!
trap 'kill $bridge 2>/dev/null' INT TERM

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

until curl -s -o /dev/null http://127.0.0.1:6971/; do
    kill -0 $bridge 2>/dev/null || exit 1
    sleep 2
done
step start server && step launch client "{\"profileId\":\"$profile\"}"
wait $bridge
