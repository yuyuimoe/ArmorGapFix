// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

using BepInEx;
using EFT.Ballistics;

namespace ArmorGapFix
{
    public sealed partial class Plugin : BaseUnityPlugin
    {
        private void Awake() => Start(Config, Logger, $", Assembly-CSharp {typeof(Shot).Module.ModuleVersionId}");

        private void OnDestroy() => Diagnostics.Close();
    }
}
