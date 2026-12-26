#!/usr/bin/env python3
# SPDX-License-Identifier: LGPL-3.0-only
# Copyright (C) 2026 Yui (yuyuimoe)
# h.py <HarnessMethod> [json-args...]  -- invoke a harness method through the bridge
import json, sys, time, urllib.request, os
T=os.environ.get("SPT_TEST_DIR") or sys.exit("set SPT_TEST_DIR to the SPT test install")
tok=open(T+"/SPT_Runtime/user/spt-ai-bridge/auth.token").read().strip()
def req(path, body=None):
    r=urllib.request.Request("http://127.0.0.1:6971"+path, data=json.dumps(body).encode() if body else None,
        headers={"Authorization":"Bearer "+tok,"Content-Type":"application/json"})
    return json.load(urllib.request.urlopen(r, timeout=300))
def run(action, args, timeout=300):
    r=req("/api/v1/commands", {"command":"runtime","target":"client","args":{"action":action,"arguments":args,"timeoutSeconds":timeout}})
    d=r["Data"]
    if d and isinstance(d,dict) and "operationId" in d:
        while d["state"] in ("queued","running"):
            time.sleep(1); d=req("/api/v1/operations/"+d["operationId"])["Data"]
        r=d["result"]
    if not r["Ok"]: sys.exit("ERROR "+json.dumps(r))
    return r["Data"]
t=run("type",{"name":"ArmorGapHarness.Harness"})
members=run("members",{"handle":t["handle"],"query":sys.argv[1]})
sig=[m["signature"] for m in members if m["name"]==sys.argv[1]][0]
out=run("invoke",{"handle":t["handle"],"member":sig,"arguments":[json.loads(a) for a in sys.argv[2:]]})
print(out.get("value",out) if isinstance(out,dict) else out)
