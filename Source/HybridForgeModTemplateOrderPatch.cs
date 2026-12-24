using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem.ViewModelCollection.WeaponCrafting.WeaponDesign;
using TaleWorlds.Core;

namespace HybridForgeMod
{
    /// <summary>
    /// 把「混锻」固定在铁匠铺武器类型列表的**最后一项**。
    ///
    /// 为什么需要它：
    ///   铁匠铺的列表是 `_primaryUsages = CraftingTemplate.All.ToList()` 之后
    ///   用 `TemplateComparer` 排序的，而那个比较器是
    ///     `string.Compare(x.StringId, y.StringId, OrdinalIgnoreCase)`
    ///   —— 纯粹按**模板 id 的字母序**。我们的 id 是 `hybridforge_any`（h 开头），
    ///   于是夹在 `Dagger`(D) 与 `Javelin`(J) 之间，看起来像"匕首旁边多出来一个"。
    ///
    /// 为什么不改 id：
    ///   id 是**存档级标识** —— 配方面板按 `WeaponTemplateId` 匹配、
    ///   MeritMod 英灵殿按 `TemplateId` 还原武器。改名会让已存的配方/武器全部失效。
    ///   ⇒ 所以只动**排序结果**，不动数据。
    ///
    /// 做法：Postfix 排序器。只有当"一个是我们、一个不是"时才改结果；
    ///   两边都不是（或都是）时保持原生比较结果不动 ⇒ 原生 12 个模板之间的相对顺序完全不变。
    /// </summary>
    internal static class HybridForgeModTemplateOrderPatch
    {
        private const string HarmonyId = "HybridForgeMod.TemplateOrder";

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
                System.Reflection.MethodInfo target = AccessTools.Method(
                    typeof(WeaponDesignVM.TemplateComparer), "Compare");
                if (target == null)
                {
                    HybridForgeModDebug.Error("TemplateOrder", "找不到 WeaponDesignVM.TemplateComparer.Compare，「混锻」的列表位置未调整");
                    return false;
                }

                Harmony harmony = new Harmony(HarmonyId);
                harmony.Patch(target,
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModTemplateOrderPatch), "ComparePostfix")));
                _harmony = harmony;

                HybridForgeModDebug.Always("TemplateOrder", "武器类型排序补丁已挂载（「混锻」固定排最后）");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("TemplateOrder", "挂载武器类型排序补丁时抛异常，未生效：" + e);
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
                HybridForgeModDebug.Always("TemplateOrder", "武器类型排序补丁已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("TemplateOrder", "卸载武器类型排序补丁时抛异常：" + e);
            }
        }

        /// <summary>排序档位：原生 0；混锻 1；远程混锻 2（⇒ 列表末尾依次是「混锻」「远程混锻」相邻）</summary>
        private static int RankOf(CraftingTemplate template)
        {
            if (template == null)
            {
                return 0;
            }
            if (template.StringId == HybridForgeModPoolBuilder.TemplateId)
            {
                return 1;
            }
            if (template.StringId == HybridForgeModRangedState.TemplateId)
            {
                return 2;
            }
            return 0;
        }

        /// <summary>
        /// ⚠️ 只在档位不同时才动手；原生之间 / 同一个我们的模板之间原样放行。
        /// 异常一律吞掉（放行原生结果）—— 排序错了顶多位置难看，绝不能让它影响铁匠铺打开。
        /// </summary>
        private static void ComparePostfix(CraftingTemplate x, CraftingTemplate y, ref int __result)
        {
            try
            {
                int rx = RankOf(x);
                int ry = RankOf(y);
                if (rx == ry)
                {
                    return;
                }
                __result = rx < ry ? -1 : 1;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("TemplateOrder", "比较器补丁出错（已放行原生结果）：" + e.Message);
            }
        }
    }
}
