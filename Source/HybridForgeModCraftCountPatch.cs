using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace HybridForgeMod
{
    /// <summary>
    /// 锻造数量：投掷武器一次造出几根。
    ///
    /// 需求（维护者）：「然后是正常投掷武器的数量选择。可以自由选择锻造多少根」。
    ///
    /// 机制（本轮查实）：
    ///   · 投掷武器「一摞几根」= 刀身的 `stack_amount` → `WeaponComponentData.MaxDataValue`（`short`，`private set`）
    ///       ⇒ `Crafting.SetWeaponData` 里 `maxDataValue = bladeData.StackAmount`。空刀身只有 1，所以投掷武器默认一摞 1 根。
    ///   · 自由锻造的产出点：`CraftingCampaignBehavior.CreateCraftedWeaponInFreeBuildMode`
    ///       → 内部 `PartyBase.MainParty.ItemRoster.AddToCounts(itemObject, 1)` **固定 1 个**。
    ///   ⇒ 本补丁在它的 **Postfix** 上：补足数量（`AddToCounts(result, count-1)`）+ 反射写
    ///      `MaxDataValue = count`（一摞上限）。只对 `ItemType == Thrown` 生效 ——
    ///      近战武器一次出一把，不受影响。
    ///
    /// ⚠️ 反射写的是 backing field（`<MaxDataValue>k__BackingField`），属性本身是 `private set`。
    /// ⚠️ 失败时**必须留日志并退回 1 根**（不能静默：玩家会以为数量选项没生效）。
    /// </summary>
    internal static class HybridForgeModCraftCountPatch
    {
        private const string HarmonyId = "HybridForgeMod.CraftCount";

        private static Harmony _harmony;
        private static FieldInfo _maxDataValueField;
        private static bool _fieldResolved;

        // ══════════ 【B46-DIAG】ItemFlags 读取探针（临时诊断：民用图标为什么不显示）══════════
        //
        // 事实：数据层已证实 ItemFlags=71303168（Civilian|Stealth）——锻造出厂、存档快照、
        //   读档还原三处都打出来了，零 ERROR。但维护者在物品栏看不到民用图标。
        //   UI 绑定链：`InventoryItemTuple` prefab 的 `IsCivilian` ← `SPItemVM` 的 `IsCivilianItem` 赋值
        //   （`Item.ItemFlags.HasAnyFlag(Civilian)`）← `ItemObject.ItemFlags`（本探针挂的 getter）。
        // ⇒ 这里直接记录「谁在读 / 读到什么」，一次测试就能分清是「UI 读到 0」还是「数据都对、别处丢的」。
        // ⚠️ 临时诊断：定位后关掉 `ProbeEnabled` 或删除整段。
        internal static bool ProbeEnabled = true;
        private static readonly Dictionary<string, HashSet<string>> _itemFlagsProbe =
            new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        internal static bool IsApplied
        {
            get { return _harmony != null; }
        }

        internal static bool Apply()
        {
            if (_harmony != null)
            {
                return true;
            }

            try
            {
                MethodInfo target = AccessTools.Method(
                    typeof(CraftingCampaignBehavior),
                    "CreateCraftedWeaponInFreeBuildMode",
                    new Type[] { typeof(Hero), typeof(WeaponDesign), typeof(ItemModifier) });
                if (target == null)
                {
                    HybridForgeModDebug.Error("CraftCount", "找不到 CreateCraftedWeaponInFreeBuildMode，锻造数量补丁未挂载");
                    return false;
                }

                Harmony harmony = new Harmony(HarmonyId);
                harmony.Patch(target,
                    postfix: new HarmonyMethod(AccessTools.Method(
                        typeof(HybridForgeModCraftCountPatch), "CreateCraftedWeaponInFreeBuildModePostfix")));

                // 【B46-DIAG】ItemFlags 读取探针（临时）：谁在读、读到什么 —— 定位「民用图标不显示」
                MethodInfo flagsGetter = AccessTools.PropertyGetter(typeof(ItemObject), "ItemFlags");
                if (flagsGetter != null)
                {
                    harmony.Patch(flagsGetter,
                        postfix: new HarmonyMethod(AccessTools.Method(
                            typeof(HybridForgeModCraftCountPatch), "ItemFlagsGetterPostfix")));
                    HybridForgeModDebug.Always("特性探针", "ItemFlags getter 探针已挂载（临时诊断：谁在读 / 读到什么）");
                }
                else
                {
                    HybridForgeModDebug.Warn("特性探针", "找不到 ItemObject.ItemFlags 的 getter ⇒ 探针未挂载");
                }

                _harmony = harmony;

                HybridForgeModDebug.Always("CraftCount", "锻造数量补丁已挂载（投掷武器可按面板数量产出）");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("CraftCount", "挂载锻造数量补丁时抛异常，未生效：" + e);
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
                HybridForgeModDebug.Always("CraftCount", "锻造数量补丁已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("CraftCount", "卸载锻造数量补丁时抛异常：" + e);
            }
        }

        // ==================== 【B46-DIAG】探针实现 ====================

        /// <summary>
        /// `ItemObject.ItemFlags` 自动属性 getter 的 Postfix —— 每个 (武器, 调用方) 打一行。
        /// ⚠️ 热路径（战斗中 `IsCivilian` 每帧会读）：只在 `ProbeEnabled` 且 id 命中时走，其余一次判断就返回。
        /// </summary>
        private static void ItemFlagsGetterPostfix(ItemObject __instance, ref ItemFlags __result)
        {
            try
            {
                if (!ProbeEnabled || __instance == null || string.IsNullOrEmpty(__instance.StringId))
                {
                    return;
                }
                string id = __instance.StringId;
                if (id.IndexOf("forge_", StringComparison.Ordinal) < 0
                    && id.IndexOf("hybridforge", StringComparison.Ordinal) < 0)
                {
                    return;
                }
                string who = DescribeFrames(2);
                HashSet<string> seen;
                if (!_itemFlagsProbe.TryGetValue(id, out seen))
                {
                    seen = new HashSet<string>(StringComparer.Ordinal);
                    _itemFlagsProbe[id] = seen;
                }
                if (!seen.Add(who))
                {
                    return;
                }
                HybridForgeModDebug.Always("特性探针", id + " ⇒ ItemFlags=" + (int)__result
                    + "（Civilian=" + (((__result & ItemFlags.Civilian) != 0) ? "有" : "无")
                    + " / Stealth=" + (((__result & ItemFlags.Stealth) != 0) ? "有" : "无")
                    + "）｜调用方: " + who);
            }
            catch
            {
            }
        }

        /// <summary>栈前两帧的「类名.方法名」，只给探针用</summary>
        private static string DescribeFrames(int count)
        {
            try
            {
                var st = new System.Diagnostics.StackTrace(2, false);
                var sb = new StringBuilder();
                int n = Math.Min(count, st.FrameCount);
                for (int i = 0; i < n; i++)
                {
                    var frame = st.GetFrame(i);
                    MethodBase m = frame == null ? null : frame.GetMethod();
                    if (i > 0) sb.Append(" ← ");
                    sb.Append(m == null ? "?" : ((m.DeclaringType == null ? "?" : m.DeclaringType.Name) + "." + m.Name));
                }
                return sb.Length == 0 ? "?" : sb.ToString();
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>
        /// ⚠️ Postfix 里**绝不抛异常**（会让锻造流程崩在"已经加进背包"之后）。
        /// </summary>
        private static void CreateCraftedWeaponInFreeBuildModePostfix(ItemObject __result)
        {
            try
            {
                if (__result == null)
                {
                    return;
                }

                // ① 物品级特性（民用 / 隐蔽）——所有混锻武器都适用，而且**只在这里写**：
                //    Crafting.GenerateItem 是「新锻造 + 读档重建」共用出口，写在那里会把旧武器也改成
                //    当前面板的选择；CreateCraftedWeaponInFreeBuildMode 只在玩家真的锻造时走。
                // v1.2.0：面板的「民用 / 隐蔽」是近战混锻的选项，远程混锻弹药不吃这一套
                if (__result.WeaponDesign != null && __result.WeaponDesign.Template != null
                    && __result.WeaponDesign.Template.StringId == HybridForgeModPoolBuilder.TemplateId)
                {
                    ApplyItemFlags(__result);
                }

                // 【B42】眼睛：锻造出的这把**最终态**一行（在写特性之后、改数量之前打，
                //   所以 MaxData 仍是刀身原值；改完之后 Postfix 尾部还有一条「锻造完成」，两条合起来才是全貌）
                HybridForgeModDebug.Always("锻造出厂", HybridForgeModUsageStorePatch.DescribeWeapon(__result));

                // ② 一次性产出数量：只对投掷武器有意义（近战本来就一把）
                int count = HybridForgeModUsageMatrix.CraftCount;
                if (count <= 1)
                {
                    return;
                }

                if (__result.Type != ItemObject.ItemTypeEnum.Thrown)
                {
                    return;
                }

                // ⚠️ **不要 AddToCounts**：那会造出 N 个独立物品（各 1 支），
                //   玩家看到的是"锻了 8 把"而不是"一把里 8 支"。
                //   原生已经给了 1 个 ItemObject，把它的一摞上限改成 N 就够
                //   （背包里 1 个 stack、显示 ×N）。
                if (!SetMaxDataValue(__result, count))
                {
                    HybridForgeModDebug.Warn("CraftCount", "写 MaxDataValue 失败 ⇒ 本次数量按原生 1 支");
                }
                else
                {
                    HybridForgeModDebug.Always("CraftCount", "投掷武器一摞 " + count + " 支（" + __result.StringId + "）");
                // 【B42】眼睛：改完数量后的最终态（MaxData 应该 = count）
                HybridForgeModDebug.Always("锻造成品", HybridForgeModUsageStorePatch.DescribeWeapon(__result));
                // 【B44】关键一击：`__result` 是不是真的就是背包里那个？从 ItemRoster 回读验证。
                //   `CreateCraftedWeaponInternal` 里 `AddToCounts(itemObject, 1)` 用的就是这个对象，
                //   但维护者实测「进背包的不是好的那个」⇒ 不再靠推断，直接从背包侧读出来对照。
                DumpPlayerRoster("锻造后");
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("CraftCount", "锻造数量 Postfix 抛异常（已吞掉，产出退回默认值）：" + e);
            }
        }

        private static FieldInfo _itemFlagsField;
        private static bool _itemFlagsResolved;

        /// <summary>
        /// 把面板勾的「民用 / 隐蔽」并到 ItemObject.ItemFlags 上。
        /// ⚠️ 是**并**（OR），不是覆盖：刀身自带的 Civilian 不会被抹掉。
        /// ⚠️ 没勾任何一项时**完全不动**（保持刀身原值）。
        /// </summary>
        /// <summary>
        /// 【B44】把玩家背包里所有混锻武器（id 含 forge_ / hybridforge / smithmod_temp_）盘点一遍。
        /// 用途：`__result` 好不等于**背包里那条**好——这一步从 `ItemRoster` 侧读，才是维护者实际看到的东西。
        /// ⚠️ 只在锻造 Postfix 里调（低频），且内部 self-catch，绝不抛到锻造流程上。
        /// </summary>
        internal static void DumpPlayerRoster(string tag)
        {
            try
            {
                TaleWorlds.CampaignSystem.Roster.ItemRoster roster = PartyBase.MainParty != null ? PartyBase.MainParty.ItemRoster : null;
                if (roster == null)
                {
                    return;
                }
                int shown = 0;
                for (int i = 0; i < roster.Count && shown < 40; i++)
                {
                    var element = roster[i];
                    var equipment = element.EquipmentElement;
                    ItemObject item = equipment.Item;
                    if (item == null || string.IsNullOrEmpty(item.StringId))
                    {
                        continue;
                    }
                    string id = item.StringId;
                    if (id.IndexOf("forge_", StringComparison.Ordinal) < 0
                        && id.IndexOf("hybridforge", StringComparison.Ordinal) < 0
                        && id.IndexOf("smithmod_temp_", StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }
                    HybridForgeModDebug.Always("背包盘点", "[" + tag + "] 数量=" + element.Amount + " "
                        + HybridForgeModUsageStorePatch.DescribeWeapon(item));
                    shown++;
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("背包盘点", "盘点背包时出错（已忽略）：" + e.Message);
            }
        }

        /// <summary>外部（读档还原）按存档里的位写物品特性</summary>
        internal static void ApplyItemFlagsRaw(ItemObject item, int flags)
        {
            try
            {
                if (item == null || flags == 0) return;
                ResolveItemFlagsField();
                if (_itemFlagsField == null) return;
                ItemFlags current = (ItemFlags)_itemFlagsField.GetValue(item);
                _itemFlagsField.SetValue(item, current | (ItemFlags)flags);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("CraftCount", "还原 ItemFlags 失败（已忽略）：" + e.Message);
            }
        }

        private static void ResolveItemFlagsField()
        {
            if (_itemFlagsResolved) return;
            _itemFlagsResolved = true;
            _itemFlagsField = typeof(ItemObject).GetField(
                "<ItemFlags>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (_itemFlagsField == null)
            {
                HybridForgeModDebug.Error("CraftCount", "找不到 ItemObject.ItemFlags 的 backing field；民用/隐蔽无法写入");
            }
        }

        private static void ApplyItemFlags(ItemObject item)
        {
            try
            {
                if (item == null) return;
                ItemFlags extra = HybridForgeModUsageMatrix.ExtraItemFlags;
                if (extra == (ItemFlags)0) return;

                if (!_itemFlagsResolved)
                {
                    _itemFlagsResolved = true;
                    _itemFlagsField = typeof(ItemObject).GetField(
                        "<ItemFlags>k__BackingField",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    if (_itemFlagsField == null)
                    {
                        HybridForgeModDebug.Error("CraftCount", "找不到 ItemObject.ItemFlags 的 backing field；民用/隐蔽无法写入");
                    }
                }
                if (_itemFlagsField == null) return;

                ItemFlags current = (ItemFlags)_itemFlagsField.GetValue(item);
                _itemFlagsField.SetValue(item, current | extra);
                HybridForgeModDebug.Info("CraftCount", "物品特性 " + item.StringId
                    + " ⇒ " + (current | extra));
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("CraftCount", "写 ItemFlags 失败（已忽略）：" + e.Message);
            }
        }

        /// <summary>反射写 `WeaponComponentData.MaxDataValue`（backing field；属性是 private set）</summary>
        internal static bool SetMaxDataValue(ItemObject item, int count)
        {
            try
            {
                if (item == null)
                {
                    return false;
                }
                WeaponComponentData primary = item.PrimaryWeapon;
                if (primary == null)
                {
                    return false;
                }

                if (!_fieldResolved)
                {
                    _fieldResolved = true;
                    _maxDataValueField = typeof(WeaponComponentData).GetField(
                        "<MaxDataValue>k__BackingField",
                        BindingFlags.Instance | BindingFlags.NonPublic);
                    if (_maxDataValueField == null)
                    {
                        HybridForgeModDebug.Error("CraftCount", "找不到 WeaponComponentData 的 MaxDataValue backing field");
                    }
                }
                if (_maxDataValueField == null)
                {
                    return false;
                }

                _maxDataValueField.SetValue(primary, (short)count);
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("CraftCount", "反射写 MaxDataValue 抛异常：" + e.Message);
                return false;
            }
        }
    }
}
