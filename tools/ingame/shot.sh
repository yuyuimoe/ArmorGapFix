#!/bin/sh
# SPDX-License-Identifier: LGPL-3.0-only
# Copyright (C) 2026 Yui (yuyuimoe)
# shot.sh <out.png>
. "$(dirname "$0")/wine.env"
TOKEN=$(cat "$T/SPT_Runtime/user/spt-ai-bridge/auth.token")
OP=$("$(dirname "$0")/br.sh" runtime client '{"action":"screenshot"}' | jq -r .Data.operationId); sleep 5
URL=$(curl -sS -H "Authorization: Bearer $TOKEN" http://127.0.0.1:6971/api/v1/operations/$OP | jq -r .Data.result.Data.url)
curl -sS -H "Authorization: Bearer $TOKEN" "http://127.0.0.1:6971$URL" -o "$1" && ls -l "$1"
