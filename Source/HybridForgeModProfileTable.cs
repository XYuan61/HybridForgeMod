using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using System.IO;
using System.Text;
using System.Xml;

namespace HybridForgeMod
{
    /// <summary>
    /// 【B1 · 用法档案表 + 用法集白名单】—— 2026-10-20 混锻「自由配置」第一批。
    ///
    /// ⚠️⚠️ **本批不改任何行为**：只读、只打日志。真正让玩家选档案是 B3 的事。
    ///
    /// 【它解决什么问题】（调研 `内部方案文档\调研_混锻武器自由配置_20261020.md` §1.2）
    ///   引擎里「武器能怎么打」= 一条**用法 id**，必须原样等于 `Modules\Native\ModuleData\item_usage_sets.xml`
    ///   里某个 `<item_usage_set id="…">`。数据层**共 58 套**（原生描述符只用了 22 套，其余 36 套闲置但合法：
    ///   58 套引用的每个 `act_*` 在 `action_sets.xml` 里都存在）。
    ///   ⇒ 拼出**不存在**的用法 id = 武器**无法攻击**（既有踩坑：`内部开发规范` §3.15）。
    ///   ⇒ 所以任何"让玩家自由选动作"的改动，都必须先有一份**运行期读出来的合法 id 清单**，
    ///     再谈"给玩家哪些选项"。本文件就是那份清单 + 我们打算开放的档案（条数见 `_profiles`）。
    ///
    /// 【为什么要运行期读文件，而不是写死 58 个 id】
    ///   与项目铁律一致（配件池 / 手柄归属同样一律读取式）：别的 mod 也可能自带 `item_usage_sets.xml`
    ///   （机制见调研 §1.9：模块的 `ModuleData\project.mbproj` 里 `<file id="soln_item_usage_sets" …>`
    ///   声明后由引擎跨模块合并）⇒ 写死清单必然漏。
    ///
    /// 【本文件对外只提供】
    ///   · `VerifyOnce()`  —— 启动时跑一次：读白名单 + 逐条校验档案 + 打日志（幂等、绝不抛）
    ///   · `TryGet(key, out Profile)` / `All` —— 给 B2/B3 取档案
    ///   · `TryGetUsageFlags(usageId, out …)` / `IsKnownUsage(usageId)` —— 给 B3 做合法性校验
    /// </summary>
    internal static class HybridForgeModProfileTable
    {
        private const string LogTag = "档案";

        /// <summary>用法集数据文件名（原生与各模块同名）。</summary>
        private const string UsageSetsFile = "item_usage_sets.xml";

        /// <summary>在 `project.mbproj` 里声明用法集的逻辑 id（引擎按它跨模块合并）。</summary>
        private const string UsageSetsXmlId = "soln_item_usage_sets";

        /// <summary>一条用法档案（= 玩家将来能勾的一条「用法」）。</summary>
        internal sealed class Profile
        {
            /// <summary>档案键（会进描述符 id / 存档，**发布后不可改语义**）</summary>
            internal readonly string Key;

            /// <summary>面板与物品栏「用法」行显示的名字</summary>
            internal readonly string DisplayName;

            /// <summary>面板分组（单手 / 双手 / 长杆 / 特性 / 投掷）</summary>
            internal readonly string Group;

            /// <summary>对应的用法集 id（= features 串按 ':' 拆开后用 '_' 拼回）。投掷档案为 null（按主用法类型配对）。</summary>
            internal readonly string UsageId;

            /// <summary>投掷档案的候选 id（按主用法类型配对，见 `ClassForProfile`）</summary>
            internal readonly string[] UsageIdCandidates;

            /// <summary>是不是「特性」类（冲刺 / 架矛 / 长枪）—— 这些小件的语义是"追加一条用法"</summary>
            internal readonly bool IsTrait;

            /// <summary>
            /// 是否出现在面板的可选列表里（合并批次）。
            /// ⚠️ **只影响 UI**：描述符照常生成、`TryGet` 照常可用、旧武器读档与旧配方套用都不受影响。
            /// 隐藏的档案 = 旧 key（`oh_axe` 等）的存档/配方兼容层。
            /// </summary>
            internal readonly bool PanelVisible;

            /// <summary>
            /// 互斥组名（null = 不互斥）。同组里只能选一条 —— 目前只有「纯挥 ↔ 纯刺」。
            /// ⚠️ 组名按**手**分开（`oh_pure` / `th_pure`），单手纯挥不该跟双手纯刺互斥。
            /// </summary>
            internal readonly string ExclusiveGroup;

            /// <summary>
            /// 显式指定的 `WeaponClass`（`Undefined` = 按分组/配对推导）。
            /// **投掷档案专用**：三个投掷类是**三套数值体系**（伤害倍率/速度/伤害类型都不同），
            /// 所以不能再靠"主用法配对"推，必须由档案自己点名。
            /// </summary>
            internal readonly WeaponClass ExplicitClass;

        /// <summary>【2026-10-28】这条用法的 flags 里是否含 `WideGrip`（= 原版的「宽握」/长杆判定）</summary>
        internal readonly bool IsWideGrip;

            /// <summary>
            /// 该档案描述符要挂的 `<WeaponFlags>`（逗号分隔的**枚举名**，照抄原生对应描述符）。
            /// ⚠️ 这不是用法集的 flags（那在 `item_usage_sets.xml` 里）；这里是**武器组件**的 flags：
            ///    双手类要 `NotUsableWithOneHand`、长杆类要 `WideGrip`、斧类要 `BonusAgainstShield`、
            ///    双手还要 `TwoHandIdleOnMount`（骑马时双手闲置姿势）—— 漏了不报错，只是"手感不对"。
            /// </summary>
            internal readonly string WeaponFlags;

            internal Profile(string key, string displayName, string group, string usageId, string weaponFlags,
                bool panelVisible = true, string exclusiveGroup = null)
                : this(key, displayName, group, usageId, null, false, weaponFlags, panelVisible, exclusiveGroup,
                    WeaponClass.Undefined)
            {
            }

            internal Profile(string key, string displayName, string group, string usageId,
                string[] candidates, bool isTrait, string weaponFlags, bool panelVisible = true,
                string exclusiveGroup = null, WeaponClass explicitClass = WeaponClass.Undefined)
            {
                Key = key;
                DisplayName = displayName;
                Group = group;
                UsageId = usageId;
                UsageIdCandidates = candidates;
                IsTrait = isTrait;
                PanelVisible = panelVisible;
                ExclusiveGroup = exclusiveGroup;
                ExplicitClass = explicitClass;
            // 【2026-10-28】这条档案的用法是不是「宽握」（`WeaponFlags` 里带 `WideGrip`）。
            // ⚠️ 原版里 `WideGrip` = **长杆判定**（`WeaponComponentData.IsPolearm` 就是 `MeleeWeapon & WideGrip`），
            //    全库只有 6 个 polearm 描述符带它。面板据此在名字后面标「（宽握）」，
            //    取代原来那个"给任意武器硬加 flag 却不改动作"的勾选（已删）。
            IsWideGrip = !string.IsNullOrEmpty(weaponFlags)
                && weaponFlags.IndexOf("WideGrip", StringComparison.OrdinalIgnoreCase) >= 0;
                WeaponFlags = weaponFlags;
            }

            /// <summary>这条档案自身可校验的全部候选用法集 id</summary>
            internal IEnumerable<string> AllUsageIds()
            {
                if (!string.IsNullOrEmpty(UsageId))
                {
                    yield return UsageId;
                }
                if (UsageIdCandidates != null)
                {
                    for (int i = 0; i < UsageIdCandidates.Length; i++)
                    {
                        yield return UsageIdCandidates[i];
                    }
                }
            }
        }

        /// <summary>
        /// **16 条用法档案**（P1 首批；口径见 `内部方案文档\规划_混锻自由配置_P1_20261020.md` §2.1）。
        /// ⚠️ 每条 id 都必须是 `item_usage_sets.xml` 里**真实存在**的套 —— `VerifyOnce()` 会逐条核对，
        ///    不存在就 `Error` 点名（绝不静默降级）。
        /// ⚠️ 带 ⭐ 的是原生 36 套闲置集中被我们启用的。
        /// </summary>
        private static readonly Profile[] _profiles = new Profile[]
        {
            // ── 单手（合并：剑/斧/锤/匕首 统一为「单手」；旧 key 保留、仅面板隐藏）──
            new Profile("oh_sword",  "单手",         "单手", "hybridforge_onehanded_block_shield_swing_thrust",
                "MeleeWeapon"),
            new Profile("oh_axe",    "单手（斧·旧）", "单手", "hybridforge_onehanded_shield_axe",
                "MeleeWeapon,BonusAgainstShield", false),
            new Profile("oh_mace",   "单手（锤·旧）", "单手", "hybridforge_onehanded_block_shield_tipdraw_swing_thrust",
                "MeleeWeapon", false),
            new Profile("oh_dagger", "匕首（旧）",    "单手", "hybridforge_onehanded_block_shield_swing_thrust_dagger",
                "MeleeWeapon", false),
            new Profile("oh_swing",  "单手（纯挥）", "单手", "hybridforge_onehanded_block_shield_swing",             // ⭐ 无 requires_no_shield，且支持空手武器格挡与配盾
                "MeleeWeapon", true, "oh_pure"),
            // ⚠️ 不带 WideGrip：宽握 = 两手握在不同位置，**单手不可能宽握**（维护者纠正）
            new Profile("oh_polearm","单手（纯刺）", "单手", "hybridforge_onehanded_polearm_block_shield_thrust",
                "MeleeWeapon", true, "oh_pure"),

            // ── 双手（合并：剑/斧/锤 统一为「双手」；旧 key 保留、仅面板隐藏）──
            new Profile("th_sword",  "双手",         "双手", "hybridforge_twohanded_block_swing_thrust",
                "MeleeWeapon,NotUsableWithOneHand,TwoHandIdleOnMount"),
            new Profile("th_axe",    "双手（斧·旧）", "双手", "hybridforge_twohanded_widegrip_axe",
                "MeleeWeapon,NotUsableWithOneHand,BonusAgainstShield,TwoHandIdleOnMount", false),
            new Profile("th_mace",   "双手（锤·旧）", "双手", "hybridforge_twohanded_axe",
                "MeleeWeapon,NotUsableWithOneHand,TwoHandIdleOnMount", false),
            // ⭐ 闲置；纯刺挂宽握 —— 宽握是双手的握法（维护者：纯刺+宽握应该落在双手）
            new Profile("th_thrust", "双手（纯刺）", "双手", TwoHandedPureThrust,
                "MeleeWeapon,NotUsableWithOneHand,TwoHandIdleOnMount", true, "th_pure"),
            new Profile("th_swing",  "双手（纯挥）", "双手", "hybridforge_twohanded_block_swing",                    // ⭐ 闲置
                "MeleeWeapon,NotUsableWithOneHand", true, "th_pure"),

            // ── 长杆 ──
            // ⭐ 长杆**拆单手 / 双手两档**，两档都自带 `WideGrip`（长杆天然宽握，不再靠开关）。
            //   引擎层的事实：单手长杆只有上下刺（`attack_down/up` + `requires_shield`）；
            //   双手长杆是下刺 + 上挥 + 左右挥（`attack_down/left/right/up` + `requires_no_shield`）。
            // 【长杆 = 一个面板档、两个内部档】原生模板 `TwoHandedPolearm` 在 `<WeaponDescriptions>` 里同时列了
            //   `OneHandedPolearm`（`requires_shield`）与 `TwoHandedPolearm`（`requires_no_shield`）——
            //   一把武器同时挂两套，引擎按「左手有没有盾」自动挑，玩家不需要切用法。
            //   ⇒ 混锻照做：面板只显示「长杆（挥刺）」，勾它时 `OnOptionToggled` 会把隐藏的单手档一起挂上。
            // ⭐ 长杆两个**互斥**档（面板上二选一）：
            //   「长杆（宽握）」= 同时挂 单手套 + 双手套（引擎按左手有无盾自动挑，原生行为）；
            //   「长杆（单手）」= 只挂单手套（短矛之类，不许双手）。
            new Profile("polearm",   "长杆（宽握）", "长杆", "hybridforge_polearm_block_long_shield_swing_thrust",
                "MeleeWeapon,NotUsableWithOneHand,WideGrip,TwoHandIdleOnMount", true, "polearm_grip"),
            // ⚠️ class 也是 `TwoHandedPolearm`（不是 `OneHandedPolearm`）：这样它和宽握档落在**同一个 class 数组**里，
            //   生成时两个描述符相邻（否则 OneHandedPolearm 属于另一个 class 分支，组件永远排到最后）。
            //   动作仍由 features 决定（`onehanded_polearm:...` ⇒ 单手刺）；技能口径按长杆走（与混锻「长杆」的定位一致）。
            new Profile("polearm_1h", "长杆（单手）", "长杆", "hybridforge_onehanded_polearm_block_long_rshield_thrust",
                candidates: null, isTrait: false,
                weaponFlags: "MeleeWeapon,WideGrip",
                panelVisible: true, exclusiveGroup: "polearm_grip", explicitClass: WeaponClass.TwoHandedPolearm),

            // ── 特性（追加一条用法；被动用法由数据里的 `passive_usage` flag 决定）──
            // ⚠️ 这两条**必须用具名参数**：`null` + 位置参数同时匹配「3 参构造器的 weaponFlags」与
            //   「8 参构造器的 candidates」⇒ 实测被绑到前者 ⇒ `WeaponFlags` 丢掉（组件没有 MeleeWeapon
            //   ⇒ 冲刺 / 架矛打中不掉血），`IsTrait` 也变成 false。其余档案用 5 参 / 8 参写法不受影响。
            // ⚠️ 用**原生的三条 usage**（无盾 / 手盾 / 盾），引擎按左手状态自动挑一条 —— 这就是「无盾也能冲刺」。
            new Profile("couch",     "骑枪冲刺",     "特性", "hybridforge_polearm_couch",
                candidates: null, isTrait: true,
                weaponFlags: "MeleeWeapon"),
            new Profile("bracing",   "架矛",         "特性", "hybridforge_polearm_bracing",
                candidates: null, isTrait: true,
                weaponFlags: "MeleeWeapon,NotUsableWithOneHand,TwoHandIdleOnMount"),

            // ── 投掷（按 WeaponClass 拆 3 条：三个投掷类是**三套数值体系**，见 UsageMatrix/规划文档）──
            //   ThrowingAxe  = 挥砍基础 ×2.0 / 速度 ×3.2 / 伤害类型来自刀身 Swing（砍）
            //   Javelin      = 刺基础  ×9.0 / 速度 ×3.6 / 伤害类型来自刀身 Thrust（刺）
            //   ThrowingKnife= 刺基础  ×3.3 / 速度 ×3.9 / 伤害类型来自刀身 Thrust（刺，最快）
            //   三条互斥（exclusiveGroup="throwing"）：一把武器只能有一种投掷方式（伤害倍率/速度/类型都跟着走）
            new Profile("throwing_axe",     "投掷（斧）",   "投掷", "hybridforge_throwing_axe",
                candidates: null, isTrait: false,
                weaponFlags: "RangedWeapon,Consumable,AmmoSticksWhenShot,UseHandAsThrowBase,AutoReload",
                panelVisible: true, exclusiveGroup: "throwing", explicitClass: WeaponClass.ThrowingAxe),
            new Profile("throwing_javelin", "投掷（标枪）", "投掷", "hybridforge_throwing_javelin",
                candidates: null, isTrait: false,
                weaponFlags: "RangedWeapon,Consumable,AmmoSticksWhenShot,UseHandAsThrowBase,AutoReload",
                panelVisible: true, exclusiveGroup: "throwing", explicitClass: WeaponClass.Javelin),
            new Profile("throwing_knife",   "投掷（飞刀）", "投掷", "hybridforge_throwing_knife",
                candidates: null, isTrait: false,
                weaponFlags: "RangedWeapon,Consumable,AmmoSticksWhenShot,UseHandAsThrowBase,AutoReload",
                panelVisible: true, exclusiveGroup: "throwing", explicitClass: WeaponClass.ThrowingKnife),
            // 旧 key：面板隐藏，但描述符照常生成（旧档武器带的是 hybridforge_gen_<class>_throwing_<grip>）
            new Profile("throwing",  "投掷（旧）",   "投掷", null, new string[]
            {
                "hybridforge_throwing_knife", "hybridforge_throwing_axe", "hybridforge_throwing_javelin"
            }, false, "RangedWeapon,Consumable,AmmoSticksWhenShot,UseHandAsThrowBase,AutoReload", false)
        };

        // ══════════════════════ 握法变体（B2：描述符 ×3） ══════════════════════
        //
        // ⚠️ 为什么握法必须进描述符（不能像 flags 那样按件覆盖）：
        //    `rotated_in_hand` / `use_center_of_mass_as_hand_base` 是**描述符字段**，而
        //    `Crafting.cs:222-231` 是在 `weapon.Init(...)` **之后**才用它们算 `Mat3`/`Vec3` 并 `SetFrame`
        //    ⇒ 挂在 `Init` 上的 Postfix **会被这一行覆盖掉**，握法根本改不动。
        //    ⇒ 只能让每个（class × 档案）再按握法各占一行（×3）。

        /// <summary>握法变体数（0=正常 / 1=反持 / 2=以重心为握点）</summary>
        internal const int GripVariantCount = 3;

        /// <summary>握法在描述符 id 里的后缀（正常=空 ⇒ 与"没有握法行"的 id 保持一致）</summary>
        internal static string GripToken(int grip)
        {
            switch (grip)
            {
                case 1: return "_rot";
                case 2: return "_com";
                default: return string.Empty;
            }
        }

        /// <summary>握法在「用法显示名」后面的后缀（进 tooltip 的「用法」行；正常=空）</summary>
        internal static string GripDisplaySuffix(int grip)
        {
            switch (grip)
            {
                case 1: return "·反持";
                case 2: return "·重心握";
                default: return string.Empty;
            }
        }

        private static readonly Dictionary<string, Profile> _byKey = BuildIndex();

        // ══════════════════════ 选择器用的三张表（B3） ══════════════════════

        /// <summary>「主用法 / 副用法」可选的档案（= **非特性**的 13 条，含投掷）</summary>
        internal static readonly Profile[] Mains = BuildFiltered(true);

        /// <summary>「特性」可选的档案（骑枪冲刺 / 架矛 / 长枪）</summary>
        internal static readonly Profile[] Traits = BuildFiltered(false);

        /// <summary>
        /// 【2026-10-28 记录】曾短暂加过「投掷置灰」的发布口径，**已撤回**：
        /// 维护者原意是「这一版成品类型仍是近战（不算投掷武器）」，**不是**停用投掷用法 ——
        /// 「投掷」作为一条用法本来就是可用的（动作 + Consumable flags 都正常）。
        /// 投掷**武器类型**（`item_type="Thrown"` + 弹药数）要等独立模板，见 `内部方案文档\B12_投掷武器独立模板_方案.md`。
        /// ⛔ 别再往面板上加「按档案置灰」的门 —— 那样玩家会以为投掷坏了。
        /// </summary>

        /// <summary>握法三档的显示名（下标与 `GripToken` / `GripDisplaySuffix` 一致）</summary>
        internal static readonly string[] GripNames = new string[]
        {
            "正常持握", "反手持", "以重心为握点"
        };

        private static Profile[] BuildFiltered(bool mains)
        {
            var list = new List<Profile>();
            for (int i = 0; i < _profiles.Length; i++)
            {
                Profile p = _profiles[i];
                if (p == null) continue;
                if (mains ? !p.IsTrait : p.IsTrait)
                {
                    list.Add(p);
                }
            }
            return list.ToArray();
        }

        // ══════════════════════ 自建用法集 ══════════════════════
        //
        // 为什么不直接用原生套：`require_free_left_hand` 与套级 flags 全在原生数据里，
        //   我们只借用了「动作集」这一层 ⇒ 面板设定改不动「左手占不占用」这类语义。
        //   自建 `ModuleData\item_usage_sets.xml`（27 套，id = hybridforge_ + 原生套名）后归我们。
        //
        // ⚠️ **安全阀**：若我们的套没被读到（project.mbproj 失效 / 文件未部署 / 路径写错），
        //   一律**退回原生套**并 Warn —— 绝不能因为一次声明错误让武器变成「打不出来」。
        //   回退默认「去掉前缀 = 原生 id」；**新增套没有同名原生套时在 `ResolveLiveUsageId` 显式映射**
        //   （例：`hybridforge_twohanded_pure_thrust` → `onehanded_polearm_block_shield_thrust`）。
        // ⚠️ 白名单是**我们自己读文件**建出来的（LoadFromOtherModules），读法与引擎一致
        //   （`base/file[id=soln_item_usage_sets]`）⇒ 两边同时成功或同时失败，可作为安全阀判据。

        /// <summary>自建用法集的 id 前缀（= `hybridforge_` + 原生套名）</summary>
        internal const string OwnUsageSetPrefix = "hybridforge_";

        /// <summary>双手纯刺自建套 id（原生没有同名套 ⇒ `ResolveLiveUsageId` 需显式回退到单手纯刺）</summary>
        internal const string TwoHandedPureThrust = "hybridforge_twohanded_pure_thrust";

        private static readonly HashSet<string> _fallbackWarned = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// 把「我们的用法集 id」解析成**当前真能用的那个**：
        ///   ① 白名单里有我们的 id ⇒ 原样返回（首选）；
        ///   ② 没有、但去掉前缀的原生 id 有 ⇒ 回退原生并 Warn（每个 id 只打一次）；
        ///   ③ 都不认识 ⇒ 原样返回，交给上层按「不可用」处理。
        /// </summary>
        internal static string ResolveLiveUsageId(string ourId)
        {
            if (string.IsNullOrEmpty(ourId)) return ourId;
            if (IsKnownUsage(ourId)) return ourId;

            if (ourId.StartsWith(OwnUsageSetPrefix, StringComparison.Ordinal))
            {
                // ⚠️ 个别自建套没有「去前缀 = 原生」的对应：双手纯刺是新增套，原生只有单手纯刺
                //    ⇒ 必须显式给原生落点；否则自建套没读到时原样返回缺失 id ⇒ 武器无法攻击。
                string native = ourId == TwoHandedPureThrust
                    ? "onehanded_polearm_block_shield_thrust"
                    : ourId.Substring(OwnUsageSetPrefix.Length);
                if (IsKnownUsage(native))
                {
                    if (_fallbackWarned.Add(ourId))
                    {
                        HybridForgeModDebug.Warn(LogTag,
                            "自建用法集 " + ourId + " 没读到 ⇒ 本场回退原生 " + native
                            + "（检查 ModuleData\\project.mbproj 与 item_usage_sets.xml 是否部署）");
                    }
                    return native;
                }
            }
            return ourId;
        }

        /// <summary>本场发生回退的用法集个数（0 = 自建套全部就位）</summary>
        internal static int FallbackCount
        {
            get { return _fallbackWarned.Count; }
        }

        /// <summary>用法集白名单：合法 id 集合（含 flags，供 B3 判断被动/需马/需盾）。</summary>
        private static readonly Dictionary<string, UsageSetInfo> _usageSets =
            new Dictionary<string, UsageSetInfo>(StringComparer.Ordinal);

        private static bool _verified;

        /// <summary>白名单是否真的读到了（读不到时 B3 必须拒绝"自由拼串"，只许走旧逻辑）。</summary>
        internal static bool WhitelistLoaded { get; private set; }

        /// <summary>白名单规模（诊断用：应为 58 或含其它模块追加后的数）。</summary>
        internal static int WhitelistCount
        {
            get { return _usageSets.Count; }
        }

        /// <summary>用法集在数据里的 flags（只取与我们相关的四个 + 被动）。</summary>
        internal sealed class UsageSetInfo
        {
            internal string Id;
            internal bool PassiveUsage;      // passive_usage
            internal bool RequiresMount;     // requires_mount
            internal bool RequiresNoMount;   // requires_no_mount
            internal bool RequiresShield;    // requires_shield
            internal bool RequiresNoShield;  // requires_no_shield

            internal string FlagsText()
            {
                var sb = new StringBuilder();
                if (PassiveUsage) sb.Append("passive_usage,");
                if (RequiresMount) sb.Append("requires_mount,");
                if (RequiresNoMount) sb.Append("requires_no_mount,");
                if (RequiresShield) sb.Append("requires_shield,");
                if (RequiresNoShield) sb.Append("requires_no_shield,");
                if (sb.Length == 0) return "（无）";
                return sb.ToString(0, sb.Length - 1);
            }
        }

        private static Dictionary<string, Profile> BuildIndex()
        {
            var map = new Dictionary<string, Profile>(StringComparer.Ordinal);
            for (int i = 0; i < _profiles.Length; i++)
            {
                map[_profiles[i].Key] = _profiles[i];
            }
            return map;
        }

        /// <summary>全部档案（面板按这个顺序显示）</summary>
        internal static IReadOnlyList<Profile> All
        {
            get { return _profiles; }
        }

        /// <summary>按档案键取（取不到返回 false —— 调用方必须**当"没有这条档案"**处理，绝不新建）</summary>
        internal static bool TryGet(string key, out Profile profile)
        {
            profile = null;
            if (string.IsNullOrEmpty(key)) return false;
            return _byKey.TryGetValue(key, out profile) && profile != null;
        }

        /// <summary>取某条档案的互斥组名（null = 不互斥；不认识的 key 也返回 null）</summary>
        internal static string GetExclusiveGroup(string key)
        {
            Profile profile;
            if (!string.IsNullOrEmpty(key) && TryGet(key, out profile) && profile != null)
            {
                return profile.ExclusiveGroup;
            }
            return null;
        }

        /// <summary>这个用法集 id 是否在数据里真实存在（B3 拼串后必须过这一关）</summary>
        internal static bool IsKnownUsage(string usageId)
        {
            return !string.IsNullOrEmpty(usageId) && _usageSets.ContainsKey(usageId);
        }

        internal static bool TryGetUsageInfo(string usageId, out UsageSetInfo info)
        {
            info = null;
            if (string.IsNullOrEmpty(usageId)) return false;
            return _usageSets.TryGetValue(usageId, out info) && info != null;
        }

        /// <summary>
        /// 【B48】这条档案的用法集是不是**被动用法**（`passive_usage`）。
        ///
        /// 【为什么要问这个】主用法 = `WeaponComponent.PrimaryWeapon` = `item.Weapons[0]`；
        ///   而被动用法集里**没有一个可主动挥 / 刺的 usage**（骑枪冲刺全是 `act_lancer_ride_*`
        ///   且 `requires_mount`；架矛只有 `act_polearm_brace_ready_*` 且 `requires_no_mount`），
        ///   把它当主用法 ⇒ 武器拿不出来（真机现象）。
        ///   ⇒ 维护者定案：允许勾选，但**自动挪到副位**（`ApplyProfileKeys` / `ApplyRestoreOrder` 两处守）。
        ///
        /// ⚠️ 判据走**数据里的 flags**（`_usageSets`，读取式），不按 key 写死 ——
        ///   将来数据里新增被动用法集会**自动**纳入，不需要回来改这里。
        /// ⚠️ 三种情况一律返回 false（= 不拦）：
        ///   ① `UsageId` 为空（投掷档案按主用法配对，三个投掷类都不是被动）；
        ///   ② 白名单没读到（`VerifyOnce` 失败）—— 没数据就不做判断，保持旧行为；
        ///   ③ 查不到 flags —— 同上。
        /// </summary>
        internal static bool IsPassiveUsageProfile(string key)
        {
            Profile p;
            if (!TryGet(key, out p) || p == null || string.IsNullOrEmpty(p.UsageId))
            {
                return false;
            }
            UsageSetInfo info;
            if (TryGetUsageInfo(ResolveLiveUsageId(p.UsageId), out info) && info != null)
            {
                return info.PassiveUsage;
            }
            return false;
        }

        /// <summary>
        /// **启动时跑一次**：读白名单 → 逐条校验档案 → 打日志。
        /// ⚠️ 幂等（多次调用只做一次）；⚠️ **绝不抛**（解析失败只打 Error，让 mod 照常跑）。
        /// </summary>
        internal static void VerifyOnce()
        {
            if (_verified) return;
            _verified = true;

            try
            {
                int nativeCount = 0;
                int otherCount = 0;
                string root = ResolveGameRoot();
                if (string.IsNullOrEmpty(root))
                {
                    HybridForgeModDebug.Error(LogTag,
                        "定位不到游戏根目录 ⇒ 用法集白名单读不到（本批只影响档案校验，不影响锻造本身）");
                }
                else
                {
                    string modulesDir = Path.Combine(root, "Modules");
                    // ① 原生（基线）：引擎一定加载它
                    string nativeFile = Path.Combine(modulesDir, "Native", "ModuleData", UsageSetsFile);
                    nativeCount = LoadUsageSets(nativeFile, "Native");

                    // ② 其它模块：只有 `project.mbproj` 里声明了 soln_item_usage_sets 的才会被引擎合并
                    otherCount = LoadFromOtherModules(modulesDir);
                }

                WhitelistLoaded = _usageSets.Count > 0;

                if (WhitelistLoaded)
                {
                    /// 判据行（`内部交接记录` §2.0 验收直接引用）：白名单规模 + 来源拆分
                    HybridForgeModDebug.Always(LogTag, "用法集白名单 " + _usageSets.Count
                        + " 套（原生 " + nativeCount + "｜其它模块 " + otherCount + "）");
                }
                else
                {
                    HybridForgeModDebug.Error(LogTag,
                        "用法集白名单为空 ⇒ B3 的「自由选用法」必须拒绝执行，只许走旧逻辑"
                        + "（本批不动行为，锻造本身不受影响）");
                }

                VerifyProfiles();
            }
            catch (Exception e)
            {
                WhitelistLoaded = _usageSets.Count > 0;
                HybridForgeModDebug.Error(LogTag, "档案校验整体异常（本批不改行为，锻造不受影响）：" + e);
            }
        }

        /// <summary>逐条核对档案的用法集 id 是否真实存在；同时把数据里的 flags 打出来（Info 级）</summary>
        private static void VerifyProfiles()
        {
            int ok = 0;
            int bad = 0;
            int passive = 0;
            int fallback = 0;   // 我们的套没读到、退回原生套的次数

            for (int i = 0; i < _profiles.Length; i++)
            {
                Profile p = _profiles[i];
                bool allKnown = true;
                var detail = new StringBuilder();

                foreach (string usageId in p.AllUsageIds())
                {
                    UsageSetInfo info;
                    if (_usageSets.TryGetValue(usageId, out info))
                    {
                        if (info.PassiveUsage) passive++;
                        detail.Append(usageId).Append(" = ").Append(info.FlagsText()).Append("；");
                    }
                    else
                    {
                        // 我们的套没读到 ⇒ 先试回退原生（ResolveLiveUsageId 内部每个 id 只 Warn 一次）
                        string liveId = ResolveLiveUsageId(usageId);
                        UsageSetInfo liveInfo;
                        if (liveId != usageId && _usageSets.TryGetValue(liveId, out liveInfo))
                        {
                            fallback++;
                            if (liveInfo.PassiveUsage) passive++;
                            detail.Append(usageId).Append(" ⇒ 回退 ").Append(liveId)
                                .Append(" = ").Append(liveInfo.FlagsText()).Append("；");
                        }
                        else
                        {
                            allKnown = false;
                            bad++;
                            // ⚠️ 失败路径绝不静默：点名是哪条档案的哪个 id 不存在
                            HybridForgeModDebug.Error(LogTag, "档案「" + p.Key + " / " + p.DisplayName
                                + "」的用法集 id 在数据里不存在 ⇒ 该档案不可用：" + usageId
                                + "（白名单 " + _usageSets.Count + " 套）");
                        }
                    }
                }

                if (allKnown)
                {
                    ok++;
                    HybridForgeModDebug.Info(LogTag, "档案 " + p.Key + "｜" + p.DisplayName
                        + "｜分组 " + p.Group + (p.IsTrait ? "｜特性" : "")
                        + "｜" + detail.ToString().TrimEnd('；'));
                }
            }

            if (bad == 0)
            {
                // ⚠️ 条数用 _profiles.Length 动态取（旧文案写死 16，B21/B24 加条后已失准）
                HybridForgeModDebug.Always(LogTag, "档案校验通过：" + _profiles.Length + "/" + _profiles.Length
                    + "（其中被动用法 " + passive + " 处）"
                    + (fallback > 0
                        ? "｜⚠️ 自建用法集未就位：回退原生 " + fallback + " 处"
                        : "｜自建用法集全部就位"));
            }
            else
            {
                // 条数按"档案"数，不按 id 数：一条档案可能有多个候选（投掷）
                int badProfiles = _profiles.Length - ok;
                HybridForgeModDebug.Error(LogTag, "档案校验未通过：" + ok + "/" + _profiles.Length
                    + "（不可用档案 " + badProfiles + " 条、缺失 id " + bad + " 个）⇒ 这些档案在 B3 面板上会被禁用");
            }
        }

        // ══════════════════════ 白名单读取 ══════════════════════

        /// <summary>解析一个 item_usage_sets.xml，把 id + flags 灌进白名单；返回本次**新读到**的套数。</summary>
        private static int LoadUsageSets(string path, string sourceLabel)
        {
            int added = 0;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                HybridForgeModDebug.Warn(LogTag, "找不到用法集文件（" + sourceLabel + "）：" + path);
                return 0;
            }

            try
            {
                var doc = new XmlDocument();
                doc.Load(path);

                XmlNodeList sets = doc.SelectNodes("/item_usage_sets/item_usage_set");
                if (sets == null || sets.Count == 0)
                {
                    HybridForgeModDebug.Warn(LogTag, "文件里没有 <item_usage_set> 节点（" + sourceLabel + "）：" + path);
                    return 0;
                }

                for (int i = 0; i < sets.Count; i++)
                {
                    XmlNode node = sets[i];
                    if (node == null || node.Attributes == null) continue;
                    XmlAttribute idAttr = node.Attributes["id"];
                    if (idAttr == null || string.IsNullOrEmpty(idAttr.Value)) continue;

                    string id = idAttr.Value.Trim();
                    if (_usageSets.ContainsKey(id)) continue;   // 跨模块重复 id：先到者为准（与引擎合并顺序一致）

                    var info = new UsageSetInfo { Id = id };
                    XmlNodeList flags = node.SelectNodes("flags/flag");
                    if (flags != null)
                    {
                        for (int f = 0; f < flags.Count; f++)
                        {
                            XmlNode fn = flags[f];
                            if (fn == null || fn.Attributes == null) continue;
                            XmlAttribute nameAttr = fn.Attributes["name"];
                            if (nameAttr == null) continue;
                            ApplyFlag(info, nameAttr.Value);
                        }
                    }

                    _usageSets[id] = info;
                    added++;
                }

                HybridForgeModDebug.Info(LogTag, "已读用法集（" + sourceLabel + "）：" + added + " 套｜" + path);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error(LogTag, "解析用法集文件失败（" + sourceLabel + "）：" + path + "｜" + e.Message);
            }
            return added;
        }

        private static void ApplyFlag(UsageSetInfo info, string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            switch (name.Trim().ToLowerInvariant())
            {
                case "passive_usage": info.PassiveUsage = true; break;
                case "requires_mount": info.RequiresMount = true; break;
                case "requires_no_mount": info.RequiresNoMount = true; break;
                case "requires_shield": info.RequiresShield = true; break;
                case "requires_no_shield": info.RequiresNoShield = true; break;
                default: break;   // 别的 flag 与我们无关，忽略
            }
        }

        /// <summary>
        /// 扫其它模块：只有 `ModuleData\project.mbproj` 里**声明了** `soln_item_usage_sets` 的模块，
        /// 其 `item_usage_sets.xml` 才会被引擎合并（机制见调研 §1.9）。返回新读到的套数。
        /// </summary>
        private static int LoadFromOtherModules(string modulesDir)
        {
            int added = 0;
            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(modulesDir);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "枚举 Modules 目录失败（跳过其它模块的用法集）：" + e.Message);
                return 0;
            }

            for (int i = 0; i < dirs.Length; i++)
            {
                string modDir = dirs[i];
                try
                {
                    string modName = Path.GetFileName(modDir);
                    if (string.Equals(modName, "Native", StringComparison.OrdinalIgnoreCase)) continue;   // 已单独读过

                    string mbproj = Path.Combine(modDir, "ModuleData", "project.mbproj");
                    if (!File.Exists(mbproj)) continue;

                    string declared = FindUsageSetsDeclaration(mbproj);
                    if (string.IsNullOrEmpty(declared)) continue;

                    string path = Path.IsPathRooted(declared) ? declared : Path.Combine(modDir, declared);
                    added += LoadUsageSets(path, modName);
                }
                catch (Exception e)
                {
                    HybridForgeModDebug.Warn(LogTag, "读模块 project.mbproj 失败（已跳过）：" + modDir + "｜" + e.Message);
                }
            }
            return added;
        }

        /// <summary>在 project.mbproj 里找 `<file id="soln_item_usage_sets" name="…">`，返回 name（相对模块根）</summary>
        private static string FindUsageSetsDeclaration(string mbprojPath)
        {
            try
            {
                var doc = new XmlDocument();
                doc.Load(mbprojPath);
                XmlNodeList files = doc.SelectNodes("/base/file");
                if (files == null) return null;
                for (int i = 0; i < files.Count; i++)
                {
                    XmlNode node = files[i];
                    if (node == null || node.Attributes == null) continue;
                    XmlAttribute idAttr = node.Attributes["id"];
                    if (idAttr == null || !string.Equals(idAttr.Value, UsageSetsXmlId, StringComparison.Ordinal)) continue;
                    XmlAttribute nameAttr = node.Attributes["name"];
                    if (nameAttr == null || string.IsNullOrEmpty(nameAttr.Value)) continue;
                    // ⚠️ 引擎只认 `file` 节点（`XmlResource.cs:124`）；别的写法（如 `<Module>`）读不到 —— 这里同样不认
                    return nameAttr.Value.Replace('/', Path.DirectorySeparatorChar);
                }
            }
            catch
            {
                // 单个模块的 mbproj 坏掉不该影响整体：静默跳过（已在调用方按模块打日志的路径之外）
            }
            return null;
        }

        /// <summary>
        /// 定位游戏根目录（= `Modules` 的父级）。
        /// ⚠️ 手法照抄本项目的日志门面（`HybridForgeModLogFile`）：**按本 dll 自身位置**上溯，
        ///    不依赖 `BasePath`；取不到才退回 `BasePath.Name`。
        /// </summary>
        private static string ResolveGameRoot()
        {
            // ① dll 位置：<游戏目录>\Modules\HybridForgeMod\bin\<Config>\X.dll
            try
            {
                string loc = typeof(HybridForgeModProfileTable).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    int idx = loc.IndexOf("\\" + "Modules" + "\\", StringComparison.OrdinalIgnoreCase);
                    if (idx > 0)
                    {
                        return loc.Substring(0, idx);
                    }
                }
            }
            catch
            {
            }

            // ② 兜底：BasePath（与本项目日志门面同一条兜底路：`BasePath.Name` **本身就是游戏根目录**）
            try
            {
                string baseName = TaleWorlds.Library.BasePath.Name;
                if (!string.IsNullOrEmpty(baseName))
                {
                    baseName = baseName.TrimEnd('\\', '/');
                    int idx2 = baseName.IndexOf("\\Modules", StringComparison.OrdinalIgnoreCase);
                    if (idx2 > 0) return baseName.Substring(0, idx2);
                    return baseName;
                }
            }
            catch
            {
            }

            return null;
        }
    }
}
