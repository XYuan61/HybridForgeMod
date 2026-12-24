using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.Core;

namespace HybridForgeMod
{
    /// <summary>
    /// 混锻投掷的类型修正：**不单开武器类型**，靠「主用法是不是投掷」来判断。
    ///
    /// 为什么需要它：
    ///   `ItemObject.Type` 是**公开字段**，锻造时由模板的 `item_type` 写入
    ///   （`ItemObject.InitCraftedItemObject` 的 `itemType` 参数来自 `Template.ItemType`）。
    ///   我们的混合锻造模板只有一个（`item_type="OneHandedWeapon"`），所以「投掷武器」不能靠模板区分。
    ///   而投掷是否**真的能扔**，取决于三件事：
    ///     ① 描述符的 `WeaponClass` 是投掷类（`Crafting.SetWeaponData` 按它判投掷：给弹药数、精度、粘着帧）
    ///     ② 武器的 `ItemObject.Type` = `Thrown`（装备槽、弹药显示、UI 分类都看它）
    ///     ③ `WeaponComponentData.MaxDataValue` = 刀身的 `stack_amount`（一摞几根）
    ///   ①③ 已由「投掷档案的 ExplicitClass」+ 原生生成逻辑自动满足；**只差 ②**。
    ///
    /// 做法：在 `Crafting.GenerateItem` 的 Postfix 里看**主武器**的 `WeaponClass`——
    ///   是 `ThrowingAxe` / `ThrowingKnife` / `Javelin` 就把 `Type` 改成 `Thrown`。
    ///   ⇒ 判据正是维护者要的「只通过是否主用法为投掷来判断」。
    ///
    /// ⚠️ **不能挂 `InitCraftedItemObject`**：那个方法只填基础字段（名字/重量/Type…），
    ///   武器组件是它之后的 `CraftedItemGenerationHelper.GenerateCraftedItem`（`Crafting.GenerateItem` 内）
    ///   才生成的 ⇒ 在 `InitCraftedItemObject` 的 Postfix 里 `PrimaryWeapon` 还是 null，
    ///   判据永远拿不到东西（实机日志：Type 一直是 OneHandedWeapon、弹数停在刀身的 stack_amount）。
    /// ⚠️ `GenerateItem` 一处覆盖两条路径：新锻造与读档重建都走
    ///    `Crafting.SetItemObject` → `GenerateItem`。
    /// ⚠️ 非投掷的主武器**一律不动**（近战、长杆、其他 mod 的锻造武器都不受影响）。
    /// </summary>
    internal static class HybridForgeModThrownTypePatch
    {
        private const string HarmonyId = "HybridForgeMod.ThrownType";

        private static Harmony _harmony;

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
                MethodInfo target = AccessTools.Method(typeof(Crafting), "GenerateItem");
                if (target == null)
                {
                    HybridForgeModDebug.Error("ThrownType", "找不到 Crafting.GenerateItem，投掷类型修正未挂载");
                    return false;
                }

                Harmony harmony = new Harmony(HarmonyId);
                harmony.Patch(target,
                    postfix: new HarmonyMethod(AccessTools.Method(
                        typeof(HybridForgeModThrownTypePatch), "GenerateItemPostfix")));
                _harmony = harmony;

                HybridForgeModDebug.Always("ThrownType", "投掷类型修正已挂载（主用法是投掷 ⇒ Type=Thrown）");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("ThrownType", "挂载投掷类型修正时抛异常，未生效：" + e);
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
                HybridForgeModDebug.Always("ThrownType", "投掷类型修正已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("ThrownType", "卸载投掷类型修正时抛异常：" + e);
            }
        }

        /// <summary>
        /// ⚠️ Postfix 里绝不抛异常：它跑在锻造/读档的对象构建路径上，抛了会把整件武器搞坏。
        /// </summary>
        private static void GenerateItemPostfix(ref ItemObject itemObject)
        {
            try
            {
                if (itemObject == null)
                {
                    return;
                }

                WeaponComponentData primary = itemObject.PrimaryWeapon;
                if (primary == null)
                {
                    return;
                }

                WeaponClass weaponClass = primary.WeaponClass;
                if (weaponClass != WeaponClass.ThrowingAxe
                    && weaponClass != WeaponClass.ThrowingKnife
                    && weaponClass != WeaponClass.Javelin)
                {
                    return;
                }

                if (itemObject.Type != ItemObject.ItemTypeEnum.Thrown)
                {
                    itemObject.Type = ItemObject.ItemTypeEnum.Thrown;
                    HybridForgeModDebug.Info("ThrownType", "锻造武器 " + itemObject.StringId
                        + " 主用法是投掷（" + weaponClass + "）⇒ Type 改为 Thrown");
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("ThrownType", "修投掷类型时抛异常（已忽略）：" + e.Message);
            }
        }
    }
}
