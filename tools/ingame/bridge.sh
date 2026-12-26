#!/bin/sh
# SPDX-License-Identifier: LGPL-3.0-only
# Copyright (C) 2026 Yui (yuyuimoe)
# Starts the SPT AI Bridge process under Proton. Needs SPT_TEST_DIR, WINEPREFIX and PROTONPATH.
. "$(dirname "$0")/wine.env"
export WINEPREFIX="${WINEPREFIX:?set WINEPREFIX to the Wine prefix of the test install}"
export PROTONPATH="${PROTONPATH:?set PROTONPATH to a Proton directory}"
export GAMEID="${GAMEID:-umu-armorgap}"
export WINEDLLOVERRIDES="winhttp=n,b"
export PROTON_LOG="${PROTON_LOG:-0}"
unset DOTNET_ROOT DOTNET_BUNDLE_EXTRACT_BASE_DIR
cd "$T" || exit 1
exec umu-run "C:\\Program Files\\dotnet\\dotnet.exe" "$T/SPT_Runtime/tools/SptAiBridge/SptAiBridge.Bridge.dll" --root "Z:$(echo "$T" | tr / '\\')" 2>&1 | tee /tmp/armorgap-bridge.log
