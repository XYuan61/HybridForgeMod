using System;
using System.Text;
using HarmonyLib;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace HybridForgeMod
{
    /// <summary>
    /// 读档安全网：在任何"用我们的模板生成 / 重建武器"的时刻，**先确保配件池已填好**。
    ///
    /// 为什么必须挂在**这里**（2026-10-06 读档崩溃事故）：
    ///   实测时序 —— `OnGameStart` 在 12:09:38.161 触发，而我们的 `crafting_pieces.xml`
    ///   到 12:09:38.341 才开始加载 ⇒ 那一刻 `CraftingPiece.All` 里全是"已注册但未反序列化"的空壳
    ///   ⇒ 填池报"有效配件数为 0"退出；而 XML 加载完（12:09:40.721）之后，
    ///   **读档流程连续执行、中间没有 tick** ⇒ 我那套"按帧兜底重试"根本没机会跑
    ///   ⇒ 模板的 `Pieces` 一直停在 XML 里那一条占位。
    ///   紧接着存档里的混锻武器重建 ⇒ `Crafting.cs:575-579` 判"配件不在模板里" ⇒
    ///   `GenerateCraftedItem` 返回 **null** ⇒ 读档流程拿到 null ⇒ 崩。
    ///
    /// 挂点选择（工作区规范：挂点不许照方法名挑，要看"谁调用它、什么条件"）：
    ///   `Crafting.GenerateCraftedItem(ItemObject, WeaponDesign, ItemModifierGroup)` 是 **static public**，
    ///   而且它**正是"需要配件池"的那一步** —— 走到这里说明 XML 必然已加载完。
    ///   ⇒ 在它的 Prefix 里补一次填池，时机天然正确，且对原生模板零影响（我们只关心自己的模板）。
    ///
    /// ⚠️ 本补丁**只是安全网**，不是替代品：正常路径仍然是
    ///   OnBeforeInitialModuleScreenSetAsRoot → OnGameStart → OnApplicationTick 那三层触发。
    /// </summary>
    internal static class HybridForgeModLazyPoolPatch
    {
        private const string HarmonyId = "HybridForgeMod.LazyPool";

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
                // ⚠️⚠️ 关键（2026-10-06 实测）：`GenerateCraftedItem` **不在 Crafting 上**，
                //    它在**私有嵌套类** `Crafting.CraftedItemGenerationHelper` 里
                //    ⇒ `AccessTools.Method(typeof(Crafting), "GenerateCraftedItem")` 返回 null，
                //      安全网从未生效（日志里那行 `找不到 Crafting.GenerateCraftedItem` 就是它）
                //    ⇒ 正确做法是先拿到嵌套类型：AccessTools.Inner，拿不到再遍历全部嵌套类型兜底。
                Type helperType = AccessTools.Inner(typeof(Crafting), "CraftedItemGenerationHelper");
                if (helperType == null)
                {
                    Type[] nestedTypes = typeof(Crafting).GetNestedTypes(
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    for (int i = 0; i < nestedTypes.Length; i++)
                    {
                        if (AccessTools.Method(nestedTypes[i], "GenerateCraftedItem") != null)
                        {
                            helperType = nestedTypes[i];
                            break;
                        }
                    }
                }

                if (helperType == null)
                {
                    HybridForgeModDebug.Error("LazyPool",
                        "找不到 CraftedItemGenerationHelper 这个嵌套类型，读档安全网未生效");
                    return false;
                }

                System.Reflection.MethodInfo target = AccessTools.Method(helperType, "GenerateCraftedItem");
                if (target == null)
                {
                    HybridForgeModDebug.Error("LazyPool",
                        "在 " + helperType.FullName + " 上找不到 GenerateCraftedItem，读档安全网未生效");
                    return false;
                }

                Harmony harmony = new Harmony(HarmonyId);
                harmony.Patch(target,
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModLazyPoolPatch), "GenerateCraftedItemPrefix")),
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModLazyPoolPatch), "GenerateCraftedItemPostfix")));
                _harmony = harmony;

                HybridForgeModDebug.Always("LazyPool", "读档安全网已挂载（生成武器前确保配件池就绪）");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("LazyPool", "挂载读档安全网时抛异常，未生效：" + e);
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
                HybridForgeModDebug.Always("LazyPool", "读档安全网已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("LazyPool", "卸载读档安全网时抛异常：" + e);
            }
        }

        /// <summary>
        /// Prefix：只对我们自己的模板生效。
        /// ⚠️ 判据用 `StringId` 比较（不是引用），因为读档后模板对象可能是重新反序列化出来的。
        /// ⚠️ 池已经好了就立刻返回（这是**每次生成武器都会走**的路径，必须极轻）。
        /// ⚠️ 异常一律吞掉并放行原生 —— 填池失败顶多是武器没数据，绝不能让生成流程崩。
        /// </summary>
        private static void GenerateCraftedItemPrefix(WeaponDesign weaponDesign)
        {
            try
            {
                if (weaponDesign == null || weaponDesign.Template == null)
                {
                    return;
                }
                if (!HybridForgeModPoolBuilder.IsOurTemplateId(weaponDesign.Template.StringId))
                {
                    return;   // 不是我们的模板（近战混锻 / 远程混锻），一律不管
                }

                HybridForgeModPoolBuilder.EnsureBuilt();
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("LazyPool", "安全网里填池出错（已放行原生）：" + e.Message);
            }
        }

        // ---------- 量具：生成出来的武器到底带了什么 ----------

        private static int _usageProbeCount;

        /// <summary>
        /// 【B11】按成品类型套用**原生同名模板**的 `item_holsters`。
        ///
        /// 【为什么必须运行期改】模板级 `item_holsters` 只有一个（`hybridforge_any`），
        ///   而混锻造出来有 3 个类型（单手 / 双手 / 长杆）；引擎在生成时 `ItemObject.ItemHolsters = Template.ItemHolsters.Clone()`
        ///   （`ItemObject.cs:363`）⇒ 不干预就全部继承"单手剑"那一套。
        /// 【为什么改的是 ItemObject 而不是模板】模板是共享的（同一进程里所有混锻武器），
        ///   逐把武器不同挂法只能在 `ItemObject` 上写。
        /// 【取值来源】模式 → 4 槽 holster 名，逐字抄 `Native\ModuleData\crafting_templates.xml`（见 `UsageMatrix.HolsterModeSlots`）。
        /// ⚠️ setter 是 private（`ItemObject.ItemHolsters { get; private set; }`）⇒ 必须走 `GetSetMethod(true)` 反射 Invoke。
        /// ⚠️ 只改 holster **槽位**，不动 `HolsterPositionShift`（那个含配件贡献，乱覆盖会丢刀身偏移）。
        /// </summary>
        private static void ApplyHolster(ItemObject item)
        {
            try
            {
                if (item == null)
                {
                    return;
                }

                // ① 先看这把武器**自己存的**位置（读档重建走这条）
                int mode = HybridForgeModUsageStorePatch.GetHolsterModeFor(item.StringId, -1);
                if (mode < 0)
                {
                    // ② 新造 ⇒ 用面板当前选择，并记进 map（跟着这把武器走）
                    mode = HybridForgeModUsageMatrix.HolsterMode;
                    HybridForgeModUsageStorePatch.RecordHolsterMode(item.StringId, mode);
                }

                string[] holsters = HybridForgeModUsageMatrix.HolsterSlotsFor(mode);
                if (holsters == null)
                {
                    return;   // ③ 不指定 ⇒ **一个字节都不动**（保持模板默认，不按类型猜）
                }

                System.Reflection.PropertyInfo prop = typeof(ItemObject).GetProperty("ItemHolsters",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                System.Reflection.MethodInfo setter = prop == null ? null : prop.GetSetMethod(true);
                if (setter == null)
                {
                    if (!_holsterSetterWarned)
                    {
                        _holsterSetterWarned = true;
                        HybridForgeModDebug.Warn("挂载", "ItemObject.ItemHolsters 的 setter 反射不到 ⇒ 挂载位置未生效（保持模板默认）");
                    }
                    return;
                }

                setter.Invoke(item, new object[] { holsters });
                HybridForgeModDebug.Info("挂载", "挂载位置：" + item.StringId
                    + "｜" + HybridForgeModUsageMatrix.HolsterModeName(mode)
                    + "｜→ " + string.Join(":", holsters));
            }
            catch (Exception ex)
            {
                if (!_holsterApplyWarned)
                {
                    _holsterApplyWarned = true;
                    HybridForgeModDebug.Warn("挂载", "套挂载位置失败（这把仍用模板默认）：" + ex.Message);
                }
            }
        }

        /// <summary>挂载位修正的告警只打一次（每把武器都打会刷屏）</summary>
        private static bool _holsterSetterWarned;
        private static bool _holsterApplyWarned;
        /// <summary>
        /// Postfix：把生成出来的**我们自己的**武器打全 —— 四槽各用了哪一件、BodyName 是什么、
        /// 每个用法带了几个 / 什么 class。
        ///
        /// ⭐⭐ **2026-10-06 维护者明确要求：取消打印上限，要完整数据**（本轮为了复现"进战斗即崩"）：
        ///    原来的三条限制**全部去掉**（前 40 条 ⇒ 改 200 条 ⇒ 现在**不限**）。
        ///    改为：**每一把我方模板的武器都完整记录一行**，只加一个 `#N` 序号（便于对账"一共生成了多少把"）。
        ///    ⇒ `_usageProbeCount` **只做序号，不再做门控**；这里的"静音"交给
        ///      MCM「调试日志总开关」（默认开）。
        ///    ⚠️ 为什么可以放心不限：前缀过滤了模板（原生武器一条不打），
        ///       所以条数 = 玩家真造出来的混锻武器数 + 读档重建数，量级可控。
        ///
        /// ⭐ BodyName 是**崩溃判据**（2026-10-06 混锻武器进战斗即崩那个事故）：
        ///    `ItemObject.InitCraftedItemObject` 里 `itemObject.BodyName = bladeData?.BodyName`，
        ///    `?.` 只挡 null 不挡空串 ⇒ 空刀身若把 body_name 写成 "" 就会一路进引擎去查物理体，
        ///    而物理体表里没有 "" 这个键 ⇒ 野指针 ⇒ Access violation。
        ///    ⇒ 这里一旦看到 BodyName 为空就**必须报错级**，不能只在诊断里出现。
        /// </summary>
        private static void GenerateCraftedItemPostfix(ItemObject __result)
        {
            try
            {
                if (__result == null)
                {
                    return;
                }

                // ⚠️ 只看我们自己的模板：原生武器**一条都不打**（这正是原来量具"失明"的修法）
                WeaponDesign design = __result.WeaponDesign;
                if (design == null || design.Template == null
                    || !HybridForgeModPoolBuilder.IsOurTemplateId(design.Template.StringId))
                {
                    return;
                }
                _usageProbeCount++;

                // 【B45】顺序还原：读档重建时引擎按**模板数组顺序**生成组件（= 当前面板选择），
                //   不是这把武器存档里的顺序 ⇒ 这里按记录重排。必须在 GenerateItem 的 Postfix
                //   （ThrownType 判类型）之前完成 —— GenerateCraftedItem 是它的内层 ✓。
                //   只在读档还原期间有记录，新锻造 / 预览调到这里是空操作。
                HybridForgeModUsageStorePatch.ApplyRestoreOrder(__result);

                // 【B13】挂载位置：**玩家自己选，与武器类型完全解耦**（维护者 2026-10-28 定案）。
                //   ⚠️ 2026-10-28 曾按 `WeaponClass` 自动查表（B11），**已废弃** —— 维护者要的是纯自定义位置。
                // ⚠️ 挂载位置是近战混锻面板的选择；远程混锻的箭袋 / 弩袋槽由 HybridForgeModRangedPatch 按箭/弩写
                if (design.Template.StringId == HybridForgeModPoolBuilder.TemplateId)
                {
                    ApplyHolster(__result);
                }
                StringBuilder sb = new StringBuilder();
                sb.Append("武器 #").Append(_usageProbeCount).Append(' ').Append(__result.StringId)
                    .Append(" / Type=").Append(__result.Type)
                    .Append(" / BodyName=\"").Append(__result.BodyName).Append('"');

                // ---- 四槽明细：这是判断"是不是空刀身"的唯一直接证据 ----
                WeaponDesignElement[] used = design.UsedPieces;
                if (used != null)
                {
                    string[] slotNames = new string[] { "刀身", "护手", "手柄", "配重" };
                    for (int i = 0; i < used.Length && i < 4; i++)
                    {
                        WeaponDesignElement el = used[i];
                        sb.Append("\n    ").Append(slotNames[i]).Append(": ");
                        if (el == null)
                        {
                            sb.Append("<null>");
                            continue;
                        }
                        CraftingPiece piece = el.CraftingPiece;
                        sb.Append(piece == null ? "<null件>" : piece.StringId);
                        if (piece != null)
                        {
                            sb.Append("（有效=").Append(el.IsValid)
                              .Append(" 空件=").Append(piece.IsEmptyPiece).Append('）');
                        }
                    }
                }

                MBReadOnlyList<WeaponComponentData> weapons = __result.Weapons;
                sb.Append("\n    用法 ").Append(weapons == null ? 0 : weapons.Count).Append(" 个");
                if (weapons != null)
                {
                    for (int i = 0; i < weapons.Count; i++)
                    {
                        WeaponComponentData w = weapons[i];
                        sb.Append("\n      [").Append(i).Append("] class=").Append(w.WeaponClass)
                            .Append(" / desc=").Append(w.WeaponDescriptionId)
                            .Append(" / 动作集=").Append(w.ItemUsage)
                            .Append(" / 近战=").Append(w.IsMeleeWeapon)
                            .Append(" 远程=").Append(w.IsRangedWeapon)
                            .Append(" 消耗=").Append(w.IsConsumable)
                            .Append(" / 弹数=").Append(w.MaxDataValue)
                            .Append(" / 挥砍=").Append(w.SwingDamage)
                            .Append('(').Append(w.SwingDamageType).Append(')')
                            .Append(" 刺击=").Append(w.ThrustDamage)
                            .Append('(').Append(w.ThrustDamageType).Append(')')
                            .Append(" / 技能=").Append(w.RelevantSkill == null ? "null" : w.RelevantSkill.StringId)
                            .Append(" / flags=").Append(w.WeaponFlags);
                    }
                }
                HybridForgeModDebug.Info("用量具", sb.ToString());

                // ⭐ 崩溃判据：BodyName 为空 ⇒ 引擎查物理体必失败 ⇒ 报错级（不是诊断级）
                if (string.IsNullOrEmpty(__result.BodyName))
                {
                    HybridForgeModDebug.Error("用量具",
                        "武器 " + __result.StringId + " 的 BodyName 为空！刀身件 = "
                        + (used != null && used.Length > 0 && used[0] != null && used[0].CraftingPiece != null
                            ? used[0].CraftingPiece.StringId : "<读不到>")
                        + " ⇒ 引擎无法解析物理体，进战斗渲染这把武器时会崩。"
                        + "请检查该刀身件的 <BladeData body_name=\"...\"> 是否为合法物理体名。");
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("用量具", "读取武器用法时出错（已忽略）：" + e.Message);
            }
        }
    }
}