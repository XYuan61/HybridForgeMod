using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace HybridForgeMod
{
    /// <summary>
    /// 远程混锻（v1.2.0）：玩家在「远程混锻配置」面板里的选择真源 + 模板应用。
    ///
    /// 【状态】
    ///   · Kind      —— 弓（WeaponClass.Arrow → 箭矢）/ 弩（WeaponClass.Bolt → 弩矢），默认弓
    ///   · AmmoCount —— 一摞几支（30~50），默认 40
    ///   面板只改这两个字段；生成期补丁（HybridForgeModRangedPatch）与存档（hybridforge_maxdata_map）
    ///   读的都是这里。
    ///
    /// 【模板应用】
    ///   远程模板 hybridforge_ranged 在 XML 里挂着两个描述符：hybridforge_ranged_Arrow / _Bolt。
    ///   「选中的那个」AvailablePieces 填满远程配件池、「另一个」清空 —— 于是
    ///   Crafting.GenerateCraftedItem 的「num = 4 − 无效槽 − 命中件数」只会命中选中的那一条。
    ///   （与近战 612 行矩阵同一套原理；远程只有 2 条，单独走这条轻量路径，不碰近战矩阵。）
    ///
    /// ⚠️ 远程描述符 id 用 hybridforge_ranged_ 前缀（不是 hybridforge_gen_）：
    ///   这样 HybridForgeModItemUsagePatch（只看 hybridforge_gen_）不会把近战那套动作集/额外 flags
    ///   套到弹药上。存档记录（UsageStorePatch）另认这两个 id。
    /// </summary>
    internal static class HybridForgeModRangedState
    {
        internal const string TemplateId = "hybridforge_ranged";
        internal const string ArrowDescriptionId = "hybridforge_ranged_Arrow";
        internal const string BoltDescriptionId = "hybridforge_ranged_Bolt";

        /// <summary>远程混锻专用「头」件 id（只进远程模板配件池；见 Packaging\ModuleData\crafting_pieces.xml）</summary>
        internal const string FirePotPieceId = "hybridforge_fire_pot_head";
        internal const string GrapeshotPieceId = "hybridforge_grapeshot_head";

        internal const int MinAmmoCount = 30;
        internal const int MaxAmmoCount = 50;
        internal const int DefaultAmmoCount = 40;

        /// <summary>面板上的弹药数档位（30~50，每 5 一档）</summary>
        internal static readonly int[] AmmoCountChoices = new int[] { 30, 35, 40, 45, 50 };

        private static WeaponClass _kind = WeaponClass.Arrow;
        private static int _ammoCount = DefaultAmmoCount;

        internal static WeaponClass Kind { get { return _kind; } }

        internal static int AmmoCount { get { return _ammoCount; } }

        internal static bool IsArrow { get { return _kind != WeaponClass.Bolt; } }

        internal static string KindDisplayName
        {
            get { return IsArrow ? "弓（箭矢）" : "弩（弩矢）"; }
        }

        internal static string DescriptionIdForCurrent
        {
            get { return IsArrow ? ArrowDescriptionId : BoltDescriptionId; }
        }

        /// <summary>是不是远程混锻模板 id（严格等值）</summary>
        internal static bool IsRangedTemplateId(string templateId)
        {
            return templateId == TemplateId;
        }

        /// <summary>是不是远程混锻的两个描述符之一</summary>
        internal static bool IsRangedDescriptionId(string descriptionId)
        {
            return descriptionId == ArrowDescriptionId || descriptionId == BoltDescriptionId;
        }

        /// <summary>面板选「弓 / 弩」：改状态并立刻把模板的可用件清单切过去</summary>
        internal static void SelectKind(WeaponClass kind)
        {
            WeaponClass next = (kind == WeaponClass.Bolt) ? WeaponClass.Bolt : WeaponClass.Arrow;
            bool changed = _kind != next;
            _kind = next;
            if (changed)
            {
                HybridForgeModDebug.Always("远程混锻", "弹药类型 → " + KindDisplayName + "（" + _kind + "）");
            }
            ApplyToTemplate();
        }

        /// <summary>面板选弹药数（钳到 30~50）</summary>
        internal static void SetAmmoCount(int count)
        {
            int next = count;
            if (next < MinAmmoCount) next = MinAmmoCount;
            if (next > MaxAmmoCount) next = MaxAmmoCount;
            if (_ammoCount != next)
            {
                _ammoCount = next;
                HybridForgeModDebug.Always("远程混锻", "弹药数 → " + _ammoCount + " 支");
            }
        }

        /// <summary>按当前状态把两个远程描述符的可用件清单切好（幂等）</summary>
        internal static bool ApplyToTemplate()
        {
            try
            {
                CraftingTemplate template = FindTemplate();
                if (template == null)
                {
                    HybridForgeModDebug.Warn("远程混锻", "找不到模板 " + TemplateId + "，本次不应用远程选择");
                    return false;
                }
                if (HybridForgeModPoolBuilder.RangedPieceCount == 0)
                {
                    HybridForgeModDebug.Warn("远程混锻", "远程配件池还没建好，本次不应用远程选择");
                    return false;
                }
                WeaponDescription[] descriptions = template.WeaponDescriptions;
                if (descriptions == null || descriptions.Length == 0)
                {
                    HybridForgeModDebug.Warn("远程混锻", "模板没有描述符，本次不应用远程选择");
                    return false;
                }

                string chosen = DescriptionIdForCurrent;
                int filled = 0;
                int cleared = 0;
                for (int i = 0; i < descriptions.Length; i++)
                {
                    WeaponDescription d = descriptions[i];
                    if (d == null)
                    {
                        continue;
                    }
                    if (d.StringId == chosen)
                    {
                        HybridForgeModPoolBuilder.FillAvailablePieces(d);
                        filled++;
                    }
                    else if (IsRangedDescriptionId(d.StringId))
                    {
                        HybridForgeModPoolBuilder.ClearAvailablePieces(d);
                        cleared++;
                    }
                }
                if (filled == 0)
                {
                    HybridForgeModDebug.Error("远程混锻", "选中的描述符 " + chosen + " 不在模板数组里，远程混锻无法生成");
                    return false;
                }

                HybridForgeModDebug.Always("远程混锻", "已应用选择：类型=" + KindDisplayName + "（" + _kind + "）"
                    + "｜弹药数=" + _ammoCount + "｜描述符开 " + filled + " / 关 " + cleared
                    + "｜远程配件 " + HybridForgeModPoolBuilder.RangedPieceCount + " 件");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("远程混锻", "应用远程选择时出错（保持现状）：" + e.Message);
                return false;
            }
        }

        /// <summary>给存档还原用：远程模板当前挂着的两个描述符（读不到返回空表）</summary>
        internal static List<WeaponDescription> GetDescriptionsForRestore()
        {
            List<WeaponDescription> list = new List<WeaponDescription>();
            try
            {
                CraftingTemplate template = FindTemplate();
                if (template == null || template.WeaponDescriptions == null)
                {
                    return list;
                }
                for (int i = 0; i < template.WeaponDescriptions.Length; i++)
                {
                    WeaponDescription d = template.WeaponDescriptions[i];
                    if (d != null && IsRangedDescriptionId(d.StringId))
                    {
                        list.Add(d);
                    }
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("远程混锻", "取远程描述符表失败：" + e.Message);
            }
            return list;
        }

        private static CraftingTemplate FindTemplate()
        {
            MBReadOnlyList<CraftingTemplate> all = CraftingTemplate.All;
            if (all == null)
            {
                return null;
            }
            for (int i = 0; i < all.Count; i++)
            {
                CraftingTemplate candidate = all[i];
                if (candidate != null && candidate.StringId == TemplateId)
                {
                    return candidate;
                }
            }
            return null;
        }
    }
}
