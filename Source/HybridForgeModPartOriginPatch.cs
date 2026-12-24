using System;
using HarmonyLib;
using TaleWorlds.CampaignSystem.ViewModelCollection;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection.Information;

namespace HybridForgeMod
{
    /// <summary>
    /// 给**配件**的悬浮介绍加一行「原本用于」——
    /// 混锻把全部配件混在一起以后，玩家会看到一堆原本不属于同一把武器的零件，
    /// 却看不出"这个刀身本来是给哪一种武器的"。这一行补上那个信息。
    ///
    /// 做法（谁都不重写）：
    ///   原生配件 tooltip 是 `TooltipRefresherCollection.RefreshCraftingPartTooltip`
    ///   （静态 public，由 `InformationManager.ShowTooltip(typeof(WeaponDesignElement), …)` 触发），
    ///   它自己填好 名字 / 类型 / 难度 / 长度 / 重量 / 挥砍刺击 / 各加成 / 材料，
    ///   我们只在它跑完之后 **Postfix 追加一行**，原生逻辑一行都不动。
    ///
    /// 数据来源：「某个配件原本属于哪些模板」是运行期从原生模板的配件表（`template.Pieces`）反查出来的
    ///   ⇒ 见 `HybridForgeModPoolBuilder.BuildPartOriginIndex()`（读取式，不写死清单）。
    ///   不属于任何原生模板的件（我们自己建的空件）查不到 ⇒ 这一行直接不显示。
    /// </summary>
    internal static class HybridForgeModPartOriginPatch
    {
        private const string HarmonyId = "HybridForgeMod.PartOrigin";

        /// <summary>这一行的标签。⚠️ 用 `{=!}` 前缀表示"不参与本地化、原样显示"</summary>
        private static readonly string OriginLabel = "原本用于：";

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
                System.Reflection.MethodInfo target = AccessTools.Method(
                    typeof(TooltipRefresherCollection), "RefreshCraftingPartTooltip");
                if (target == null)
                {
                    HybridForgeModDebug.Error("PartOrigin", "找不到 TooltipRefresherCollection.RefreshCraftingPartTooltip，配件说明那一行未生效");
                    return false;
                }

                Harmony harmony = new Harmony(HarmonyId);
                harmony.Patch(target,
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModPartOriginPatch), "RefreshCraftingPartTooltipPostfix")));
                _harmony = harmony;

                HybridForgeModDebug.Always("PartOrigin", "配件悬浮介绍补丁已挂载（追加「原本用于」一行）");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("PartOrigin", "挂载配件悬浮介绍补丁时抛异常，未生效：" + e);
                return false;
            }
        }

        /// <summary>卸载（精确 Unpatch 我们自己挂的那一个）</summary>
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
                HybridForgeModDebug.Always("PartOrigin", "配件悬浮介绍补丁已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("PartOrigin", "卸载配件悬浮介绍补丁时抛异常：" + e);
            }
        }

        /// <summary>
        /// Postfix：原生已经把整份 tooltip 填完了，我们只在末尾追一行。
        /// ⚠️ 这是**每次鼠标悬停都会跑**的路径 ⇒ 判空与查表都要在拼串之前；异常一律吞掉（放行原生结果）。
        /// </summary>
        private static void RefreshCraftingPartTooltipPostfix(PropertyBasedTooltipVM propertyBasedTooltipVM, object[] args)
        {
            try
            {
                if (propertyBasedTooltipVM == null || args == null || args.Length == 0)
                {
                    return;
                }

                WeaponDesignElement element = args[0] as WeaponDesignElement;
                if (element == null)
                {
                    return;
                }

                CraftingPiece piece = element.CraftingPiece;
                if (piece == null)
                {
                    return;
                }

                string origin = HybridForgeModPoolBuilder.GetPartOrigin(piece);
                if (string.IsNullOrEmpty(origin))
                {
                    return;   // 空件 / 不属于任何原生模板的件：不显示这一行
                }

                propertyBasedTooltipVM.AddProperty(OriginLabel, origin);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("PartOrigin", "追加「原本用于」那一行时出错（已放行原生 tooltip）：" + e.Message);
            }
        }
    }
}
