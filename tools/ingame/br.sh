#!/bin/sh
# br.sh <command> [target] [args-json]
. "$(dirname "$0")/wine.env"
TOKEN=$(cat "$T/SPT_Runtime/user/spt-ai-bridge/auth.token")
curl -sS -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' http://127.0.0.1:6971/api/v1/commands \
  -d "$(jq -nc --arg c "$1" --arg t "${2:-}" --argjson a "${3:-{\}}" '{command:$c,args:$a}+(if $t=="" then {} else {target:$t} end)')"
echo
