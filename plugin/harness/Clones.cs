// SPDX-License-Identifier: LGPL-3.0-only
// Copyright (C) 2026 Yui (yuyuimoe)

// DEV ONLY. Passive clones of the player: copies of the equipment (new item ids) and health, no AI.
// The last clone hit is mirrored onto the player, so the TAB screen shows that clone's state.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ArmorGapFix;
using BepInEx.Configuration;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.AssetsManager;
using EFT.Ballistics;
using EFT.HealthSystem;
using EFT.InputSystem;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using UnityEngine;

namespace ArmorGapHarness
{
    public sealed partial class Harness
    {
        private static readonly EBodyPart[] Parts =
        {
            EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm,
            EBodyPart.LeftLeg, EBodyPart.RightLeg
        };

        private struct PartState
        {
            public float Current, Maximum;
            public bool Destroyed, LightBleed, HeavyBleed, Fracture;
        }

        private sealed class Clone
        {
            public string Name;
            public LocalPlayer Player;
            public PartState[] SpawnHealth;

            /// <summary>Every armor component worn, keyed by its slot path inside the equipment.</summary>
            public Dictionary<string, ArmorComponent> Armor;

            public float[] SpawnDurability;
        }

        private static readonly List<Clone> CloneList = new List<Clone>();
        private static readonly List<string> HitLog = new List<string>();
        private static Clone _mirrored;
        private static PartState[] _ownHealth;
        private static Dictionary<ArmorComponent, float> _ownDurability;
        private static float _nextMirror;
        private static bool _spawning, _matrixRunning;
        private static string _spawnError = "";
        private static int _nextCloneId;

        private static ConfigEntry<bool> _playerImmortal, _clonesImmortal, _showOverlay;
        private static ConfigEntry<int> _cloneCount;
        private static ConfigEntry<KeyboardShortcut> _keySpawn, _keyDespawn, _keyReset, _keyPlayerImmortal,
            _keyClonesImmortal, _keyFix, _keyOverlay;

        private void BindToggles()
        {
            _playerImmortal = Config.Bind("Toggles", "PlayerImmortal", true, "The player cannot die.");
            _clonesImmortal = Config.Bind("Toggles", "ClonesImmortal", true, "Clones cannot die.");
            _showOverlay = Config.Bind("Clones", "Overlay", true, "Show the clone overlay and hit log.");
            _cloneCount = Config.Bind("Clones", "Count", 3, "Clones created by the spawn hotkey.");
            _keySpawn = Config.Bind("Keys", "Spawn", new KeyboardShortcut(KeyCode.F6));
            _keyDespawn = Config.Bind("Keys", "Despawn", new KeyboardShortcut(KeyCode.F7));
            _keyReset = Config.Bind("Keys", "Reset", new KeyboardShortcut(KeyCode.F8));
            _keyPlayerImmortal = Config.Bind("Keys", "PlayerImmortal", new KeyboardShortcut(KeyCode.F9));
            _keyClonesImmortal = Config.Bind("Keys", "ClonesImmortal", new KeyboardShortcut(KeyCode.F10));
            _keyFix = Config.Bind("Keys", "ArmorGapFixEnabled", new KeyboardShortcut(KeyCode.F11));
            _keyOverlay = Config.Bind("Keys", "Overlay", new KeyboardShortcut(KeyCode.F5));
        }

        private void Update()
        {
            if (MainPlayer == null)
            {
                if (CloneList.Count > 0 || _mirrored != null)
                {
                    // The raid ended: its objects are gone.
                    CloneList.Clear();
                    _mirrored = null;
                    _ownHealth = null;
                }

                return;
            }

            if (_keySpawn.Value.IsDown()) SpawnClones(_cloneCount.Value);
            if (_keyDespawn.Value.IsDown()) Despawn();
            if (_keyReset.Value.IsDown()) ResetClones();
            if (_keyPlayerImmortal.Value.IsDown()) _playerImmortal.Value = !_playerImmortal.Value;
            if (_keyClonesImmortal.Value.IsDown()) _clonesImmortal.Value = !_clonesImmortal.Value;
            if (_keyFix.Value.IsDown()) Plugin.EnabledEntry.Value = !Plugin.EnabledEntry.Value;
            if (_keyOverlay.Value.IsDown()) _showOverlay.Value = !_showOverlay.Value;

            // Repeated, because bleeding keeps draining the clone and the player separately.
            if (_mirrored != null && !_matrixRunning && Time.time >= _nextMirror)
            {
                _nextMirror = Time.time + 0.25f;
                Mirror();
            }
        }

        public static string Toggles(bool playerImmortal, bool clonesImmortal, bool fixEnabled)
        {
            _playerImmortal.Value = playerImmortal;
            _clonesImmortal.Value = clonesImmortal;
            Plugin.EnabledEntry.Value = fixEnabled;
            return $"playerImmortal={playerImmortal} clonesImmortal={clonesImmortal} fix={fixEnabled}";
        }

        public static string SpawnClones(int count) => BeginSpawn(Enumerable.Repeat(0, count).ToArray());

        /// <summary>Spawns one clone per class with every plate replaced by one of that class (0 = the player's own).</summary>
        public static string SpawnClasses(string classes) => BeginSpawn(classes.Split(',').Select(int.Parse).ToArray());

        public static string SpawnStatus() => $"spawning={_spawning} clones={CloneList.Count} error={_spawnError}";

        private static string BeginSpawn(int[] classes)
        {
            if (MainPlayer == null)
            {
                return "no player";
            }

            if (_spawning)
            {
                return "already spawning";
            }

            Despawn();
            _spawning = true;
            _spawnError = "";
            Spawn(classes).ContinueWith(task =>
            {
                _spawning = false;
                if (task.IsFaulted)
                {
                    _spawnError = task.Exception.GetBaseException().Message;
                    _log.LogError(task.Exception);
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return $"spawning {classes.Length} clone(s)";
        }

        /// <summary>Front/back/side plate templates per class. No class 3 side plate exists, so those slots stay empty.</summary>
        private static readonly Dictionary<int, string[]> Loadouts = new Dictionary<int, string[]>
        {
            // Zhuk-3 front, PRTCTR light back
            [3] = new[] { "656f57dc27aed95beb08f628", "656fac30c6baea13cd07e10c", null },
            // Korund-VM front, back and side
            [5] = new[] { "656f664200d62bcd2e024077", "657b2797c3dbcb01d60c35ea", "654a4f8bc721968a4404ef18" },
            // Granit 4RS front, Korund-VM-K back, Granit side
            [6] = new[] { "656f63c027aed95beb08f62c", "657b28d25f444d6dff0c6c77", "64afd81707e2cf40e903a316" }
        };

        private static void Replate(InventoryEquipment equipment, int armorClass)
        {
            string[] loadout = Loadouts[armorClass];
            var slots = new List<Slot>();
            foreach (CompoundItem item in equipment.GetAllItemsFromCollection().OfType<CompoundItem>())
            {
                slots.AddRange(item.Slots);
            }

            int replaced = 0;
            foreach (Slot slot in slots)
            {
                int index = slot.ID.Equals("Front_plate", StringComparison.OrdinalIgnoreCase) ? 0
                    : slot.ID.Equals("Back_plate", StringComparison.OrdinalIgnoreCase) ? 1
                    : slot.ID.EndsWith("_side_plate", StringComparison.OrdinalIgnoreCase) ? 2 : -1;
                if (index < 0)
                {
                    continue;
                }

                if (slot.ContainedItem != null)
                {
                    slot.RemoveItemWithoutRestrictions();
                }

                if (loadout[index] != null)
                {
                    slot.AddWithoutRestrictions(Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate().ToString(), loadout[index], null));
                    replaced++;
                }
            }

            if (replaced == 0)
            {
                throw new InvalidOperationException("the player wears no armor with plate slots");
            }
        }

        private static async Task Spawn(int[] classes)
        {
            Player main = MainPlayer;
            // Chosen before any clone exists, so their own colliders cannot turn the row.
            Vector3[] positions = SpawnPoints(main, classes.Length);
            for (int i = 0; i < classes.Length; i++)
            {
                Profile profile = main.Profile.Clone();
                profile.Id = MongoID.Generate().ToString();
                string name = $"Clone{i + 1}" + (classes[i] == 0 ? "" : $"-c{classes[i]}");
                profile.Info.Nickname = name;
                profile.Health = main.ActiveHealthController.Store();
                InventoryEquipment equipment = main.Inventory.Equipment.CloneItem();
                if (classes[i] != 0)
                {
                    Replate(equipment, classes[i]);
                }

                AccessTools.Field(typeof(Inventory), nameof(Inventory.Equipment)).SetValue(profile.Inventory, equipment);
                await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid,
                    ObjectsFactory.AssemblyType.Local, profile.GetAllPrefabPaths().ToArray(), JobYieldPriority.General);
                if (MainPlayer != main)
                {
                    return;
                }

                Vector3 position = positions[i];
                Vector3 look = main.Position - position;
                LocalPlayer clone = await LocalPlayer.Create(Singleton<GameWorld>.Instance, 900 + _nextCloneId++, position,
                    Quaternion.Euler(0f, Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg, 0f), "Player", "", EPointOfView.ThirdPerson,
                    profile, aiControl: true, main.UpdateQueue, Player.EUpdateMode.Auto, Player.EUpdateMode.Auto,
                    AppEnvironment.Config.CharacterController.BotPlayerMode, () => 1f, () => 1f, new DumbStatisticsManager(),
                    ThirdPersonCustomizationFilter.Default, null, ELocalMode.TRAINING, isYourPlayer: false, isBot: true);
                clone.Location = main.Location;
                // The game only updates a bot's culling once it has a brain; without one the body stays unrendered.
                ((OfflinePlayerCulling)AccessTools.Field(typeof(LocalPlayer), "botPlayerCulling").GetValue(clone)).Disable();
                Item weapon = equipment.GetSlot(EquipmentSlot.FirstPrimaryWeapon).ContainedItem;
                if (weapon != null)
                {
                    clone.SetItemInHands(weapon, null);
                }

                var entry = new Clone { Name = name, Player = clone, Armor = ArmorBySlot(clone) };
                entry.SpawnHealth = Capture(clone);
                entry.SpawnDurability = entry.Armor.Values.Select(a => a.Repairable.Durability).ToArray();
                CloneList.Add(entry);
                Log($"spawned {name} at {position.ToString("F2")}: " + string.Join(", ",
                    entry.Armor.Select(a => $"{a.Key}=class {a.Value.ArmorClass} {a.Value.Repairable.Durability:F1}")));
            }
        }

        /// <summary>In a row in front of the player, turned away from walls until every clone is in sight.</summary>
        private static Vector3[] SpawnPoints(Player main, int count)
        {
            Vector3 eye = Vector3.up * 1.2f;
            Vector3[] row = null;
            for (int step = 0; step < 8; step++)
            {
                Quaternion heading = Quaternion.Euler(0f, main.Rotation.x + step * 45f, 0f);
                Vector3 side = heading * Vector3.right * 1.4f;
                Vector3 middle = main.Position + heading * Vector3.forward * 3.5f;
                row = Enumerable.Range(0, count).Select(i => middle + side * (i - (count - 1) / 2f)).ToArray();
                if (row.All(point => Clear(main.Position + eye, point + eye)))
                {
                    break;
                }
            }

            return row;
        }

        private static bool Clear(Vector3 from, Vector3 to) =>
            !Physics.RaycastAll(from, to - from, Vector3.Distance(from, to) + 0.6f, BallisticsCalculatorConstants.HitMask)
                .Any(hit => hit.collider.GetComponent<BodyPartCollider>() == null);

        public static string Despawn()
        {
            StopMirroring();
            int count = CloneList.Count;
            foreach (Clone clone in CloneList)
            {
                Singleton<GameWorld>.Instance.UnregisterPlayer(clone.Player);
                clone.Player.Dispose();
                AssetPoolObject.ReturnToPool(clone.Player.gameObject);
            }

            CloneList.Clear();
            HitLog.Clear();
            return $"despawned {count}";
        }

        /// <summary>Clones back to their spawn state and the player back to its own.</summary>
        public static string ResetClones()
        {
            StopMirroring();
            List<Clone> alive = CloneList.Where(c => c.Player.HealthController.IsAlive).ToList();
            alive.ForEach(Restore);
            HitLog.Clear();
            int dead = CloneList.Count - alive.Count;
            return $"reset {alive.Count}" + (dead > 0 ? $", {dead} dead: despawn and spawn again" : "");
        }

        private static void Restore(Clone clone)
        {
            Apply(clone.SpawnHealth, clone.Player.ActiveHealthController);
            int i = 0;
            foreach (ArmorComponent armor in clone.Armor.Values)
            {
                armor.Repairable.Durability = clone.SpawnDurability[i++];
            }

            clone.Player.RecalculateEquipmentParams();
        }

        private static string SlotPath(Item item, Item root)
        {
            string path = "";
            while (item != root && item.CurrentAddress != null)
            {
                path = "/" + item.CurrentAddress.Container.ID + path;
                item = item.CurrentAddress.Container.ParentItem;
            }

            return path;
        }

        private static Dictionary<string, ArmorComponent> ArmorBySlot(Player player)
        {
            var armors = new List<ArmorComponent>();
            player.Inventory.GetPutOnArmorsNonAlloc(armors);
            return armors.ToDictionary(a => SlotPath(a.Item, player.Inventory.Equipment));
        }

        private static PartState[] Capture(Player player)
        {
            ActiveHealthController health = player.ActiveHealthController;
            return Parts.Select(part =>
            {
                ValueStruct value = health.GetBodyPartHealth(part);
                return new PartState
                {
                    Current = value.Current,
                    Maximum = value.Maximum,
                    Destroyed = health.IsBodyPartDestroyed(part),
                    LightBleed = health.FindExistingEffect<ILightBleeding>(part) != null,
                    HeavyBleed = health.FindExistingEffect<IHeavyBleeding>(part) != null,
                    Fracture = health.FindExistingEffect<IFracture>(part) != null
                };
            }).ToArray();
        }

        private static void Apply(PartState[] state, ActiveHealthController health)
        {
            var damage = new DamageInfo { DamageType = EDamageType.Undefined };
            for (int i = 0; i < Parts.Length; i++)
            {
                EBodyPart part = Parts[i];
                PartState wanted = state[i];
                if (!wanted.Destroyed && health.IsBodyPartDestroyed(part))
                {
                    health.FullRestoreBodyPart(part);
                }

                bool light = health.FindExistingEffect<ILightBleeding>(part) != null;
                bool heavy = health.FindExistingEffect<IHeavyBleeding>(part) != null;
                if ((light && !wanted.LightBleed) || (heavy && !wanted.HeavyBleed))
                {
                    health.RemoveBleedingEffects(part);
                    light = heavy = false;
                }

                if (wanted.HeavyBleed && !heavy) health.DoBleed(true, part);
                if (wanted.LightBleed && !light) health.DoBleed(false, part);

                bool fracture = health.FindExistingEffect<IFracture>(part) != null;
                if (wanted.Fracture && !fracture) health.DoFracture(part);
                if (!wanted.Fracture && fracture) health.ResidueEffectsWhere(part, effect => effect is IFracture);

                float delta = wanted.Current - health.GetBodyPartHealth(part).Current;
                if (Mathf.Abs(delta) > 0.01f)
                {
                    health.ChangeHealth(part, delta, damage);
                }

                if (wanted.Destroyed && !health.IsBodyPartDestroyed(part))
                {
                    health.DestroyBodyPart(part, EDamageType.Undefined);
                }
            }
        }

        private static void StartMirroring(Clone clone)
        {
            if (_ownHealth == null)
            {
                _ownHealth = Capture(MainPlayer);
                _ownDurability = ArmorBySlot(MainPlayer).Values.ToDictionary(a => a, a => a.Repairable.Durability);
            }

            _mirrored = clone;
            _nextMirror = 0f;
        }

        private static void Mirror()
        {
            Player main = MainPlayer;
            if (!main.HealthController.IsAlive)
            {
                return;
            }

            Apply(Capture(_mirrored.Player), main.ActiveHealthController);
            bool broke = false;
            foreach (KeyValuePair<string, ArmorComponent> pair in ArmorBySlot(main))
            {
                if (!_mirrored.Armor.TryGetValue(pair.Key, out ArmorComponent source))
                {
                    continue;
                }

                RepairableComponent own = pair.Value.Repairable;
                // A clone with replaced plates keeps only the proportion.
                float durability = source.Item.TemplateId == pair.Value.Item.TemplateId
                    ? source.Repairable.Durability
                    : own.MaxDurability * source.Repairable.Durability / source.Repairable.MaxDurability;
                if (Mathf.Abs(own.Durability - durability) > 0.001f)
                {
                    broke |= (own.Durability > Mathf.Epsilon) != (durability > Mathf.Epsilon);
                    own.Durability = durability;
                    pair.Value.Item.RaiseRefreshEvent(false, false);
                }
            }

            if (broke)
            {
                main.RecalculateEquipmentParams();
            }
        }

        private static void StopMirroring()
        {
            _mirrored = null;
            if (_ownHealth == null || MainPlayer == null)
            {
                return;
            }

            if (MainPlayer.HealthController.IsAlive)
            {
                Apply(_ownHealth, MainPlayer.ActiveHealthController);
            }

            foreach (KeyValuePair<ArmorComponent, float> pair in _ownDurability)
            {
                pair.Key.Repairable.Durability = pair.Value;
                pair.Key.Item.RaiseRefreshEvent(false, false);
            }

            MainPlayer.RecalculateEquipmentParams();
            _ownHealth = null;
        }

        private static void Log(string line)
        {
            _log.LogInfo(line);
            File.AppendAllText(Path.Combine(BepInEx.Paths.BepInExRootPath, "harness-hits.log"),
                $"{DateTime.Now:HH:mm:ss.fff} fix={(Plugin.EnabledEntry.Value ? "on" : "off")} {line}{Environment.NewLine}");
        }

        private static float Total(Player player) => Parts.Sum(p => player.ActiveHealthController.GetBodyPartHealth(p).Current);

        private static string Health(Player player) => string.Join(" ", Parts.Select(p =>
            $"{(p == EBodyPart.LeftArm ? "LA" : p == EBodyPart.RightArm ? "RA" : p == EBodyPart.LeftLeg ? "LL" : p == EBodyPart.RightLeg ? "RL" : p.ToString())} " +
            (player.ActiveHealthController.IsBodyPartDestroyed(p) ? "X" : player.ActiveHealthController.GetBodyPartHealth(p).Current.ToString("F0"))));

        private static string Plates(Clone clone) => string.Join(" ", clone.Armor
            .Where(a => a.Key.IndexOf("plate", StringComparison.OrdinalIgnoreCase) >= 0)
            .Select(a => $"{a.Key.Substring(a.Key.LastIndexOf('/') + 1).Replace("_plate", "")}[c{a.Value.ArmorClass}] {a.Value.Repairable.Durability:F1}"));

        /// <summary>Clone and player state as the overlay shows it.</summary>
        public static string Report()
        {
            var lines = new List<string>
            {
                $"ArmorGapFix {(Plugin.EnabledEntry.Value ? "ON" : "OFF")} [{_keyFix.Value}]  player immortal {(_playerImmortal.Value ? "ON" : "OFF")} [{_keyPlayerImmortal.Value}]  clones immortal {(_clonesImmortal.Value ? "ON" : "OFF")} [{_keyClonesImmortal.Value}]",
                $"spawn [{_keySpawn.Value}]  despawn [{_keyDespawn.Value}]  reset [{_keyReset.Value}]  overlay [{_keyOverlay.Value}]  TAB shows: {(_mirrored == null ? "your own state" : _mirrored.Name)}"
            };
            Player main = MainPlayer;
            if (main != null)
            {
                lines.Add($"player {(main.HealthController.IsAlive ? "" : "DEAD ")}{Health(main)}");
            }

            foreach (Clone clone in CloneList)
            {
                lines.Add($"{(clone == _mirrored ? ">" : " ")}{clone.Name} {(clone.Player.HealthController.IsAlive ? "" : "DEAD ")}{Health(clone.Player)}");
                lines.Add($"    {Plates(clone)}");
            }

            lines.AddRange(HitLog.Skip(Math.Max(0, HitLog.Count - 10)));
            return string.Join("\n", lines);
        }

        private static void DrawCloneOverlay()
        {
            if (!_showOverlay.Value || (CloneList.Count == 0 && !_spawning))
            {
                return;
            }

            string text = Report();
            var style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 12, wordWrap = true };
            float height = style.CalcHeight(new GUIContent(text), 620f);
            GUI.Box(new Rect(Screen.width - 630, 60, 620, height), text, style);
        }

        /// <summary>Opens (or closes) the inventory the way the TAB key does.</summary>
        public static string ToggleInventory()
        {
            var screen = FindObjectOfType<InventoryScreen>();
            if (screen != null)
            {
                screen.TranslateCommand(ECommand.ToggleInventory);
                return "closing";
            }

            var owner = MainPlayer.GetComponent<EftGamePlayerOwner>();
            if (owner == null)
            {
                return "no player owner";
            }

            owner.TranslateCommand(ECommand.ToggleInventory);
            return "opening";
        }

        /// <summary>Selects the health tab of the open inventory.</summary>
        public static string HealthTab()
        {
            var screen = FindObjectOfType<InventoryScreen>();
            if (screen == null)
            {
                return "inventory is closed";
            }

            // What a click on the tab does: the current tab is closed before the new one opens.
            ((TabGroup)AccessTools.Field(typeof(InventoryScreen), "_tabs").GetValue(screen))
                .SelectionChangedHandler(screen._tabDictionary[EInventoryTab.Health], true);
            return "health tab";
        }

        /// <summary>Synthetic bullets (game ballistics, no weapon) from the player's side into a part of a clone.</summary>
        public static string ShootAt(int clone, string target, string ammoTemplate, int count)
        {
            Collider collider = Rig(CloneList[clone].Player).Where(c => Label(c.part) == target).Select(c => c.collider).First();
            for (int i = 0; i < count; i++)
            {
                Vector3 center = collider.bounds.center;
                Vector3 direction = (center - (MainPlayer.Position + Vector3.up * 1.4f)).normalized;
                Shoot(new Shooting { Origin = center - direction, Direction = direction }, Plugin.EnabledEntry.Value, i, ammoTemplate);
            }

            return Report();
        }

        /// <summary>Turns the player until the weapon points at that body part (or plate) of a clone.</summary>
        public static string Aim(int clone, string target)
        {
            Player main = MainPlayer;
            var firearm = main.HandsController as Player.FirearmController;
            if (firearm == null)
            {
                return "no firearm in hands";
            }

            BodyPartCollider part = Rig(CloneList[clone].Player).Select(c => c.part).FirstOrDefault(p => Label(p) == target);
            if (part == null)
            {
                return "no such part: " + string.Join(",", Rig(CloneList[clone].Player).Select(c => Label(c.part)));
            }

            Vector3 wanted = (part.GetComponent<Collider>().bounds.center - firearm.FireportPosition).normalized;
            Vector3 current = firearm.WeaponDirection.normalized;
            main.MovementContext.Rotation += new Vector2(
                Mathf.DeltaAngle(Yaw(current), Yaw(wanted)), Pitch(wanted) - Pitch(current));
            return $"off by {Vector3.Angle(current, wanted):F2} deg before this correction";
        }

        private static float Yaw(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;

        private static float Pitch(Vector3 v) => -Mathf.Asin(v.y) * Mathf.Rad2Deg;

        /// <summary>One trigger pull of the weapon in the player's hands: the game's own firing and ballistics.</summary>
        public static string Trigger()
        {
            var firearm = MainPlayer.HandsController as Player.FirearmController;
            if (firearm == null)
            {
                return "no firearm in hands";
            }

            Singleton<GameWorld>.Instance.StartCoroutine(PullTrigger(firearm));
            return $"trigger pulled: {firearm.Item.TemplateId}";
        }

        private static IEnumerator PullTrigger(Player.FirearmController firearm)
        {
            firearm.SetTriggerPressed(true);
            yield return null;
            firearm.SetTriggerPressed(false);
        }

        [HarmonyPatch(typeof(ActiveHealthController), nameof(ActiveHealthController.Kill))]
        private static class Immortality
        {
            [HarmonyPrefix]
            private static bool Prefix(ActiveHealthController __instance)
            {
                Player player = __instance.Player;
                if (player.IsYourPlayer)
                {
                    return !_playerImmortal.Value;
                }

                return !((_clonesImmortal.Value || _matrixRunning) && CloneList.Any(c => c.Player == player));
            }
        }

        /// <summary>Every bullet that reaches a clone or the player: where, with what, and what it cost.</summary>
        [HarmonyPatch(typeof(Player), nameof(Player.ApplyShot))]
        private static class RecordDamage
        {
            public struct Before
            {
                public Clone Clone;
                public float Health;
                public Dictionary<ArmorComponent, float> Durability;
            }

            [HarmonyPrefix]
            private static void Prefix(Player __instance, out Before __state)
            {
                __state = default;
                if (_matrixRunning)
                {
                    return;
                }

                Clone clone = CloneList.Find(c => c.Player == __instance);
                if (clone == null && !__instance.IsYourPlayer)
                {
                    return;
                }

                var armors = new List<ArmorComponent>();
                __instance.Inventory.GetPutOnArmorsNonAlloc(armors);
                __state = new Before
                {
                    Clone = clone,
                    Health = Total(__instance),
                    Durability = armors.ToDictionary(a => a, a => a.Repairable.Durability)
                };
            }

            [HarmonyPostfix]
            private static void Postfix(Player __instance, DamageInfo damageInfo, EBodyPart bodyPartType,
                EBodyPartColliderType colliderType, EArmorPlateCollider armorPlateCollider, PlayerHitInfo __result, Before __state)
            {
                if (__state.Durability == null || __result == null)
                {
                    return;
                }

                string armor = string.Join(" ", __state.Durability
                    .Where(a => a.Value != a.Key.Repairable.Durability)
                    .Select(a => $"class {a.Key.ArmorClass} -{a.Value - a.Key.Repairable.Durability:F2}"));
                string ammo = damageInfo.SourceId == null ? "?" : (damageInfo.SourceId + " ShortName").Localized();
                string where = armorPlateCollider != 0 ? armorPlateCollider.ToString() : colliderType.ToString();
                string outcome = damageInfo.DeflectedBy.HasValue ? "DEFLECTED" : damageInfo.BlockedBy.HasValue ? "BLOCKED" : "PEN";
                string line = $"{__state.Clone?.Name ?? "PLAYER"} {bodyPartType}/{where} {ammo} {outcome} " +
                              $"hp -{__state.Health - Total(__instance):F1}{(armor.Length > 0 ? " armor " + armor : "")}";
                HitLog.Add(line);
                Log(line);
                if (__state.Clone != null)
                {
                    StartMirroring(__state.Clone);
                }
            }
        }
    }
}
