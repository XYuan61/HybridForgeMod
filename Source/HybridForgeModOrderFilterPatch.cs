using System;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace HybridForgeMod
{
    /// <summary>
    /// 把我们的锻造模板挡在城镇订单之外。
    ///
    /// 为什么要挡：
    ///   原生两个抽取点都会命中新模板 ——
    ///     CraftingCampaignBehavior.CreateTownOrder（城镇订单，方法内部 CraftingTemplate.All.GetRandomElement()，约 :951）
    ///     CraftingCampaignBehavior.CreateCustomOrderForHero（自定义订单，craftingTemplate == null 分支，约 :993）
    ///   而订单会校验 WeaponClass 与统计用法，我们的"混锻"产出未必对得上，
    ///   极端情况下还会走到 CraftingOrder.GetStatDataForItem 那条有 NRE / 越界的脆弱路径。
    ///
    /// 怎么挡（两处，都不重写原生生成逻辑）：
    ///   ① CreateTownOrder  —— Postfix：看刚写进该槽的订单，若是我们的模板 ⇒ 清空该槽 + 让原生**再抽一次**。
    ///      用 ThreadStatic 深度计数限 5 次，防极端情况下死循环；超限就留空并打 Warn（绝不静默）。
    ///   ② CreateCustomOrderForHero —— Prefix：原生在 craftingTemplate == null 时会随机抽，
    ///      我们在放行前把参数预选成"一个非我们的模板"，保留随机性、只是把我们的排除掉。
    ///      ⚠️ 调用方**显式**指定的模板一律不拦（那是有意为之）。
    ///
    /// 需要的成员全部是公开的（无需反射）：
    ///   CraftingCampaignBehavior.CraftingOrders → IReadOnlyDictionary&lt;Town, CraftingOrderSlots&gt;（public 属性）
    ///   CraftingOrderSlots.Slots                → CraftingOrder[6]（public 字段，槽位允许为 null）
    ///   CraftingOrder.PreCraftedWeaponDesignItem.WeaponDesign.Template.StringId
    /// </summary>
    internal static class HybridForgeModOrderFilterPatch
    {
        private const string HarmonyId = "HybridForgeMod.OrderFilter";
        private const string OurTemplateIdPrefix = "hybridforge_";

        /// <summary>同一个订单槽最多重抽几次，超过就留空</summary>
        private const int MaxRerollDepth = 5;

        [ThreadStatic]
        private static int _rerollDepth;

        private static Harmony _harmony;

        /// <summary>补丁是否已挂上（挂载失败必须能被调用方看见）</summary>
        internal static bool IsApplied
        {
            get { return _harmony != null; }
        }

        /// <summary>挂载（只挂一次；逐个方法手动挂，不用 PatchAll）</summary>
        internal static bool Apply()
        {
            if (_harmony != null)
            {
                return true;
            }

            try
            {
                Harmony harmony = new Harmony(HarmonyId);

                // ① 城镇订单：Postfix 拦
                MethodInfo townOrderTarget = AccessTools.Method(typeof(CraftingCampaignBehavior), "CreateTownOrder");
                if (townOrderTarget == null)
                {
                    HybridForgeModDebug.Error("OrderFilter", "找不到 CraftingCampaignBehavior.CreateTownOrder，订单过滤未生效");
                    return false;
                }
                harmony.Patch(townOrderTarget,
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModOrderFilterPatch), "CreateTownOrderPostfix")));

                // ② 自定义订单：Prefix 预选
                MethodInfo customOrderTarget = AccessTools.Method(typeof(CraftingCampaignBehavior), "CreateCustomOrderForHero");
                if (customOrderTarget == null)
                {
                    HybridForgeModDebug.Warn("OrderFilter", "找不到 CraftingCampaignBehavior.CreateCustomOrderForHero，这一处未拦（城镇订单仍然拦住了）");
                }
                else
                {
                    harmony.Patch(customOrderTarget,
                        prefix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModOrderFilterPatch), "CreateCustomOrderForHeroPrefix")));
                }

                _harmony = harmony;
                HybridForgeModDebug.Always("OrderFilter", "订单过滤补丁已挂载：CreateTownOrder(Postfix)"
                    + (customOrderTarget != null ? " + CreateCustomOrderForHero(Prefix)" : ""));
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("OrderFilter", "挂载订单过滤补丁时抛异常，未生效：" + e);
                return false;
            }
        }

        /// <summary>卸载（精确 Unpatch 我们自己挂的那两个）</summary>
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
                HybridForgeModDebug.Always("OrderFilter", "订单过滤补丁已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("OrderFilter", "卸载订单过滤补丁时抛异常：" + e);
            }
        }

        internal static bool IsOurTemplateId(string templateId)
        {
            return !string.IsNullOrEmpty(templateId)
                && templateId.StartsWith(OurTemplateIdPrefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// Postfix：原生已经把订单写进 Slots[orderSlot] 了，我们来检查它是不是我们的模板。
        /// ⚠️ 异常一律吞掉并打日志（放行原生结果），绝不让补丁把原生流程弄崩。
        /// </summary>
        private static void CreateTownOrderPostfix(CraftingCampaignBehavior __instance, Hero orderOwner, int orderSlot
#if VERSION_1_5
            , Town town   // 1.5 起原生签名变成 CreateTownOrder(Town, Hero, int)
#endif
            )
        {
            try
            {
                if (__instance == null || orderOwner == null)
                {
                    return;
                }

                if (_rerollDepth >= MaxRerollDepth)
                {
                    HybridForgeModDebug.Warn("OrderFilter", "同一订单槽重抽已达上限 " + MaxRerollDepth
                        + " 次，该槽留空（原因为反复抽中混锻模板）");
                    return;
                }

                Settlement settlement = orderOwner.CurrentSettlement;
                if (settlement == null || settlement.Town == null)
                {
                    return;
                }

                var orders = __instance.CraftingOrders;
                if (orders == null)
                {
                    return;
                }

                CraftingCampaignBehavior.CraftingOrderSlots slots;
                if (!orders.TryGetValue(settlement.Town, out slots) || slots == null || slots.Slots == null)
                {
                    return;
                }

                if (orderSlot < 0 || orderSlot >= slots.Slots.Length)
                {
                    return;
                }

                var order = slots.Slots[orderSlot];
                if (order == null)
                {
                    return;
                }

                string templateId = GetOrderTemplateId(order);
                if (!IsOurTemplateId(templateId))
                {
                    return;
                }

                HybridForgeModDebug.Info("OrderFilter", "城镇订单抽中了混锻模板（第 " + (_rerollDepth + 1) + " 次），清掉该槽并让原生重抽");
                slots.Slots[orderSlot] = null;

                _rerollDepth++;
                try
                {
#if VERSION_1_5
                    __instance.CreateTownOrder(town, orderOwner, orderSlot);
#else
                    __instance.CreateTownOrder(orderOwner, orderSlot);
#endif
                }
                finally
                {
                    _rerollDepth--;
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("OrderFilter", "CreateTownOrder Postfix 抛异常（已放行原生结果）：" + e);
            }
        }

        /// <summary>
        /// Prefix：原生在 craftingTemplate == null 时会从全部模板里随机抽。
        /// 我们在放行前把它预选成一个"非我们的模板"，保住随机性、只是把混锻排除掉。
        /// ⚠️ 显式传了模板的调用一律不碰。
        /// </summary>
        private static void CreateCustomOrderForHeroPrefix(ref CraftingTemplate craftingTemplate)
        {
            try
            {
                if (craftingTemplate != null)
                {
                    return;   // 调用方有意指定，不拦
                }

                var all = CraftingTemplate.All;
                if (all == null || all.Count == 0)
                {
                    return;
                }

                int candidates = 0;
                for (int i = 0; i < all.Count; i++)
                {
                    CraftingTemplate candidate = all[i];
                    if (candidate != null && !IsOurTemplateId(candidate.StringId))
                    {
                        candidates++;
                    }
                }

                if (candidates == 0)
                {
                    HybridForgeModDebug.Warn("OrderFilter", "除混锻外没有任何可用的锻造模板，这一处无法预选（放行让原生自己抽）");
                    return;
                }

                int pick = MBRandom.RandomInt(candidates);
                for (int i = 0; i < all.Count; i++)
                {
                    CraftingTemplate candidate = all[i];
                    if (candidate == null || IsOurTemplateId(candidate.StringId))
                    {
                        continue;
                    }
                    if (pick == 0)
                    {
                        craftingTemplate = candidate;
                        HybridForgeModDebug.Info("OrderFilter", "自定义订单未指定模板，已预选 " + candidate.StringId + "（排除混锻）");
                        return;
                    }
                    pick--;
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("OrderFilter", "CreateCustomOrderForHero Prefix 抛异常（已放行）：" + e);
            }
        }

        /// <summary>
        /// 从订单反查模板 id。走 PreCraftedWeaponDesignItem.WeaponDesign.Template 这条公开链路，
        /// 每一步都判空（拿不到就返回 null，调用方视为"不是我们的"）。
        /// </summary>
        private static string GetOrderTemplateId(object order)
        {
            try
            {
                if (order == null)
                {
                    return null;
                }

                var itemProperty = order.GetType().GetProperty("PreCraftedWeaponDesignItem");
                if (itemProperty == null)
                {
                    return null;
                }

                var item = itemProperty.GetValue(order, null) as ItemObject;
                if (item == null || item.WeaponDesign == null || item.WeaponDesign.Template == null)
                {
                    return null;
                }

                return item.WeaponDesign.Template.StringId;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("OrderFilter", "反查订单模板 id 失败（当作非混锻处理）：" + e.Message);
                return null;
            }
        }
    }
}
