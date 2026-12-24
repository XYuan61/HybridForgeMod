using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using TaleWorlds.CampaignSystem.ViewModelCollection.WeaponCrafting.WeaponDesign;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View;
using TaleWorlds.MountAndBlade.View.Tableaus.Thumbnails;

namespace HybridForgeMod
{
    /// <summary>
    /// 远程混锻（v1.2.0）的生成期补丁：让 4 部件锻造出来的弹药「真的能射、真能打疼人」。
    ///
    /// 挂四处：
    ///   ① WeaponComponentData.Init（中置）—— 只对两个远程描述符生效：
    ///        · maxDataValue = 面板弹药数（30~50）；原生 Crafting 对 Arrow/Bolt 这一支恒传 0
    ///        · 伤害类型兜底：刀身没有 &lt;Thrust&gt;（斧 / 锤 / 部分长杆 / 空刃）时，
    ///          把 &lt;Swing&gt; 的伤害与类型（砍 / 钝）借到 ThrustDamage / ThrustDamageType；
    ///          否则 DamageTypes.Invalid 会在命中判定里直接算 0 伤害（见 DefaultStrikeMagnitudeModel）
    ///        · 照原生箭矢 / 弩矢补 Accuracy / MissileSpeed / PassbySoundCode
    ///   ② Crafting.GenerateItem（后置）—— 只对 hybridforge_ranged 模板生效：
    ///        · ItemObject.Type：Arrow → Arrows、Bolt → Bolts（模板 item_type 只有一个值）
    ///        · 挂载位：箭矢 / 弩矢各自的原生 quiver 槽
    ///        · 工程器械头：火罐 → 借 Burning + AffectsAreaBig + 火罐尾迹 / 火伤；
    ///          葡萄弹 → 借 CanPenetrateShield + CanKnockDown；伤害按总重量的合理值覆盖
    ///   ③ 飞行网格：crafted 弹药的 flying mesh 原生只在 IsRangedWeapon && IsConsumable 时给，
    ///      而弹药是 IsAmmo（不能加 RangedWeapon，否则 IsAmmo 判定坏掉）⇒ 三个 GetFlyingMesh*
    ///      加前缀：对远程混锻的弹药返回 CraftedDataView 的 WeaponMesh。
    ///
    /// ⚠️ 所有补丁对非远程描述符 / 非远程模板一律原样放行；异常一律吞掉并放行。
    /// </summary>
    internal static class HybridForgeModRangedPatch
    {
        private const string HarmonyId = "HybridForgeMod.Ranged";

        /// <summary>工程器械头「按重量给合理值」的口径：弹伤 = 总重量(kg) × 20（至少 1）</summary>
        private const float SpecialDamagePerKg = 20f;

        // 挂具槽：用原生「投掷箭袋」那一组槽（与下面的原生空箭囊配套；箭矢不再用 quiver_back_top）
        private static readonly string[] ArrowHolsters = new string[] { "javelins", "javelins_2", "bow_hip", "bow_hip_2" };
        private static readonly string[] BoltHolsters = new string[] { "throwing_knife_2", "throwing_knife", "throwing_stone", "throwing_stone_2" };

        // 箭囊（原生空袋，不带箭）：借原生投掷武器的箭袋网格 + 其 _skeleton 骨点 ——
        // 骨点里逐支塞入「这把武器自己锻出来的模型」（照原生 Javelin 的 BuildHolsterMeshWithWeapon 机制），
        // 再加 quiver_deformer（随射击逐支减少）。不用新建任何 3D 资产。
        private const string ArrowQuiverMesh = "throwing_spear_quiver_3_2";
        private const string BoltQuiverMesh = "throwing_dagger_quiver_2";
        private const string ArrowQuiverBody = "bo_throwing_spear_quiver_3_2";
        private const string BoltQuiverBody = "bo_throwing_dagger_quiver_2";
        private const string AmmoBody = "bo_capsule_arrow";

        private static Harmony _harmony;
        private static int _initLogged;
        private static readonly HashSet<string> _warnedKeys = new HashSet<string>(StringComparer.Ordinal);

        internal static bool IsApplied { get { return _harmony != null; } }

        internal static bool Apply()
        {
            if (_harmony != null)
            {
                return true;
            }
            try
            {
                Harmony harmony = new Harmony(HarmonyId);

                MethodInfo initTarget = AccessTools.Method(typeof(WeaponComponentData), "Init");
                if (initTarget != null)
                {
                    harmony.Patch(initTarget,
                        prefix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModRangedPatch), "InitPrefix")));
                }
                else
                {
                    HybridForgeModDebug.Error("远程混锻", "找不到 WeaponComponentData.Init ⇒ 弹药数 / 伤害兜底未生效");
                }

                MethodInfo genTarget = AccessTools.Method(typeof(Crafting), "GenerateItem");
                if (genTarget != null)
                {
                    harmony.Patch(genTarget,
                        postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModRangedPatch), "GenerateItemPostfix")));
                }
                else
                {
                    HybridForgeModDebug.Error("远程混锻", "找不到 Crafting.GenerateItem ⇒ 弹药类型修正未生效");
                }

                // 飞行网格：三种 GetFlyingMesh* 重载
                TryPatchPrefix(harmony,
                    AccessTools.Method(typeof(ItemCollectionElementViewExtensions), "GetFlyingMeshCopy",
                        new Type[] { typeof(ItemObject), typeof(bool) }),
                    "ItemGetFlyingMeshCopyPrefix");
                TryPatchPrefix(harmony,
                    AccessTools.Method(typeof(WeaponComponentViewExtensions), "GetFlyingMeshCopy",
                        new Type[] { typeof(WeaponComponentData), typeof(ItemObject) }),
                    "ComponentGetFlyingMeshCopyPrefix");
                TryPatchPrefix(harmony,
                    AccessTools.Method(typeof(WeaponComponentViewExtensions), "GetFlyingMeshIfExists",
                        new Type[] { typeof(WeaponComponentData), typeof(ItemObject) }),
                    "ComponentGetFlyingMeshIfExistsPrefix");

                // 挂具 / 持有网格：原生对 Ammo 走 GetHolsterMeshCopy（crafted = 刀身 holster_mesh，常为 null 或刀鞘）。
                // 远程混锻弹药统一改成原生箭袋 / 弩袋：既防 ItemTableau NRE，也让「人物身上像箭矢挂袋」
                // （不是挂把近战武器）；背包图标仍用成品自己的网格（GetItemMeshForInventory 前缀）。
                TryPatchPrefix(harmony,
                    AccessTools.Method(typeof(ItemCollectionElementViewExtensions), "GetHolsterMeshCopy",
                        new Type[] { typeof(ItemObject) }),
                    "GetHolsterMeshCopyPrefix");
                TryPatchPrefix(harmony,
                    AccessTools.Method(typeof(ItemCollectionElementViewExtensions), "GetHolsterWithWeaponMeshCopy",
                        new Type[] { typeof(ItemObject), typeof(bool) }),
                    "GetHolsterWithWeaponMeshCopyPrefix");
                TryPatchPrefix(harmony,
                    AccessTools.Method(typeof(ItemCollectionElementViewExtensions), "GetHolsterMeshIfExists",
                        new Type[] { typeof(ItemObject) }),
                    "GetHolsterMeshIfExistsPrefix");
                TryPatchPrefix(harmony,
                    AccessTools.Method(typeof(ItemCollectionElementViewExtensions), "GetHolsterWithWeaponMeshIfExists",
                        new Type[] { typeof(ItemObject) }),
                    "GetHolsterWithWeaponMeshIfExistsPrefix");
                MethodInfo itemMeshTarget = AccessTools.Method(typeof(ItemCollectionElementViewExtensions), "GetItemMeshForInventory",
                    new Type[] { typeof(ItemRosterElement), typeof(bool) });
                if (itemMeshTarget != null)
                {
                    harmony.Patch(itemMeshTarget,
                        prefix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModRangedPatch), "GetItemMeshForInventoryPrefix")));
                }
                else
                {
                    HybridForgeModDebug.Warn("远程混锻", "找不到 GetItemMeshForInventory ⇒ 弹药背包网格未接管（挂具网格前缀仍在）");
                }

                // 物品缩略图机位：原生 GetItemPoseAndCameraForCraftedItem 只给近战武器类别配了相机，
                // 箭矢 / 弩矢在 crafted 路径拿不到相机 ⇒ 背包图标全黑。补成原生 arrow / bolt 机位。
                MethodInfo craftedPoseTarget = AccessTools.Method(typeof(ItemThumbnailCache), "GetItemPoseAndCameraForCraftedItem");
                if (craftedPoseTarget != null)
                {
                    harmony.Patch(craftedPoseTarget,
                        postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModRangedPatch), "CraftedItemThumbnailPosePostfix")));
                }
                else
                {
                    HybridForgeModDebug.Warn("远程混锻", "找不到 ItemThumbnailCache.GetItemPoseAndCameraForCraftedItem ⇒ 弹药缩略图机位未接管");
                }

                // 近战火罐爆炸：火罐头武器（近战 / 投掷）的近战命中走这里补一次小范围钝击爆炸；
                // 投掷 / 远程命中由原生导弹的 AffectsAreaBig 爆炸处理（blow.IsMissile 这里跳过）。
                TryPatchPostfix(harmony,
                    AccessTools.Method(typeof(Agent), "RegisterBlow", new Type[] { typeof(Blow), typeof(AttackCollisionData).MakeByRefType() }),
                    "AgentRegisterBlowPostfix");

                // 配件卡片排序（第一道）：把火罐 / 葡萄弹钉在「空件（None）」之后的最前
                // （原生 PieceTierComparer 按 Tier 升序；它们 tier=3 会被埋进 3 阶中间，卡片又不显示名字）
                MethodInfo pieceSortTarget = AccessTools.Method(typeof(WeaponDesignVM.PieceTierComparer), "Compare");
                if (pieceSortTarget != null)
                {
                    harmony.Patch(pieceSortTarget,
                        postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModRangedPatch), "PieceTierComparerComparePostfix")));
                }
                else
                {
                    HybridForgeModDebug.Warn("远程混锻", "找不到 WeaponDesignVM.PieceTierComparer.Compare ⇒ 火罐 / 葡萄弹的置顶排序未生效");
                }
                // 配件卡片排序（第二道，直接改列表）：挂在校验完默认选件之后（SelectDefaultPiecesForCurrentTemplate），
                // 这样移动卡片不会改变「默认选空件」；同时 Always 打前 8 张卡片的 id 取证
                MethodInfo defaultPiecesTarget = AccessTools.Method(typeof(WeaponDesignVM), "SelectDefaultPiecesForCurrentTemplate");
                if (defaultPiecesTarget != null)
                {
                    harmony.Patch(defaultPiecesTarget,
                        postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModRangedPatch), "DefaultPiecesSelectedPostfix")));
                }
                else
                {
                    HybridForgeModDebug.Warn("远程混锻", "找不到 WeaponDesignVM.SelectDefaultPiecesForCurrentTemplate ⇒ 刀身卡片置顶的后置未挂（Comparer 前缀仍在）");
                }

                _harmony = harmony;
                HybridForgeModDebug.Always("远程混锻", "远程混锻生成期补丁已挂载（弹药数 / 伤害兜底 / 类型 / 工程器械头 / 飞行与背包网格 / 挂具与缩略图 / 配件置顶 / 刀身置顶）");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("远程混锻", "挂载远程混锻生成期补丁时抛异常，未生效：" + e);
                return false;
            }
        }

        internal static void Unapply()
        {
            try
            {
                if (_harmony == null)
                {
                    return;
                }
                _harmony.UnpatchAll(HarmonyId);
                _harmony = null;
                _quiverMasters.Clear();
                HybridForgeModDebug.Always("远程混锻", "远程混锻生成期补丁已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("远程混锻", "卸载远程混锻生成期补丁时抛异常：" + e.Message);
            }
        }

        private static void TryPatchPrefix(Harmony harmony, MethodInfo target, string prefixName)
        {
            if (target == null)
            {
                HybridForgeModDebug.Warn("远程混锻", "找不到飞行网格方法 " + prefixName + " 的目标重载（飞行模型可能走不了定制网格）");
                return;
            }
            harmony.Patch(target,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModRangedPatch), prefixName)));
        }

        // ==================== ① WeaponComponentData.Init 中置 ====================

        /// <summary>参数名必须与原生 Init 一致（Harmony 按名注入）。只改远程描述符，其余一次都不多花。</summary>
        private static void InitPrefix(string weaponUsageName,
            ref DamageTypes thrustDamageType, ref DamageTypes swingDamageType,
            ref short maxDataValue, ref string passBySoundCode, ref int accuracy, ref int missileSpeed,
            ref int swingDamage, ref int thrustDamage)
        {
            try
            {
                if (!HybridForgeModRangedState.IsRangedDescriptionId(weaponUsageName))
                {
                    return;
                }

                maxDataValue = (short)HybridForgeModRangedState.AmmoCount;

                // 刀身没有 <Thrust>（斧 / 锤 / 部分长杆 / 空刃）⇒ 借 <Swing> 的伤害与类型；都没有 ⇒ 兜底钝击 + 1
                if (thrustDamageType == DamageTypes.Invalid || thrustDamage <= 0)
                {
                    if (swingDamageType != DamageTypes.Invalid && swingDamage > 0)
                    {
                        thrustDamageType = swingDamageType;
                        thrustDamage = swingDamage;
                    }
                }
                if (thrustDamageType == DamageTypes.Invalid)
                {
                    thrustDamageType = DamageTypes.Blunt;
                }
                if (thrustDamage <= 0)
                {
                    thrustDamage = 1;
                }

                // 照原生箭矢 / 弩矢（items.xml 不写 accuracy → 默认 100；missile_speed=10）
                accuracy = 100;
                missileSpeed = 10;
                passBySoundCode = "event:/mission/combat/missile/passby";

                if (_initLogged < 20)
                {
                    _initLogged++;
                    HybridForgeModDebug.Always("远程混锻", "[Init] " + weaponUsageName + "｜弹数=" + maxDataValue
                        + "｜刺=" + thrustDamage + "(" + thrustDamageType + ")｜挥=" + swingDamage + "(" + swingDamageType + ")");
                }
            }
            catch (Exception e)
            {
                WarnOnce("init", "InitPrefix 出错（已放行原生值）：" + e.Message);
            }
        }

        // ==================== ② Crafting.GenerateItem 后置 ====================

        private static void GenerateItemPostfix(ref ItemObject itemObject)
        {
            try
            {
                if (itemObject == null)
                {
                    return;
                }
                WeaponDesign design = itemObject.WeaponDesign;
                if (design == null || design.Template == null)
                {
                    return;
                }
                if (!HybridForgeModRangedState.IsRangedTemplateId(design.Template.StringId))
                {
                    ApplyMeleeHeadEffects(itemObject, design);
                    return;
                }
                WeaponComponentData primary = itemObject.PrimaryWeapon;
                if (primary == null)
                {
                    return;
                }

                WeaponClass weaponClass = primary.WeaponClass;
                if (weaponClass == WeaponClass.Arrow)
                {
                    if (itemObject.Type != ItemObject.ItemTypeEnum.Arrows)
                    {
                        itemObject.Type = ItemObject.ItemTypeEnum.Arrows;
                    }
                    ApplyHolsters(itemObject, false);
                    ApplyAmmoVisuals(itemObject, primary, false);
                }
                else if (weaponClass == WeaponClass.Bolt)
                {
                    if (itemObject.Type != ItemObject.ItemTypeEnum.Bolts)
                    {
                        itemObject.Type = ItemObject.ItemTypeEnum.Bolts;
                    }
                    ApplyHolsters(itemObject, true);
                    ApplyAmmoVisuals(itemObject, primary, true);
                }
                else
                {
                    return;
                }

                // 总重量 = 四件缩放后重量之和（同 CraftingStats._currentWeaponWeight）
                WeaponDesignElement[] used = design.UsedPieces;
                float totalWeight = 0f;
                if (used != null)
                {
                    for (int i = 0; i < used.Length; i++)
                    {
                        if (used[i] != null && used[i].IsValid)
                        {
                            totalWeight += used[i].ScaledWeight;
                        }
                    }
                }
                totalWeight = (float)Math.Round(totalWeight, 2);

                // ⚠️ 弹药「一摞 N 支」：引擎把 ItemObject.Weight 当作「每一支」的重量
                //    （EquipmentElement.GetEquipmentElementWeight = Weight × 弹数；MissionEquipment 同款）
                //    ⇒ 把四件总重摊成每支重（总重 / 弹数），否则一摞 40 支会按 40 倍重量压垮负重。
                int ammoCount = HybridForgeModRangedState.AmmoCount;
                if (ammoCount < 1) ammoCount = 1;
                float perUnit = (float)Math.Round(totalWeight / ammoCount, 3);
                if (perUnit < 0.01f) perUnit = 0.01f;
                SetItemWeight(itemObject, perUnit);
                // 照原生弹药：TotalInertia = 总重 × 0.05（Init 里被 × 弹数放大了，这里改回一致口径）
                SetTotalInertia(primary, totalWeight * 0.05f);

                CraftingPiece head = (used != null && used.Length > 0 && used[0] != null) ? used[0].CraftingPiece : null;
                if (head == null)
                {
                    RecalculateValue(itemObject);
                    return;
                }
                if (head.StringId == HybridForgeModRangedState.FirePotPieceId)
                {
                    ApplySpecialHead(primary, totalWeight, true);
                }
                else if (head.StringId == HybridForgeModRangedState.GrapeshotPieceId)
                {
                    ApplySpecialHead(primary, totalWeight, false);
                }
                RecalculateValue(itemObject);
            }
            catch (Exception e)
            {
                WarnOnce("gen", "GenerateItemPostfix 出错（已忽略）：" + e.Message);
            }
        }

        private static readonly PropertyInfo _itemHolstersProp = typeof(ItemObject).GetProperty("ItemHolsters",
            BindingFlags.Public | BindingFlags.Instance);
        private static readonly FieldInfo _holsterShiftField = typeof(ItemObject).GetField("<HolsterPositionShift>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private static void ApplyHolsters(ItemObject item, bool bolt)
        {
            try
            {
                if (item == null)
                {
                    return;
                }
                if (_itemHolstersProp != null)
                {
                    MethodInfo setter = _itemHolstersProp.GetSetMethod(true);
                    if (setter != null)
                    {
                        setter.Invoke(item, new object[] { bolt ? BoltHolsters : ArrowHolsters });
                    }
                }
                // 原生投掷箭囊（Javelin / ThrowingKnife 模板）的 default_item_holster_position_offset 都是 0,0,-0.1
                if (_holsterShiftField != null)
                {
                    _holsterShiftField.SetValue(item, new Vec3(0f, 0f, -0.1f));
                }
            }
            catch (Exception e)
            {
                WarnOnce("holsters", "写 ItemHolsters 失败（已忽略）：" + e.Message);
            }
        }

        private static readonly MethodInfo _determineValueMethod = typeof(ItemObject).GetMethod("DetermineValue",
            BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>Crafting.GenerateItem 里 DetermineValue 跑在我们改伤害 / 重量之前 ⇒ 改完重算一次价值</summary>
        private static void RecalculateValue(ItemObject item)
        {
            try
            {
                if (item != null && _determineValueMethod != null)
                {
                    _determineValueMethod.Invoke(item, null);
                }
            }
            catch (Exception e)
            {
                WarnOnce("value", "重算物品价值失败（已忽略）：" + e.Message);
            }
        }

        private static readonly FieldInfo _itemWeightField = typeof(ItemObject).GetField("<Weight>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo _totalInertiaField = typeof(WeaponComponentData).GetField("<TotalInertia>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

        private static void SetTotalInertia(WeaponComponentData primary, float inertia)
        {
            try
            {
                if (primary != null && _totalInertiaField != null)
                {
                    _totalInertiaField.SetValue(primary, inertia);
                }
            }
            catch (Exception e)
            {
                WarnOnce("inertia", "写 TotalInertia 失败（已忽略）：" + e.Message);
            }
        }

        /// <summary>
        /// 读档还原存档里的弹药数之后，把「每支重量 / 总惯性」按**那把武器自己的弹数**重算一遍
        /// （GenerateItem 时用的是面板当前弹数，可能和存档不一样）。由 UsageStorePatch.InitPostfix 调用。
        /// </summary>
        internal static void RefreshAmmoWeight(ItemObject item, int ammoCount)
        {
            try
            {
                if (item == null || item.WeaponDesign == null || item.WeaponDesign.Template == null)
                {
                    return;
                }
                if (!HybridForgeModRangedState.IsRangedTemplateId(item.WeaponDesign.Template.StringId))
                {
                    return;
                }
                WeaponComponentData primary = item.PrimaryWeapon;
                if (primary == null)
                {
                    return;
                }
                if (ammoCount < 1)
                {
                    ammoCount = 1;
                }
                float totalWeight = 0f;
                WeaponDesignElement[] used = item.WeaponDesign.UsedPieces;
                if (used != null)
                {
                    for (int i = 0; i < used.Length; i++)
                    {
                        if (used[i] != null && used[i].IsValid)
                        {
                            totalWeight += used[i].ScaledWeight;
                        }
                    }
                }
                totalWeight = (float)Math.Round(totalWeight, 2);
                float perUnit = (float)Math.Round(totalWeight / ammoCount, 3);
                if (perUnit < 0.01f)
                {
                    perUnit = 0.01f;
                }
                SetItemWeight(item, perUnit);
                SetTotalInertia(primary, totalWeight * 0.05f);
            }
            catch (Exception e)
            {
                WarnOnce("refreshWeight", "重算弹药重量失败（已忽略）：" + e.Message);
            }
        }

        private static void SetItemWeight(ItemObject item, float weight)
        {
            try
            {
                if (item != null && _itemWeightField != null)
                {
                    _itemWeightField.SetValue(item, weight);
                }
            }
            catch (Exception e)
            {
                WarnOnce("weight", "写 ItemObject.Weight 失败（已忽略）：" + e.Message);
            }
        }

        private static readonly FieldInfo _thrustDamageField = typeof(WeaponComponentData).GetField("<ThrustDamage>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo _thrustDamageTypeField = typeof(WeaponComponentData).GetField("<ThrustDamageType>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo _fireDamageField = typeof(WeaponComponentData).GetField("<FireDamage>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo _trailParticleField = typeof(WeaponComponentData).GetField("<TrailParticleName>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>火罐 / 葡萄弹：按总重量给伤害（弹伤 = 重量 × 20），并借原版效果 flags</summary>
        private static void ApplySpecialHead(WeaponComponentData primary, float weight, bool isFirePot)
        {
            try
            {
                if (primary == null)
                {
                    return;
                }
                int damage = (int)Math.Round(weight * SpecialDamagePerKg);
                if (damage < 1)
                {
                    damage = 1;
                }
                if (_thrustDamageField != null) _thrustDamageField.SetValue(primary, damage);
                if (_thrustDamageTypeField != null) _thrustDamageTypeField.SetValue(primary, DamageTypes.Blunt);

                // 工程器械头是「命中即碎 / 爆」，不沿用普通箭矢的「插住」（AmmoSticksWhenShot）
                primary.WeaponFlags &= ~WeaponFlags.AmmoSticksWhenShot;
                if (isFirePot)
                {
                    // 借原版 pot_projectile 的爆炸：Burning + AffectsAreaBig + 火罐尾迹 / 火伤
                    primary.WeaponFlags |= WeaponFlags.Burning | WeaponFlags.AffectsAreaBig
                        | WeaponFlags.CanPenetrateShield | WeaponFlags.LeavesTrail
                        | WeaponFlags.AmmoBreaksOnBounceBack | WeaponFlags.CanKillEvenIfBlunt;
                    if (_fireDamageField != null) _fireDamageField.SetValue(primary, damage);
                    if (_trailParticleField != null) _trailParticleField.SetValue(primary, "psys_game_burning_jar_trail");
                }
                else
                {
                    // 借原版葡萄弹的穿透 / 击倒 / 尾迹 / 碎裂（不自动加散射）
                    primary.WeaponFlags |= WeaponFlags.CanPenetrateShield | WeaponFlags.CanKnockDown
                        | WeaponFlags.LeavesTrail | WeaponFlags.AmmoCanBreakOnBounceBack
                        | WeaponFlags.CanKillEvenIfBlunt;
                }
                HybridForgeModDebug.Info("远程混锻", "工程器械头 " + (isFirePot ? "火罐" : "葡萄弹")
                    + "：总重量=" + weight.ToString("0.00") + "kg → 弹伤=" + damage + "（钝）｜flags=" + primary.WeaponFlags);
            }
            catch (Exception e)
            {
                WarnOnce("specialHead", "工程器械头修正失败（已忽略）：" + e.Message);
            }
        }

        private static int _quiverBuiltLogged;

        // ==================== ②b 近战混锻：工程器械头（维护者定：加进近战池） ====================

        /// <summary>
        /// 近战混锻（hybridforge_any）用到火罐 / 葡萄弹头时的效果：
        ///   · 火罐：借原版爆炸 flags（Burning | AffectsAreaBig | CanPenetrateShield | LeavesTrail | CanKillEvenIfBlunt）+
        ///           火罐尾迹 / 火伤 —— 投掷命中由原生导弹爆炸处理；近战命中由 Agent.RegisterBlow 后置补一次范围钝击爆炸
        ///   · 葡萄弹：钝击伤害（BladeData 本来就是 Blunt）+ CanKnockDown / CanPenetrateShield / CanKillEvenIfBlunt
        /// 不改伤害数值（近战伤害由 CraftingStats 按四件自然算）；不碰 Type（近战的 ThrownTypePatch 照旧）。
        /// </summary>
        private static void ApplyMeleeHeadEffects(ItemObject item, WeaponDesign design)
        {
            try
            {
                if (design == null || design.Template == null) return;
                if (design.Template.StringId != "hybridforge_any") return;
                WeaponDesignElement[] used = design.UsedPieces;
                CraftingPiece head = (used != null && used.Length > 0 && used[0] != null) ? used[0].CraftingPiece : null;
                if (head == null) return;
                bool firePot = head.StringId == HybridForgeModRangedState.FirePotPieceId;
                bool grapeshot = head.StringId == HybridForgeModRangedState.GrapeshotPieceId;
                if (!firePot && !grapeshot) return;
                WeaponComponent component = item != null ? item.WeaponComponent : null;
                if (component == null || component.Weapons == null) return;

                for (int i = 0; i < component.Weapons.Count; i++)
                {
                    WeaponComponentData w = component.Weapons[i];
                    if (w == null) continue;
                    if (firePot)
                    {
                        w.WeaponFlags |= WeaponFlags.Burning | WeaponFlags.AffectsArea | WeaponFlags.AffectsAreaBig
                            | WeaponFlags.CanPenetrateShield | WeaponFlags.LeavesTrail | WeaponFlags.CanKillEvenIfBlunt;
                        int fire = w.ThrustDamage + w.SwingDamage;
                        if (fire < 1) fire = 1;
                        if (_fireDamageField != null) _fireDamageField.SetValue(w, fire);
                        if (_trailParticleField != null) _trailParticleField.SetValue(w, "psys_game_burning_jar_trail");
                    }
                    else
                    {
                        w.WeaponFlags |= WeaponFlags.CanKnockDown | WeaponFlags.CanPenetrateShield | WeaponFlags.CanKillEvenIfBlunt;
                    }
                }
                HybridForgeModDebug.Always("远程混锻", "近战混锻工程器械头：" + (firePot ? "火罐" : "葡萄弹")
                    + " → 用法数=" + component.Weapons.Count + "｜flags=" + (component.Weapons.Count > 0 ? component.Weapons[0].WeaponFlags.ToString() : "?"));
            }
            catch (Exception e)
            {
                WarnOnce("meleeHead", "近战混锻工程器械头效果失败（已忽略）：" + e.Message);
            }
        }

        private static bool _inMeleeExplosion;
        private static int _meleeExplosionLogCount;
        private static int _meleeBurningDebugCount;

        /// <summary>爆炸表现：照 burning_jar 物理材质碰撞粒子 psys_burning_projectile_default_coll + 火罐撞击音效</summary>
        private static void SpawnExplosionFx(Mission mission, Vec3 center)
        {
            try
            {
                Scene scene = mission != null ? mission.Scene : null;
                if (scene != null)
                {
                    GameEntity fx = GameEntity.CreateEmpty(scene, false, false, false);
                    if (fx != null)
                    {
                        MatrixFrame frame = MatrixFrame.Identity;
                        frame.origin = center;
                        fx.SetFrame(ref frame, true);
                        fx.AddParticleSystemComponent("psys_burning_projectile_default_coll");
                    }
                }
                SoundEvent.PlaySound2D("event:/mission/combat/impact/burning_jar/default");
            }
            catch (Exception e)
            {
                WarnOnce("explosionFx", "爆炸特效失败（已忽略）：" + e.Message);
            }
        }

        /// <summary>
        /// 近战火罐爆炸：火罐头的近战命中（非导弹）在 Agent.RegisterBlow 后置里补一次小范围钝击爆炸。
        /// 判据 = 武器 flags 同时带 Burning + AffectsAreaBig（只有火罐头会加）。
        /// 直接命中者与攻击者不重复吃爆炸（照原生 MissileAreaDamageCallback 的口径）；不递归。
        /// </summary>
        private static void AgentRegisterBlowPostfix(Agent __instance, Blow blow)
        {
            try
            {
                if (_inMeleeExplosion || __instance == null) return;
                Mission mission = Mission.Current;
                if (mission == null) return;
                if (blow.IsMissile) return;
                WeaponFlags wf = blow.WeaponRecord.WeaponFlags;
                bool hasBurning = wf.HasAnyFlag(WeaponFlags.Burning);
                if (!wf.HasAllFlags(WeaponFlags.Burning | WeaponFlags.AffectsAreaBig))
                {
                    if (hasBurning && _meleeBurningDebugCount < 3)
                    {
                        _meleeBurningDebugCount++;
                        HybridForgeModDebug.Always("远程混锻", "近战带 Burning 的命中未触发爆炸：flags=" + wf
                            + "｜class=" + blow.WeaponRecord.WeaponClass);
                    }
                    return;
                }
                if (_meleeExplosionLogCount < 8)
                {
                    _meleeExplosionLogCount++;
                    HybridForgeModDebug.Always("远程混锻", "近战火罐命中触发：owner=#" + blow.OwnerId + " victim=#"
                        + (__instance != null ? __instance.Index : -1) + "｜直伤=" + blow.InflictedDamage + "｜flags=" + wf);
                }

                int baseDamage = blow.InflictedDamage;
                if (baseDamage < 15) baseDamage = 15;
                const float radius = 2.6f;
                const float fullRadius = 1.4f;
                Vec3 center = blow.GlobalPosition;
                SpawnExplosionFx(mission, center);
                Agent attacker = null;
                try { attacker = mission.FindAgentWithIndex(blow.OwnerId); } catch { }
                MBList<Agent> nearby = new MBList<Agent>();
                mission.GetNearbyAgents(center.AsVec2, radius, nearby);
                int aoeHits = 0;
                _inMeleeExplosion = true;
                try
                {
                    for (int i = 0; i < nearby.Count; i++)
                    {
                        Agent target = nearby[i];
                        if (target == null || target == __instance || target == attacker) continue;
                        if (!target.IsActive() || target.CurrentMortalityState == Agent.MortalityState.Invulnerable) continue;
                        float dist = target.Position.Distance(center);
                        if (dist > radius) continue;
                        float factor = dist <= fullRadius ? 1f : (radius - dist) / (radius - fullRadius);
                        if (factor < 0.3f) factor = 0.3f;
                        int dmg = (int)Math.Round(baseDamage * factor);
                        if (dmg < 1) dmg = 1;
                        Blow aoe = blow;
                        aoe.GlobalPosition = target.Position;
                        aoe.BoneIndex = 0;
                        aoe.VictimBodyPart = BoneBodyPartType.Abdomen;
                        aoe.DamageType = DamageTypes.Blunt;
                        aoe.DamageCalculated = true;
                        aoe.InflictedDamage = dmg;
                        aoe.SelfInflictedDamage = 0;
                        aoe.AbsorbedByArmor = 0;
                        aoe.BlowFlag = BlowFlags.None;
                        aoe.StrikeType = StrikeType.Swing;
                        aoe.WeaponRecord.StartingPosition = target.Position;
                        aoe.WeaponRecord.CurrentPosition = target.Position;
                        AttackCollisionData cd = AttackCollisionData.GetAttackCollisionDataForDebugPurpose(
                            false, false, false, true, false, false, false, false, false, false, false, false,
                            CombatCollisionResult.StrikeAgent, -1, 0, 2, 0, BoneBodyPartType.Abdomen, -1,
                            Agent.UsageDirection.AttackLeft, -1, CombatHitResultFlags.NormalHit,
                            0.5f, 1f, 0f, 0f, 0f, 0f, 0f, 0f, Vec3.Up, blow.Direction, aoe.GlobalPosition, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Up);
                        target.RegisterBlow(aoe, in cd);
                        aoeHits++;
                    }
                    if (_meleeExplosionLogCount < 8)
                    {
                        HybridForgeModDebug.Always("远程混锻", "近战火罐爆炸：2.6m 范围命中 " + aoeHits + " 个目标（直接命中者与攻击者除外）");
                    }
                }
                finally
                {
                    _inMeleeExplosion = false;
                }
            }
            catch (Exception e)
            {
                _inMeleeExplosion = false;
                WarnOnce("meleeExplosion", "近战火罐爆炸失败（已忽略）：" + e.Message);
            }
        }

        // ==================== ③b 挂具 / 背包网格（对齐原生箭矢 / 弩矢） ====================

        private static bool IsOurRangedAmmo(ItemObject item)
        {
            if (item == null || item.WeaponDesign == null || item.WeaponDesign.Template == null)
            {
                return false;
            }
            if (!HybridForgeModRangedState.IsRangedTemplateId(item.WeaponDesign.Template.StringId))
            {
                return false;
            }
            WeaponComponentData primary = item.PrimaryWeapon;
            if (primary == null)
            {
                return false;
            }
            return primary.WeaponClass == WeaponClass.Arrow || primary.WeaponClass == WeaponClass.Bolt;
        }

        private static bool IsBoltAmmo(ItemObject item)
        {
            WeaponComponentData primary = item != null ? item.PrimaryWeapon : null;
            return primary != null && primary.WeaponClass == WeaponClass.Bolt;
        }

        private static string QuiverMeshFor(ItemObject item)
        {
            return IsBoltAmmo(item) ? BoltQuiverMesh : ArrowQuiverMesh;
        }

        /// <summary>
        /// 原生空箭囊袋体（复制一份）。照原生 CraftedDataView.BuildHolsterMeshWithWeapon 的袋体摆位：
        /// Frame.origin.z += PiecePivotDistances[PieceTypeToScaleHolsterWith]（缩放件时一起缩）。
        /// </summary>
        private static MetaMesh BuildQuiverBagCopy(ItemObject item, bool batched)
        {
            try
            {
                WeaponDesign design = item != null ? item.WeaponDesign : null;
                if (design == null || design.UsedPieces == null) return null;
                MetaMesh bag = MetaMesh.GetCopy(QuiverMeshFor(item), false, true);
                if (bag == null) return null;
                int scaleType = (int)design.Template.PieceTypeToScaleHolsterWith;
                if (scaleType >= 0 && scaleType < design.UsedPieces.Length && design.UsedPieces[scaleType] != null)
                {
                    MatrixFrame frame = bag.Frame;
                    frame.origin += new Vec3(0f, 0f, design.PiecePivotDistances[scaleType], -1f);
                    WeaponDesignElement piece = design.UsedPieces[scaleType];
                    if (piece.IsPieceScaled)
                    {
                        Vec3 s = piece.CraftingPiece.FullScale ? (Vec3.One * piece.ScaleFactor) : new Vec3(1f, 1f, piece.ScaleFactor, -1f);
                        frame.Scale(in s);
                    }
                    bag.Frame = frame;
                }
                return bag;
            }
            catch (Exception e)
            {
                WarnOnce("bagFrame", "箭囊袋体摆位失败（已忽略）：" + e.Message);
                return MetaMesh.GetCopy(QuiverMeshFor(item), true, false);
            }
        }

        private static MetaMesh BuildQuiverBagOnly(ItemObject item, bool batched)
        {
            MetaMesh bag = BuildQuiverBagCopy(item, batched);
            if (bag == null) return null;
            MetaMesh built = MetaMesh.CreateMetaMesh((string)null);
            built.MergeMultiMeshes(bag);
            return built;
        }

        /// <summary>
        /// 背后的箭囊（HolsterMeshWithWeapon）：原生空箭囊袋体 + 逐支放入成品自己锻出来的模型。
        /// 照原生 CraftedDataView.BuildHolsterMeshWithWeapon 的骨点流程，但**箭的源网格自建、且只取有网格的件**：
        ///   · 不能直接调 CraftedDataView.BuildWeaponMesh：它会对空刀身 / 空护手这类 mesh="" 的件也 GetCopy，
        ///     空子网格进 BatchMultiMeshesMultiple 会卡死 / 崩（玩家 v1.5.7 入战 0xC0000005、本机 batched=True 卡死）；
        ///     原生只在隐藏了空件（hidden_piece_types_on_holster）的投掷模板上走这条路，从没遇到空件。
        ///   · 所以逐 BuildOrders 取件：`string.IsNullOrEmpty(MeshName)` 的件跳过；缩放 / 摆位照原生。
        /// </summary>
        private static MetaMesh BuildQuiverWithArrowMesh(ItemObject item, bool batched)
        {
            try
            {
                WeaponDesign design = item != null ? item.WeaponDesign : null;
                if (design == null || design.UsedPieces == null) return null;
                string skelName = QuiverMeshFor(item) + "_skeleton";
                MetaMesh built = MetaMesh.CreateMetaMesh((string)null);
                bool skelExists = Skeleton.SkeletonModelExist(skelName);
                bool log = _quiverBuiltLogged < 4;
                if (log)
                {
                    _quiverBuiltLogged++;
                    HybridForgeModDebug.Always("远程混锻", "箭囊构建：袋=" + QuiverMeshFor(item) + "｜骨=" + skelName
                        + "｜存在=" + skelExists + "｜batched=" + batched + "｜template=" + design.Template.StringId);
                }
                if (skelExists)
                {
                    MetaMesh weaponMesh = BuildQuiverArrowSourceMesh(design, batched);
                    int srcCount = weaponMesh != null ? weaponMesh.MeshCount : 0;
                    if (log) HybridForgeModDebug.Always("远程混锻", "箭囊源网格：子网格=" + srcCount);
                    if (weaponMesh != null && srcCount > 0)
                    {
                        WeaponDesignElement blade = design.UsedPieces[0];
                        float pivotDiff = design.PiecePivotDistances[0] - (blade != null ? blade.ScaledDistanceToPreviousPiece : 0f);
                        Skeleton skel = Skeleton.CreateFromModel(skelName);
                        int boneCount = skel.GetBoneCount();
                        List<MetaMesh> list = new List<MetaMesh>();
                        for (sbyte b = 1; b < boneCount; b++)
                        {
                            MatrixFrame boneFrame = skel.GetBoneEntitialRestFrame(b, false);
                            if (design.Template.RotateWeaponInHolster)
                            {
                                boneFrame.rotation.RotateAboutForward((float)Math.PI);
                            }
                            MetaMesh arrowCopy = weaponMesh.CreateCopy();
                            if (arrowCopy == null) continue;
                            MatrixFrame frame = new MatrixFrame(in boneFrame.rotation, in boneFrame.origin);
                            frame.Elevate(-pivotDiff);
                            arrowCopy.Frame = frame;
                            if (batched)
                            {
                                int num3 = 8 - (b - 1);
                                arrowCopy.SetShaderToMaterial("quiver_deformer");
                                arrowCopy.SetFactor1Linear((uint)(419430400uL * (ulong)num3));
                                list.Add(arrowCopy);
                            }
                            else
                            {
                                built.MergeMultiMeshes(arrowCopy);
                            }
                        }
                        if (log) HybridForgeModDebug.Always("远程混锻", "箭囊骨点：骨数=" + boneCount + "｜待批量副本=" + list.Count + "｜batched=" + batched);
                        if (list.Count > 0)
                        {
                            built.BatchMultiMeshesMultiple(list);
                            if (log) HybridForgeModDebug.Always("远程混锻", "箭囊骨点批量合并完成");
                        }
                    }
                }
                MetaMesh bag = BuildQuiverBagCopy(item, batched);
                if (bag != null)
                {
                    built.MergeMultiMeshes(bag);
                    if (log) HybridForgeModDebug.Always("远程混锻", "箭囊组装完成：合并袋体");
                }
                else if (log)
                {
                    HybridForgeModDebug.Always("远程混锻", "箭囊组装完成：袋体为空");
                }
                return built;
            }
            catch (Exception e)
            {
                WarnOnce("quiverBones", "箭囊骨点塞箭失败（已放行原生）：" + e.Message);
                return null;
            }
        }

        /// <summary>箭囊里每支「箭」的源网格：照 CraftedDataView.BuildWeaponMesh 的拼装，但跳过 mesh="" 的空件</summary>
        private static MetaMesh BuildQuiverArrowSourceMesh(WeaponDesign design, bool batched)
        {
            MetaMesh built = MetaMesh.CreateMetaMesh((string)null);
            List<MetaMesh> batchList = new List<MetaMesh>();
            PieceData[] buildOrders = design.Template.BuildOrders;
            if (buildOrders != null)
            {
                for (int i = 0; i < buildOrders.Length; i++)
                {
                    int typeIndex = (int)buildOrders[i].PieceType;
                    if (typeIndex < 0 || typeIndex >= design.UsedPieces.Length) continue;
                    WeaponDesignElement element = design.UsedPieces[typeIndex];
                    if (element == null || !element.IsValid) continue;
                    CraftingPiece piece = element.CraftingPiece;
                    if (piece == null || string.IsNullOrEmpty(piece.MeshName)) continue; // 空件没有网格，跳过
                    if (typeIndex >= design.PiecePivotDistances.Length) continue;
                    float pivot = design.PiecePivotDistances[typeIndex];
                    if (float.IsNaN(pivot)) continue;
                    MetaMesh copy = MetaMesh.GetCopy(piece.MeshName, true, false);
                    if (copy == null) continue;
                    if (!batched) copy.ClearMeshesForOtherLods(0);
                    Mat3 identity = Mat3.Identity;
                    Vec3 position = pivot * Vec3.Up;
                    MatrixFrame frame = new MatrixFrame(in identity, in position);
                    if (element.IsPieceScaled)
                    {
                        Vec3 scale = piece.FullScale ? (Vec3.One * element.ScaleFactor) : new Vec3(1f, 1f, element.ScaleFactor, -1f);
                        frame.Scale(in scale);
                    }
                    copy.Frame = frame;
                    if (copy.HasClothData())
                    {
                        built.MergeMultiMeshes(copy);
                        built.AssignClothBodyFrom(copy);
                    }
                    else if (batched)
                    {
                        batchList.Add(copy);
                    }
                    else
                    {
                        built.MergeMultiMeshes(copy);
                    }
                }
            }
            if (batched && batchList.Count > 0) built.BatchMultiMeshesMultiple(batchList);
            built.SetEditDataPolicy((EditDataPolicy)1);
            if (batched) built.SetLodBias(1);
            return built;
        }

        // 挂具母版缓存：每个物品只构建一次（统一走**非批量** Merge 路径）。
        // ⚠️ 两个已踩的坑：
        //   1) PreloadHelper.PreloadItems 在「全局 EditData 缓存开启」窗口里调 IfExists：那里新建 MetaMesh 会产出坏对象
        //      ⇒ IfExists 只返回已缓存母版（不新建），没有就返回 null 让 PreloadHelper 跳过；构建只发生在 Copy 路径。
        //   2) 批量（BatchMultiMeshesMultiple + quiver_deformer）路径在玩家 v1.5.7（0xC0000005）与本机 1.4.8（batched=True
        //      卡死）都出事；非批量 Merge 路径（玩家日志里 batched=False ×2）是跑通过的
        //      ⇒ 目前无论请求 needBatchedVersion 与否，都构建/返回**非批量**母版（箭不随剩余数消失，但保证不崩）；
        //         等批量路径单独验证后再启用。若以后要放开：BuildQuiverWithArrowMesh(item, true) 已保留，改这里即可。
        private sealed class QuiverMasterEntry
        {
            public MetaMesh NonBatched;
        }

        private static readonly Dictionary<ItemObject, QuiverMasterEntry> _quiverMasters = new Dictionary<ItemObject, QuiverMasterEntry>();

        private static MetaMesh GetQuiverMaster(ItemObject item, bool batchedRequested)
        {
            QuiverMasterEntry entry;
            if (!_quiverMasters.TryGetValue(item, out entry) || entry == null)
            {
                if (_quiverMasters.Count >= 96) _quiverMasters.Clear();
                entry = new QuiverMasterEntry();
                _quiverMasters[item] = entry;
            }
            MetaMesh master = entry.NonBatched;
            if (master == null)
            {
                master = BuildQuiverWithArrowMesh(item, false);
                entry.NonBatched = master;
            }
            return master;
        }

        private static MetaMesh GetCachedQuiverMaster(ItemObject item)
        {
            QuiverMasterEntry entry;
            if (item != null && _quiverMasters.TryGetValue(item, out entry) && entry != null)
            {
                return entry.NonBatched;
            }
            return null;
        }

        /// <summary>
        /// 挂具（HolsterMesh）：与 HolsterMeshWithWeapon 返回同一份「原生空箭囊 + 成品箭」（照原生箭矢：
        /// 两个字段都是同一个带箭的箭袋）—— 不管引擎在背后显示时取哪一个字段，看到的都是带我们箭的箭囊。
        /// </summary>
        private static bool GetHolsterMeshCopyPrefix(ItemObject item, ref MetaMesh __result)
        {
            try
            {
                if (!IsOurRangedAmmo(item)) return true;
                MetaMesh master = GetQuiverMaster(item, true);
                __result = master != null ? master.CreateCopy() : null;
                if (__result == null) __result = BuildQuiverBagOnly(item, true);
                if (__result == null) __result = MetaMesh.GetCopy(QuiverMeshFor(item), true, false);
                return false;
            }
            catch (Exception e)
            {
                WarnOnce("holsterMesh", "取弹药挂具网格失败（已放行原生）：" + e.Message);
                return true;
            }
        }

        /// <summary>配装 / 持有：原生空箭囊 + 成品自身模型当箭（见 BuildQuiverWithArrowMesh）</summary>
        private static bool GetHolsterWithWeaponMeshCopyPrefix(ItemObject item, bool needBatchedVersion, ref MetaMesh __result)
        {
            try
            {
                if (!IsOurRangedAmmo(item)) return true;
                MetaMesh master = GetQuiverMaster(item, needBatchedVersion);
                __result = master != null ? master.CreateCopy() : null;
                if (__result == null) __result = MetaMesh.GetCopy(QuiverMeshFor(item), true, false);
                return false;
            }
            catch (Exception e)
            {
                WarnOnce("holsterWithWeapon", "取弹药挂具网格失败（已放行原生）：" + e.Message);
                return true;
            }
        }

        /// <summary>
        /// 预载路径（PreloadHelper 用 IfExists 读 crafted 挂具）：**只返回已缓存的母版，绝不在这里新建网格**
        /// （见上方「挂具母版缓存」注释）；没有缓存时返回 null 让 PreloadHelper 跳过，避免在 EditData 缓存窗口内造坏网格。
        /// </summary>
        private static bool GetHolsterMeshIfExistsPrefix(ItemObject item, ref MetaMesh __result)
        {
            try
            {
                if (!IsOurRangedAmmo(item)) return true;
                __result = GetCachedQuiverMaster(item);
                return false;
            }
            catch (Exception e)
            {
                WarnOnce("holsterMeshIfExists", "预载弹药挂具网格失败（已放行原生）：" + e.Message);
                return true;
            }
        }

        private static bool GetHolsterWithWeaponMeshIfExistsPrefix(ItemObject item, ref MetaMesh __result)
        {
            try
            {
                if (!IsOurRangedAmmo(item)) return true;
                __result = GetCachedQuiverMaster(item);
                return false;
            }
            catch (Exception e)
            {
                WarnOnce("holsterWithWeaponIfExists", "预载弹药挂具网格失败（已放行原生）：" + e.Message);
                return true;
            }
        }

        /// <summary>背包图标 / 提示图：用成品自己的网格（和近战混锻一致）；箭袋只给人物挂具用</summary>
        private static bool GetItemMeshForInventoryPrefix(ItemRosterElement rosterElement, ref MetaMesh __result)
        {
            try
            {
                ItemObject item = rosterElement.EquipmentElement.Item;
                if (!IsOurRangedAmmo(item)) return true;
                MetaMesh mesh = item.GetMultiMesh(false, false, false);
                if (mesh == null) return true;
                __result = mesh;
                return false;
            }
            catch (Exception e)
            {
                WarnOnce("inventoryMesh", "取弹药背包网格失败（已放行原生）：" + e.Message);
                return true;
            }
        }

        private static void TryPatchPostfix(Harmony harmony, MethodInfo target, string postfixName)
        {
            try
            {
                if (target != null)
                {
                    MethodInfo postfix = AccessTools.Method(typeof(HybridForgeModRangedPatch), postfixName);
                    if (postfix != null)
                    {
                        harmony.Patch(target, postfix: new HarmonyMethod(postfix));
                        return;
                    }
                }
                HybridForgeModDebug.Warn("远程混锻", "后置补丁挂载失败：" + postfixName);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("远程混锻", "后置补丁挂载异常（继续其它补丁）：" + postfixName + " ⇒ " + e.Message);
            }
        }

        // ==================== ③c 弹药「模型与朝向」对齐原生 ====================

        private static readonly FieldInfo _frameField = typeof(WeaponComponentData).GetField("<Frame>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo _stickingFrameField = typeof(WeaponComponentData).GetField("<StickingFrame>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo _bodyNameField = typeof(ItemObject).GetField("<BodyName>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo _holsterBodyNameField = typeof(ItemObject).GetField("<HolsterBodyName>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo _holsterMeshNameField = typeof(ItemObject).GetField("<HolsterMeshName>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo _holsterWithWeaponMeshNameField = typeof(ItemObject).GetField("<HolsterWithWeaponMeshName>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>
        /// 照原生箭矢 / 弩矢补齐「模型与使用」字段（item XML 里对应 holster_mesh / holster_mesh_with_weapon /
        /// body_name / holster_body_name / rotation / sticking_position / sticking_rotation）：
        ///   · 挂具网格与物理体名：箭袋（arrow_bl_g_quiver / bo_arrow_bl_g_quiver）或弩袋（bolt_bl_a_quiver / bo_axe_short）
        ///   · Frame（rotation）：箭矢 (0,-80,25)、弩矢 (180,0,0) —— 不设则搭弓时箭身横着，像握了把近战武器
        ///   · StickingFrame：sticking_rotation (90,0,0) + 按箭长的 sticking_position
        /// </summary>
        private static void ApplyAmmoVisuals(ItemObject item, WeaponComponentData primary, bool bolt)
        {
            try
            {
                if (item == null || primary == null) return;
                string quiverMesh = bolt ? BoltQuiverMesh : ArrowQuiverMesh;
                string quiverBody = bolt ? BoltQuiverBody : ArrowQuiverBody;
                if (_holsterMeshNameField != null) _holsterMeshNameField.SetValue(item, quiverMesh);
                if (_holsterWithWeaponMeshNameField != null) _holsterWithWeaponMeshNameField.SetValue(item, quiverMesh);
                if (_bodyNameField != null) _bodyNameField.SetValue(item, AmmoBody);
                if (_holsterBodyNameField != null) _holsterBodyNameField.SetValue(item, quiverBody);

                Mat3 rot = Mat3.Identity;
                if (bolt)
                {
                    rot.RotateAboutSide((float)Math.PI);
                }
                else
                {
                    rot.RotateAboutUp(25f * (float)Math.PI / 180f);
                    rot.RotateAboutForward(-80f * (float)Math.PI / 180f);
                }
                Vec3 zero = new Vec3(0f, 0f, 0f, -1f);
                if (_frameField != null) _frameField.SetValue(primary, new MatrixFrame(in rot, in zero));

                Mat3 stickRot = Mat3.Identity;
                stickRot.RotateAboutSide(90f * (float)Math.PI / 180f);
                Vec3 pos = new Vec3(0f, -primary.WeaponLength * 0.01f, 0f, -1f);
                Vec3 origin = stickRot.TransformToParent(in pos);
                if (_stickingFrameField != null) _stickingFrameField.SetValue(primary, new MatrixFrame(in stickRot, in origin));
            }
            catch (Exception e)
            {
                WarnOnce("ammoVisuals", "补齐弹药模型字段失败（已忽略）：" + e.Message);
            }
        }

        /// <summary>
        /// 背包缩略图机位：原生 GetItemPoseAndCameraForCraftedItem 只给近战武器类别配了相机
        /// （剑 / 斧 / 匕首 / 投掷 / 长杆等），箭矢(Arrow) / 弩矢(Bolt) 没有分支 ⇒ camera 只有默认空相机 ⇒ 缩略图全黑。
        /// 补成原生非 crafted 箭矢用的 arrow_cam / arrow_frame（弩矢 bolt_cam / bolt_frame）。
        /// </summary>
        private static void CraftedItemThumbnailPosePostfix(ItemObject item, Scene scene, ref Camera camera, ref MatrixFrame itemFrame)
        {
            try
            {
                if (!IsOurRangedAmmo(item) || scene == null) return;
                WeaponComponentData primary = item.PrimaryWeapon;
                string tag = (primary != null && primary.WeaponClass == WeaponClass.Bolt) ? "bolt" : "arrow";
                GameEntity camEntity = scene.FindEntityWithTag(tag + "_cam");
                if (camEntity != null)
                {
                    camera = Camera.CreateCamera();
                    Vec3 camParams = default(Vec3);
                    camEntity.GetCameraParamsFromCameraScript(camera, ref camParams);
                }
                GameEntity frameEntity = scene.FindEntityWithTag(tag + "_frame");
                if (frameEntity != null)
                {
                    itemFrame = frameEntity.GetGlobalFrame();
                    frameEntity.SetVisibilityExcludeParents(false);
                }
            }
            catch (Exception e)
            {
                WarnOnce("thumbnail", "弹药缩略图摆位失败（已忽略）：" + e.Message);
            }
        }

        // ==================== ③ 飞行网格 ====================

        private static bool ItemGetFlyingMeshCopyPrefix(ItemObject item, bool needBatchedVersion, ref MetaMesh __result)
        {
            return TryGetCraftedFlyingMesh(item, needBatchedVersion, true, ref __result);
        }

        private static bool ComponentGetFlyingMeshCopyPrefix(WeaponComponentData weaponComponentData, ItemObject item, ref MetaMesh __result)
        {
            return TryGetCraftedFlyingMesh(item, true, true, ref __result);
        }

        private static bool ComponentGetFlyingMeshIfExistsPrefix(WeaponComponentData weaponComponentData, ItemObject item, ref MetaMesh __result)
        {
            // 原生 GetFlyingMeshIfExists 返回内部网格本身（不 CreateCopy）—— 保持一致
            return TryGetCraftedFlyingMesh(item, true, false, ref __result);
        }

        /// <summary>true = 放行原生；false = 已填好 __result 并跳过原生</summary>
        private static bool TryGetCraftedFlyingMesh(ItemObject item, bool batched, bool copy, ref MetaMesh __result)
        {
            try
            {
                if (item == null || item.WeaponDesign == null)
                {
                    return true;
                }
                WeaponComponentData primary = item.PrimaryWeapon;
                if (primary == null)
                {
                    return true;
                }
                WeaponClass weaponClass = primary.WeaponClass;
                if ((weaponClass != WeaponClass.Arrow && weaponClass != WeaponClass.Bolt)
                    || !primary.IsConsumable
                    || !HybridForgeModRangedState.IsRangedDescriptionId(primary.WeaponDescriptionId))
                {
                    return true;
                }
                CraftedDataView view = CraftedDataViewManager.GetCraftedDataView(item.WeaponDesign);
                if (view == null)
                {
                    return true;
                }
                MetaMesh mesh = batched ? view.WeaponMesh : view.NonBatchedWeaponMesh;
                __result = mesh == null ? null : (copy ? mesh.CreateCopy() : mesh);
                return false;
            }
            catch (Exception e)
            {
                WarnOnce("flyingMesh", "取飞行网格失败（已放行原生）：" + e.Message);
                return true;
            }
        }

        // ==================== ④ 配件卡片排序：工程器械头置顶 ====================

        private static int HeadSortRank(CraftingPieceVM vm)
        {
            if (vm == null || vm.CraftingPiece == null || vm.CraftingPiece.CraftingPiece == null)
            {
                return 2;
            }
            string id = vm.CraftingPiece.CraftingPiece.StringId;
            if (id == HybridForgeModRangedState.FirePotPieceId) return 0;
            if (id == HybridForgeModRangedState.GrapeshotPieceId) return 1;
            return 2;
        }

        /// <summary>
        /// 原生 PieceTierComparer：IsEmpty（空网格件）→ Tier 升序 → StringId。
        /// 火罐 / 葡萄弹 tier=3，会被埋进 3 阶卡片中间；而卡片上只显示图标不显示名字 ⇒ 玩家找不到。
        /// 这里只改「非空件」之间的比较：火罐(0) → 葡萄弹(1) → 其它(2)；空件保持原生最前。
        /// </summary>
        private static void PieceTierComparerComparePostfix(CraftingPieceVM x, CraftingPieceVM y, ref int __result)
        {
            try
            {
                if (x == null || y == null) return;
                if (x.IsEmpty != y.IsEmpty) return;   // 空件（None）原生就在最前，不动
                int rx = HeadSortRank(x);
                int ry = HeadSortRank(y);
                if (rx == ry) return;
                __result = rx < ry ? -1 : 1;
            }
            catch (Exception e)
            {
                WarnOnce("pieceSort", "配件排序补丁出错（已放行原生结果）：" + e.Message);
            }
        }

        private static readonly FieldInfo _craftingField = typeof(WeaponDesignVM).GetField("_crafting", BindingFlags.Instance | BindingFlags.NonPublic);
        private static int _bladeOrderLogged;

        /// <summary>
        /// 刀身卡片置顶（第二道，直接改列表）：挂在校验 / 默认选件之后（SelectDefaultPiecesForCurrentTemplate），
        /// 移动卡片不改变默认选件（远程默认仍是空件）。
        ///   远程混锻：None → 火罐 → 葡萄弹 → 其余；近战混锻：火罐 → 葡萄弹 → 其余（空件不挪）。
        /// 原生 PieceTierComparer（旧版本只有 Tier→StringId）会把两件埋进 3 阶、空件也不在最前。
        /// 每次刷新 Always 打前 8 张的 id（给真机取证）。
        /// </summary>
        private static void DefaultPiecesSelectedPostfix(WeaponDesignVM __instance)
        {
            try
            {
                if (__instance == null) return;
                Crafting crafting = _craftingField != null ? _craftingField.GetValue(__instance) as Crafting : null;
                if (crafting == null || crafting.CurrentCraftingTemplate == null) return;
                string templateId = crafting.CurrentCraftingTemplate.StringId;
                bool ranged = HybridForgeModRangedState.IsRangedTemplateId(templateId);
                bool melee = templateId == "hybridforge_any";
                if (!ranged && !melee) return;
                MBBindingList<CraftingPieceVM> list = __instance.BladePieceList != null ? __instance.BladePieceList.Pieces : null;
                if (list == null) return;

                CraftingPieceVM emptyBlade = null;
                CraftingPieceVM firePot = null;
                CraftingPieceVM grapeshot = null;
                for (int i = 0; i < list.Count; i++)
                {
                    CraftingPieceVM vm = list[i];
                    CraftingPiece p = (vm != null && vm.CraftingPiece != null) ? vm.CraftingPiece.CraftingPiece : null;
                    if (p == null) continue;
                    if (p.StringId == HybridForgeModRangedState.FirePotPieceId) firePot = vm;
                    else if (p.StringId == HybridForgeModRangedState.GrapeshotPieceId) grapeshot = vm;
                    else if (p.PieceType == CraftingPiece.PieceTypes.Blade && vm.IsEmpty) emptyBlade = vm;
                }

                if (firePot != null) list.Remove(firePot);
                if (grapeshot != null) list.Remove(grapeshot);
                int insertAt = 0;
                if (ranged && emptyBlade != null)
                {
                    list.Remove(emptyBlade);
                    list.Insert(0, emptyBlade);
                    insertAt = 1;
                }
                if (grapeshot != null) list.Insert(insertAt, grapeshot);
                if (firePot != null) list.Insert(insertAt, firePot);

                if (_bladeOrderLogged < 4)
                {
                    _bladeOrderLogged++;
                    StringBuilder sb = new StringBuilder();
                    int n = Math.Min(8, list.Count);
                    for (int i = 0; i < n; i++)
                    {
                        CraftingPieceVM vm = list[i];
                        string id = (vm != null && vm.CraftingPiece != null && vm.CraftingPiece.CraftingPiece != null)
                            ? vm.CraftingPiece.CraftingPiece.StringId : "?";
                        if (i > 0) sb.Append(", ");
                        sb.Append(id);
                        if (vm != null && vm.IsFilteredOut) sb.Append("[filtered]");
                    }
                    HybridForgeModDebug.Always("远程混锻", "[" + templateId + "] 刀身卡片前 " + n + " 张（共 " + list.Count + "）：" + sb
                        + "｜找到火罐=" + (firePot != null) + " 葡萄弹=" + (grapeshot != null));
                }
            }
            catch (Exception e)
            {
                WarnOnce("bladeOrder", "刀身卡片置顶失败（已忽略）：" + e.Message);
            }
        }

        /// <summary>按 key 去重：同一类告警只打一次，不同类的告警互不遮蔽</summary>
        private static void WarnOnce(string key, string message)
        {
            try
            {
                if (!_warnedKeys.Add(key))
                {
                    return;
                }
            }
            catch
            {
                // 去重失败就照打
            }
            HybridForgeModDebug.Warn("远程混锻", message);
        }
    }
}
