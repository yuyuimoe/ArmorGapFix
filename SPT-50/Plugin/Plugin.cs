// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

using BepInEx.Unity.IL2CPP;

namespace ArmorGapFix
{
    public sealed partial class Plugin : BasePlugin
    {
        // The IL2CPP Assembly-CSharp is generated on the user's machine, so its id says nothing there.
        public override void Load() => Start(Config, Log, "");

        public override bool Unload()
        {
            Diagnostics.Close();
            Unpatch();
            return true;
        }
    }
}
