using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.Core;

namespace HybridForgeMod
{
    /// <summary>
    /// 读档审计量具：把**原生那本"锻造武器字典"**（`CraftingCampaignBehavior._craftedItemDictionary`）
    /// 里我们的武器到底是什么状态打出来。
    ///
    /// 为什么需要它（2026-10-06 维护者报「之前锻造的武器消失了、变成垃圾物品、没进入存档」）：
    ///   锻造武器是**运行时创建**的 `ItemObject`（id = `crafted_item_&lt;计数&gt;`），
    ///   读档时靠 `CraftingCampaignBehavior` 实现 `INonReadyObjectHandler` 来补救
    ///   （`OnBeforeNonReadyObjectsDeleted` → `InitializeCraftedItemData`）。
    ///   而那套流程对**找不到的对象**会用 `DefaultItems.Trash`（"垃圾"）兜底、随后从历史里清掉
    ///   —— 维护者看到的"变成垃圾物品"正是这个。
    ///   ⇒ 所以判据不是"背包里有没有"，而是**字典里那一条的 key 是不是 Trash**。
    ///
    /// ⚠️ 只读，不改任何东西；异常一律吞掉（审计失败绝不能影响读档）。
    /// </summary>
    internal static class HybridForgeModCraftedAudit
    {
        private static FieldInfo _craftedItemDictionaryField;
        private static bool _fieldResolved;

        /// <summary>循环内的报错**只打一次**（否则每件武器刷一行）</summary>
        private static bool _loopErrorLogged;

        internal static void Report()
        {
            try
            {
                Campaign campaign = Campaign.Current;
                if (campaign == null)
                {
                    return;
                }

                // ⚠️ 读档**早期** behavior 表可能还没建好 —— 此时 `GetCampaignBehavior<T>()` 会抛 NRE
                //    （实测首帧：`CampaignBehaviorManager.GetBehavior[T]()`）。
                //    ⭐ 那是**正常时序**、不是失败 ⇒ 单独兜住并打 `Info`（受日志开关控制），
                //    不要再每次读档刷两条 Warn 把日志噪音当线索（2026-10-06 修）。
                CraftingCampaignBehavior behavior = null;
                try
                {
                    behavior = campaign.GetCampaignBehavior<CraftingCampaignBehavior>();
                }
                catch
                {
                    HybridForgeModDebug.Info("锻造审计", "此刻 behavior 表尚未就绪，本次跳过（属正常时序，下次进档会再审计）");
                    return;
                }
                if (behavior == null)
                {
                    HybridForgeModDebug.Warn("锻造审计", "拿不到 CraftingCampaignBehavior，本次不审计");
                    return;
                }

                if (!_fieldResolved)
                {
                    _fieldResolved = true;
                    _craftedItemDictionaryField = typeof(CraftingCampaignBehavior).GetField(
                        "_craftedItemDictionary", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (_craftedItemDictionaryField == null)
                    {
                        HybridForgeModDebug.Error("锻造审计",
                            "反射不到 CraftingCampaignBehavior._craftedItemDictionary（游戏版本可能改过字段名）⇒ 审计不可用");
                    }
                }
                if (_craftedItemDictionaryField == null)
                {
                    return;
                }

                // Dictionary<ItemObject, CraftedItemInitializationData> 实现了非泛型 IDictionary ⇒ 只遍历 key
                IDictionary dictionary = _craftedItemDictionaryField.GetValue(behavior) as IDictionary;
                if (dictionary == null)
                {
                    HybridForgeModDebug.Warn("锻造审计", "锻造武器字典为空或类型不符，本次不审计");
                    return;
                }

                int total = 0;
                int ours = 0;
                int trash = 0;
                List<string> samples = new List<string>();
                foreach (DictionaryEntry entry in dictionary)
                {
                    total++;
                    ItemObject item = entry.Key as ItemObject;
                    if (item == null)
                    {
                        continue;
                    }
                    // ⚠️ 下面两句都曾在本项目抛过 NRE（2026-10-06：每次读档 2 条「审计锻造武器字典时出错」
                    //    ⇒ 整个审计等于废的）⇒ 各自单独包一层，失败只打一次、且不影响其余条目的统计。
                    bool isTrash = false;
                    try
                    {
                        isTrash = (item == DefaultItems.Trash);
                    }
                    catch (Exception e)
                    {
                        if (!_loopErrorLogged)
                        {
                            _loopErrorLogged = true;
                            HybridForgeModDebug.Warn("锻造审计", "比较 DefaultItems.Trash 时出错（按非 Trash 继续）：" + e.Message);
                        }
                    }
                    if (isTrash)
                    {
                        trash++;
                        continue;
                    }

                    WeaponDesign design = null;
                    try
                    {
                        design = item.WeaponDesign;
                    }
                    catch (Exception e)
                    {
                        if (!_loopErrorLogged)
                        {
                            _loopErrorLogged = true;
                            HybridForgeModDebug.Warn("锻造审计", "取 item.WeaponDesign 时出错（跳过该条目）：" + e.Message);
                        }
                        continue;
                    }
                    if (design == null || design.Template == null)
                    {
                        continue;
                    }
                    if (HybridForgeModPoolBuilder.IsOurTemplateId(design.Template.StringId))
                    {
                        ours++;
                        if (samples.Count < 8)
                        {
                            samples.Add(item.StringId);
                        }
                    }
                }

                StringBuilder sb = new StringBuilder();
                sb.Append("锻造字典 共 ").Append(total).Append(" 条")
                  .Append(" / 混锻武器 ").Append(ours).Append(" 条")
                  .Append(" / 已变成 Trash ").Append(trash).Append(" 条");
                if (samples.Count > 0)
                {
                    sb.Append("；混锻 id 示例：").Append(string.Join("、", samples.ToArray()));
                }

                // ⭐ 读档这一刻"我们模板"的就绪状态 —— 重建失败多半出在这里（与 §二点七 同源）：
                //    `Crafting.cs:575` 会判"用到的件在不在 template.Pieces 里"，不在就返回 null。
                string[] ourIds = new string[] { HybridForgeModPoolBuilder.TemplateId, HybridForgeModRangedState.TemplateId };
                for (int t = 0; t < ourIds.Length; t++)
                {
                    CraftingTemplate ourTemplate = FindTemplateById(ourIds[t]);
                    if (ourTemplate == null)
                    {
                        sb.Append("；⚠️ 此刻**找不到模板** ").Append(ourIds[t]);
                    }
                    else
                    {
                        sb.Append("；模板 ").Append(ourIds[t]).Append(" 就绪度：Pieces=")
                          .Append(ourTemplate.Pieces == null ? -1 : ourTemplate.Pieces.Count)
                          .Append(" 个 / 描述符=")
                          .Append(ourTemplate.WeaponDescriptions == null ? -1 : ourTemplate.WeaponDescriptions.Length)
                          .Append(" 个");
                    }
                }
                HybridForgeModDebug.Always("锻造审计", sb.ToString());

                if (trash > 0)
                {
                    HybridForgeModDebug.Error("锻造审计",
                        "有 " + trash + " 件锻造武器在读档时找不到对象、被换成了 Trash（垃圾）—— 见上方统计");
                }
            }
            catch (Exception e)
            {
                // ⭐ **定位量具**（2026-10-06 加）：原来只打 `e.Message`（"Object reference not set…"），
                //    完全看不出是哪一行抛的 ⇒ 每次都只能干瞪眼。现在多打**异常栈的首帧**，
                //    下次读档一次就能定位到具体行号。
                string where = "<无栈信息>";
                try
                {
                    string stack = e.StackTrace;
                    if (!string.IsNullOrEmpty(stack))
                    {
                        int cut = stack.IndexOf('\n');
                        where = (cut > 0) ? stack.Substring(0, cut).Trim() : stack.Trim();
                    }
                }
                catch
                {
                }
                HybridForgeModDebug.Warn("锻造审计", "审计锻造武器字典时出错（已忽略）｜" + e.GetType().Name
                    + "：" + e.Message + "｜首帧：" + where);
            }
        }

        /// <summary>按 id 找我们的模板（读表，不碰 GetObject —— 避免制造"僵尸预设对象"）</summary>
        private static CraftingTemplate FindTemplateById(string id)
        {
            TaleWorlds.Library.MBReadOnlyList<CraftingTemplate> all = CraftingTemplate.All;
            if (all == null)
            {
                return null;
            }
            for (int i = 0; i < all.Count; i++)
            {
                CraftingTemplate template = all[i];
                if (template != null && template.StringId == id)
                {
                    return template;
                }
            }
            return null;
        }
    }
}
