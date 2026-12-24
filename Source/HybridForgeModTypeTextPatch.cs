using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.CampaignSystem.ViewModelCollection.Inventory;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection;
using TaleWorlds.Core.ViewModelCollection.Information;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;

namespace HybridForgeMod
{
    /// <summary>
    /// 【B16】把混锻武器的「类型」文本统一显示成「混锻」。
    ///
    /// 为什么只在显示层动手：
    ///   `ItemTypeEnum` / `WeaponClass` 都是游戏 DLL 里的编译期枚举，加不了「混锻」成员；
    ///   而玩家能看到的类型只剩三处文本 —— 装备 tooltip、物品菜单对比、地上武器描述。
    ///   这三处都是「按当前用法的 WeaponClass 查 str_inventory_weapon」或「按 ItemTypeEnum 查
    ///   str_inventory_type_&lt;int&gt;」拼出来的字符串，Postfix 改 Value 即可，**不动任何原生逻辑**。
    ///
    /// 判定混锻：`item.WeaponDesign.Template.StringId` 以 `hybridforge_` 开头
    ///   （用模板 id 而不是物品名/描述符 id —— 前者是唯一可靠来源；B12 若加投掷模板也自动覆盖）。
    ///
    /// ⚠️ 三处都是每次悬停/打开菜单都会跑的路径 ⇒ 判空与判定必须在改文本之前；异常一律吞掉（放行原生结果）。
    /// </summary>
    internal static class HybridForgeModTypeTextPatch
    {
        private const string HarmonyId = "HybridForgeMod.TypeText";

        /// <summary>玩家看到的统一类型名（已有 GameText：`str_crafting_template.hybridforge_any` = 混锻）</summary>
        private const string MixedDisplayName = "混锻";

        /// <summary>装备 tooltip 的「类型」行标签（原生 `{=zMMqgxb1}Type`）</summary>
        private static readonly string TypeLabel = new TextObject("{=zMMqgxb1}Type").ToString();

        /// <summary>装备 tooltip 的「类别」行标签（原生 `{=sqdzHOPe}Class`）</summary>
        private static readonly string ClassLabel = new TextObject("{=sqdzHOPe}Class").ToString();

        /// <summary>物品菜单的「类别」行标签（原生 `ItemMenuVM._classText` = `{=8cad4a279770f269c4bb0dc7a357ee1e}Class: `）</summary>
        private static readonly string MenuClassLabel = new TextObject("{=8cad4a279770f269c4bb0dc7a357ee1e}Class: ").ToString();

        /// <summary>`SpawnedItemEntity._weapon`（private 字段，MissionWeapon 结构）</summary>
        private static AccessTools.FieldRef<SpawnedItemEntity, MissionWeapon> _spawnedWeaponRef;

        private static Harmony _harmony;

        internal static bool IsApplied
        {
            get { return _harmony != null; }
        }

        /// <summary>挂载（只挂一次；手动挂，不用 PatchAll）</summary>
        internal static bool Apply()
        {
            if (_harmony != null)
            {
                return true;
            }

            try
            {
                Harmony harmony = new Harmony(HarmonyId);

                MethodInfo itemTooltip = AccessTools.Method(typeof(TooltipRefresherCollection), "RefreshItemTooltip");
                if (itemTooltip != null)
                {
                    harmony.Patch(itemTooltip, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(HybridForgeModTypeTextPatch), "RefreshItemTooltipPostfix")));
                }
                else
                {
                    HybridForgeModDebug.Error("TypeText", "找不到 TooltipRefresherCollection.RefreshItemTooltip，装备详情里的类型文本不会改写");
                }

                MethodInfo itemMenu = AccessTools.Method(typeof(ItemMenuVM), "SetWeaponComponentTooltip");
                if (itemMenu != null)
                {
                    harmony.Patch(itemMenu, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(HybridForgeModTypeTextPatch), "SetWeaponComponentTooltipPostfix")));
                }
                else
                {
                    HybridForgeModDebug.Error("TypeText", "找不到 ItemMenuVM.SetWeaponComponentTooltip，物品菜单里的类型文本不会改写");
                }

                MethodInfo spawnedDesc = AccessTools.Method(typeof(SpawnedItemEntity), "GetDescriptionMessage");
                if (spawnedDesc != null)
                {
                    harmony.Patch(spawnedDesc, postfix: new HarmonyMethod(
                        AccessTools.Method(typeof(HybridForgeModTypeTextPatch), "GetDescriptionMessagePostfix")));
                }
                else
                {
                    HybridForgeModDebug.Error("TypeText", "找不到 SpawnedItemEntity.GetDescriptionMessage，地上武器的类型文本不会改写");
                }

                _spawnedWeaponRef = AccessTools.FieldRefAccess<SpawnedItemEntity, MissionWeapon>("_weapon");

                _harmony = harmony;
                HybridForgeModDebug.Always("TypeText", "混锻类型文本补丁已挂载（装备详情 / 物品菜单 / 地上武器）");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("TypeText", "挂载混锻类型文本补丁时抛异常，未生效：" + e);
                return false;
            }
        }

        /// <summary>卸载（精确 Unpatch 我们自己挂的那一批）</summary>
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
                _spawnedWeaponRef = null;
                HybridForgeModDebug.Always("TypeText", "混锻类型文本补丁已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("TypeText", "卸载混锻类型文本补丁时抛异常：" + e);
            }
        }

        /// <summary>装备 tooltip：Type 行（物品类型）与 Class 行（当前用法的类别）都改成「混锻」</summary>
        private static void RefreshItemTooltipPostfix(PropertyBasedTooltipVM propertyBasedTooltipVM, object[] args)
        {
            try
            {
                if (propertyBasedTooltipVM == null || args == null || args.Length == 0)
                {
                    return;
                }

                ItemObject item = null;
                if (args[0] is EquipmentElement)
                {
                    item = ((EquipmentElement)args[0]).Item;
                }
                if (!IsHybridItem(item))
                {
                    return;
                }

                var list = propertyBasedTooltipVM.TooltipPropertyList;
                if (list == null)
                {
                    return;
                }
                for (int i = 0; i < list.Count; i++)
                {
                    TooltipProperty property = list[i];
                    if (property == null)
                    {
                        continue;
                    }
                    if (property.DefinitionLabel == TypeLabel || property.DefinitionLabel == ClassLabel)
                    {
                        property.ValueLabel = DisplayNameFor(item);
                    }
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("TypeText", "改写装备详情类型文本时出错（已放行原生结果）：" + e.Message);
            }
        }

        /// <summary>物品菜单（背包右侧对比面板）：Class 行改成「混锻」</summary>
        private static void SetWeaponComponentTooltipPostfix(ItemMenuVM __instance)
        {
            try
            {
                if (__instance == null)
                {
                    return;
                }

                FieldInfo targetField = AccessTools.Field(typeof(ItemMenuVM), "_targetItem");
                ItemVM itemVM = targetField == null ? null : targetField.GetValue(__instance) as ItemVM;
                if (itemVM == null)
                {
                    return;
                }
                ItemObject item = itemVM.ItemRosterElement.EquipmentElement.Item;
                if (!IsHybridItem(item))
                {
                    return;
                }

                var list = __instance.TargetItemProperties;
                if (list == null)
                {
                    return;
                }
                for (int i = 0; i < list.Count; i++)
                {
                    TooltipProperty property = list[i];
                    if (property == null)
                    {
                        continue;
                    }
                    if (property.DefinitionLabel == MenuClassLabel)
                    {
                        property.ValueLabel = DisplayNameFor(item);
                    }
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("TypeText", "改写物品菜单类型文本时出错（已放行原生结果）：" + e.Message);
            }
        }

        /// <summary>地上武器描述：整句换成「混锻」</summary>
        private static void GetDescriptionMessagePostfix(SpawnedItemEntity __instance, bool fillUp, ref TextObject __result)
        {
            try
            {
                if (__instance == null || !fillUp || _spawnedWeaponRef == null)
                {
                    return;
                }
                MissionWeapon weapon = _spawnedWeaponRef(__instance);
                if (!IsHybridItem(weapon.Item))
                {
                    return;
                }
                __result = new TextObject(DisplayNameFor(weapon.Item));
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("TypeText", "改写地上武器类型文本时出错（已放行原生结果）：" + e.Message);
            }
        }

        /// <summary>玩家看到的类型名：近战混锻 →「混锻」；远程混锻 →「远程混锻」（v1.2.0）</summary>
        private static string DisplayNameFor(ItemObject item)
        {
            WeaponDesign design = item == null ? null : item.WeaponDesign;
            if (design != null && design.Template != null
                && design.Template.StringId == HybridForgeModRangedState.TemplateId)
            {
                return "远程混锻";
            }
            return MixedDisplayName;
        }

        /// <summary>混锻物品判定：锻造模板 id 前缀 `hybridforge_`</summary>
        private static bool IsHybridItem(ItemObject item)
        {
            if (item == null)
            {
                return false;
            }
            WeaponDesign design = item.WeaponDesign;
            if (design == null || design.Template == null)
            {
                return false;
            }
            string templateId = design.Template.StringId;
            return !string.IsNullOrEmpty(templateId)
                && templateId.StartsWith("hybridforge_", StringComparison.Ordinal);
        }
    }
}
