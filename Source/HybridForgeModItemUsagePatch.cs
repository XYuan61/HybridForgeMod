using System;
using HarmonyLib;
using TaleWorlds.Core;

namespace HybridForgeMod
{
    /// <summary>
    /// 把「动作集」从件自己的排除项里抢回来 —— 修「装上混锻武器后**无法攻击、只能防御**」。
    ///
    /// 【问题链】（2026-10-06 定案，证据全部实测）
    ///   ① 原生 `Crafting.GetItemUsage()`（`Crafting.cs:427-451`）拿
    ///      `_weaponDescription.ItemUsageFeatures`（**完整** features），再把**每个**用到的件声明的
    ///      `ItemUsageFeaturesToExclude` 逐项 `list.Remove(text)`，最后拼成 `a_b_c`
    ///      作为 `WeaponComponentData.ItemUsage`（= 动作集名）。
    ///      ⚠️ 那个排除项**不是硬编码**，而是**件自己的 XML 属性** `excluded_item_usage_features`
    ///         —— 实例：`spear_blade_25` 写的是 `"swing"`、`spear_blade_21` 写的是 `"shield:thrust"`。
    ///   ② 于是「枪头（只有刺击）＋ 单手剑用法」会拼出 `onehanded_block_shield_thrust`，
    ///      而**原生 22 个 WeaponDescription 的 features 里根本没有"无 swing 的单手/双手"组合**
    ///      ⇒ 实机表现 = **装备后无法攻击、只能防御**（防御走的是通用 block 路径）。
    ///   ③ 本项目的口径：**动作集只由「武器类型（用法的 features）」决定**，
    ///      **能不能真打出伤害由刀身的数据决定** —— `BladeData` 没写 `<Swing>` 时
    ///      `SwingDamageFactor` 留在默认值 **0**、`SwingDamageType` 是 `DamageTypes.Invalid`
    ///      （`BladeData` 构造器只设 `ThrustDamageType/SwingDamageType = Invalid`，**不给因子赋值**）。
    ///      ⇒ 两层各自独立：**动作给全（能挥、能刺、能挡），伤害照数据来**（没给的那个方向就是 0）。
    ///
    /// 【做法】挂 `WeaponComponentData.Init` 的 Prefix，**只对 id 以 `hybridforge_gen_` 开头的描述符**生效：
    ///   · 刀身**只有刺击** ⇒ 换成自建的**纯刺**组合（单手 `hybridforge_onehanded_polearm_block_shield_thrust`；
    ///     双手 `hybridforge_twohanded_pure_thrust`，带骑乘待机、无 requires_shield）⇒ 动作只有刺，**不再出现"没伤害却能挥砍"的空挥**；
    ///   · 其余（有挥砍 / 两者都有 / 都没有 / 投掷单元）⇒ 放行 `GetFullItemUsage(id)`（未被排除过的完整串）。
    ///   ⭐ 这套叫「**精准放行**」（维护者 2026-10-06 定）：既不让件的排除项砍掉动作，
    ///      也不给"没数据的方向"发动作。
    ///
    /// 【为什么挂这里，而不是 `GetItemUsage()` 本身】
    ///   `GetItemUsage` 的宿主是 `Crafting.CraftedItemGenerationHelper.CraftingStats` —— 一个 **private struct**，
    ///   按项目铁律「**值类型实例方法别挂补丁**」不能挂。而它上面一层就是 `WeaponComponentData.Init`：
    ///   第 1 参 = 描述符 id（天然判据）、第 3 参 = 那个算好的 `itemUsage`（我们的目标）。
    ///   ⭐ 全反编译源码树里 `Init` **只有 1 个调用点**（`Crafting.cs:219`，生成武器时）⇒ 影响面可控。
    ///   ⭐ `v1.3` 与 `v1.4` 的 `Crafting.cs` 行号完全一致（43 / 427 / 219）⇒ 5 个版本一份代码。
    ///
    /// ⚠️ **原生零影响**：前缀不匹配的 id 一律**原样放行**。
    /// ⚠️ 异常一律吞掉并放行 —— 动作集不对顶多是武器难用，绝不能让生成流程崩。
    /// </summary>
    internal static class HybridForgeModItemUsagePatch
    {
        private const string HarmonyId = "HybridForgeMod.ItemUsage";

        private static Harmony _harmony;

        // ============ 「精准放行」用的两套**原生存在**的纯刺组合 ============
        //
        // 【为什么单纯"放行完整 features"还不够】放行之后，「只有刺击的刀身」也会拿到四向攻击
        //   （单手剑的动作集里 左 / 右 / 上 都是挥砍）⇒ **挥得出、但挥砍伤害是 0**（空挥）。
        //   而"把 swing 从 features 里删掉"会拼出 `onehanded:block:shield:thrust` ——
        //   **原生 22 个 WeaponDescription 里没有这个组合**（单手/双手的 features 全都带 swing）
        //   ⇒ 那正是修之前"无法攻击"的老毛病。
        // 【所以】对「只有刺击」的近战用法，换成自建的**纯刺**组合（下面这两套：
        //   单手是原生 OneHandedPolearm 纯刺的副本；双手是「去掉 requires_shield」的副本）
        //   ⇒ 动作集合法（能出招）**且只有刺**（不再空挥）。
        //   ⚠️ 代价：`weapon_class` 由用法档案的分组决定（B15），features 却来自长杆
        //      ⇒ 两者**不同源**。维护者 2026-10-06 拍板接受：「动作和武器类型一致就好」。
        //
        // ⚠️ **只有挥砍**那一类**不换**：原生里含 `swing` 的近战 features **全都带 `thrust`**
        //    （根本没有"纯挥"的组合）⇒ 只能在"保持完整（多一个空刺）"与
        //    "借斧的 features（丢 block / shield）"之间二选一 ⇒ 我们选保持完整。
        // ⚠️ **投掷单元不参与**：投掷的 features 是 `throwing:knife` 这类，本来就不含 swing / thrust token。

        /// <summary>单手用法的纯刺组合（原生 OneHandedPolearm 在用：有 block、有 shield）</summary>
        /// <summary>自建用法集：单手纯刺（原生 id 的 hybridforge_ 副本）</summary>
        private const string PureThrustOneHanded = "hybridforge_onehanded_polearm_block_shield_thrust";

        /// <summary>双手用法的纯刺组合：自建套（无 requires_shield，骑乘待机姿势沿用 lance；骑马能刺）</summary>
        /// <summary>自建用法集：双手纯刺（原生单手长杆纯刺的 hybridforge_ 副本，去掉 requires_shield）</summary>
        private const string PureThrustTwoHanded = HybridForgeModProfileTable.TwoHandedPureThrust;

        /// <summary>投掷用法单元后缀（**不参与**精准替换）</summary>
        private const string ThrowingUnitSuffix = "_Throwing";

        /// <summary>双手用法单元后缀</summary>
        private const string TwoHandedUnitSuffix = "_TwoHanded";

        /// <summary>命中次数 —— 诊断用：确认补丁**真的在跑**（否则"没执行"与"执行了没用"在日志里同形）</summary>
        private static int _hitCount;

        /// <summary>临时诊断：已打印过多少条 Init 读数（封顶 40，防刷屏）</summary>
        private static int _usageProbeLogged;

        /// <summary>B8 额外 flags 的补写次数（与 `_hitCount` 分开计，免得两个判据混在一起）</summary>
        private static int _flagHitCount;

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
                System.Reflection.MethodInfo target = AccessTools.Method(typeof(WeaponComponentData), "Init");
                if (target == null)
                {
                    HybridForgeModDebug.Error("动作集",
                        "找不到 WeaponComponentData.Init ⇒「只有刺击的武器无法攻击」这条修复未生效");
                    return false;
                }

                Harmony harmony = new Harmony(HarmonyId);
                harmony.Patch(target,
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModItemUsagePatch), "InitPrefix")),
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(HybridForgeModItemUsagePatch), "InitPostfix")));
                _harmony = harmony;

                HybridForgeModDebug.Always("动作集",
                    "动作集补丁已挂载（Prefix = 精准放行；Postfix = 补 B8 的额外 flags；只对 hybridforge_gen_ 前缀生效）");
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("动作集", "挂载动作集放行补丁时抛异常，未生效：" + e);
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
                HybridForgeModDebug.Always("动作集", "动作集放行补丁已卸载");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("动作集", "卸载动作集放行补丁时抛异常：" + e);
            }
        }

        /// <summary>
        /// Prefix：决定这次生成的武器组件用哪个动作集。
        ///
        /// ⭐ **精准放行**（维护者 2026-10-06 定）：
        ///   · 刀身**只有刺击**（`thrustDamageType` 有效、`swingDamageType == Invalid`）
        ///     ⇒ 换成原生存在的**纯刺**组合（按用法手数二选一）⇒ 动作**只有刺**、不再空挥；
        ///   · 其余（有挥砍 / 两者都有 / 都没有 / 投掷单元）⇒ 放行**完整** features。
        ///
        /// ⚠️ 判据**直接取自 `Init` 的参数**：`Crafting.cs:219` 传进来的就是
        ///    `bladeData.ThrustDamageType` 与 `bladeData.SwingDamageType`
        ///    （`BladeData` 构造器把两者默认成 `DamageTypes.Invalid`，只有 XML 里写了
        ///     `<Thrust>` / `<Swing>` 才会被赋值 ⇒ **`Invalid` 就代表"这个方向没有数据"**）。
        /// ⚠️ 热路径纪律：先判前缀（字符串比较）、再查表、最后才拼串；不是我们的 id 一次都不多花。
        /// ⚠️ 参数名必须与原生签名一致（`weaponUsageName` / `itemUsage` / `thrustDamageType` / `swingDamageType`）—— Harmony 按名注入。
        /// </summary>
        private static void InitPrefix(string weaponUsageName, ref string itemUsage,
            DamageTypes thrustDamageType, DamageTypes swingDamageType)
        {
            try
            {
                if (weaponUsageName == null
                    || !weaponUsageName.StartsWith(HybridForgeModUsageMatrix.GeneratedIdPrefix, StringComparison.Ordinal))
                {
                    return;   // 不是我们的描述符 ⇒ 原样放行（原生零影响）
                }

                // ⚠️ 临时诊断（维护者报「切出来不像持长枪、点攻击无效」）：把引擎算出来的动作集名原样打出来。
                //   前缀过滤已经过了，所以这里只会是我们自己的描述符；只打前 40 条，不刷屏。
                if (_usageProbeLogged < 40)
                {
                    _usageProbeLogged++;
                    HybridForgeModDebug.Always("动作集", string.Format(
                        "[动作集] Init：id={0}｜itemUsage={1}｜刀身 刺={2} 挥={3}",
                        weaponUsageName, itemUsage ?? "(null)", thrustDamageType, swingDamageType));
                }

                string full = HybridForgeModUsageMatrix.GetFullItemUsage(weaponUsageName);
                if (string.IsNullOrEmpty(full))
                {
                    return;   // 查不到（这个描述符还没生成过）⇒ 什么都不做
                }

                // 动作集与武器实际伤害类型完全解耦：直接按玩家所选用法的完整动作集放行
                string targetId = full == "hybridforge_twohanded_block_thrust" ? PureThrustTwoHanded : full;
                string want = HybridForgeModProfileTable.ResolveLiveUsageId(targetId);
                string why = "用法与伤害类型解耦直通";

                if (want == itemUsage)
                {
                    return;   // 本来就一样 ⇒ 什么都不做
                }

                itemUsage = want;
                _hitCount++;
                HybridForgeModDebug.Info("动作集", "已放行动作集（第 " + _hitCount + " 次，" + why + "）："
                    + weaponUsageName + " → " + want
                    + "｜刀身 刺=" + thrustDamageType + " 挥=" + swingDamageType);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("动作集", "放行动作集时出错（已放行原生结果）：" + e.Message);
            }
        }

        /// <summary>
        /// 【B8】Postfix：把玩家在面板上**额外勾选**的 flags 并进这个武器组件。
        ///
        /// 【为什么放这里】`WeaponFlags` 是 `WeaponComponentData` 的**公开字段**（`WeaponComponentData.cs:19`），
        ///   而 `Init` 是它唯一的装配入口（全树只有 1 个调用点，`Crafting.cs:219`）⇒
        ///   在这里按实例 `|=` 最干净，**不用**给描述符 id 再加 flags 维度（否则 612 行还要翻倍）。
        ///
        /// 【口径】只补"宽握 / 骑马时双手闲置"这两类**纯手感**标志：
        ///   · `WideGrip` 会让 `WeaponComponentData.IsPolearm` 变 true（`WeaponComponentData.cs:95`）⇒ 影响技能与动作；
        ///   · 两个都是**加性**的（只或上，从不删）—— 档案自带的那份 flags 已经在描述符里，删不掉也不该删。
        /// ⚠️ 原生 / 旧描述符（无 `hybridforge_gen_` 前缀）一律不碰。
        /// ⚠️ 异常一律吞掉：flags 少一个只是手感不同，绝不能让生成流程崩。
        /// </summary>
        private static void InitPostfix(WeaponComponentData __instance, string weaponUsageName)
        {
            try
            {
                // 【B45】读档还原这一把期间**不加全局额外 flags**：
                //   这把武器按自己存档里的记录补（`UsageStorePatch.InitPostfix`），
                //   否则面板当前选择会污染旧武器的特性（重启游戏后面板是默认值 ⇒ 全丢）。
                if (HybridForgeModUsageStorePatch.IsRestoringWeapon)
                {
                    return;
                }
                if (__instance == null || weaponUsageName == null)
                {
                    return;
                }
                if (!weaponUsageName.StartsWith(HybridForgeModUsageMatrix.GeneratedIdPrefix, StringComparison.Ordinal))
                {
                    return;
                }

                TaleWorlds.Core.WeaponFlags add = HybridForgeModUsageMatrix.ExtraWeaponFlags;
                if ((ulong)add == 0UL)
                {
                    return;   // 玩家没勾任何额外项 ⇒ 一次都不多花
                }
                if ((__instance.WeaponFlags & add) == add)
                {
                    return;   // 描述符里本来就带了 ⇒ 不重复记
                }

                __instance.WeaponFlags |= add;
                _flagHitCount++;
                // ⚠️ 2026-10-28：从 `Info` 提到 **`Always`** —— 这是"宽握/闲置到底加上没有"的**唯一证据**，
                //    原来受 MCM 调试开关门控 ⇒ 真机查问题时日志里一条都没有，只能靠猜。
                HybridForgeModDebug.Always("动作集", "已补额外 flags（第 " + _flagHitCount + " 次）："
                    + weaponUsageName + " + " + add
                    + "｜现有 flags=" + __instance.WeaponFlags
                    + "｜动作集=" + __instance.ItemUsage);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("动作集", "补额外 flags 时出错（已跳过，不影响生成）：" + e.Message);
            }
        }
    }
}
