using System;
using System.Collections.Generic;
using System.Text;
using System.Xml;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace HybridForgeMod
{
    /// <summary>
    /// 「用法」描述符矩阵 —— **运行期按需生成**（玩家只选用法，类型由用法推导）。
    ///
    /// 为什么要有它（维护者 2026-10-06 定方向、2026-10-30 收敛成 3 类）：
    ///   玩家只勾「用法」（档案：单手 / 双手 / 长杆 / 特性 / 投掷），配件只影响外观与数值。
    ///   每条用法自带 `weapon_class` —— 由**档案自己的分组**推导：
    ///     单手档 → OneHandedSword｜双手档 → TwoHandedSword｜长杆 / 特性 → TwoHandedPolearm｜
    ///     投掷 → 按原生配对表翻成投掷类（ThrowingKnife / ThrowingAxe / Javelin）
    ///   `item_usage_features` 决定动作集与 X 键能切几种 —— 两件事一起写进生成的描述符。
    ///
    /// 读取式（与配件池同一条原则，为的是不漏掉其它 mod 加的东西）：
    ///   ① **旧矩阵的 class 全集**：`_allClasses` 从锻造体系里真实出现过的 `weapon_class` 读（含投掷类），
    ///      必须覆盖**历史上所有进过存档的 id** ⇒ 不能跟着 3 类一起砍
    ///   ② **用法源**：三个单元（单手/双手/投掷）各自的 `item_usage_features` 与 `WeaponFlags`
    ///      从现有 description 里读（按 features 里的 token 认），同样不写死
    ///   ③ **描述符内容**：把读到的值拼成 XML 片段喂给原生的 `WeaponDescription.Deserialize`
    ///      ⇒ 由原生自己填字段，**不碰任何反射 backing field**
    ///
    /// ⚠️ 生成的对象必须走 `MBObjectManager.CreateObject`（= new + 设 id + 注册），
    ///    并**显式补一次 `AfterInitialized()`** —— 否则 `IsReady` 不置位，
    ///    会被 `UnregisterNonReadyObjects()` 注销（2026-10-06 那次 XML 事故的同款机制）。
    /// </summary>
    internal static class HybridForgeModUsageMatrix
    {
        /// <summary>我们自己生成的描述符 id 前缀（⚠️ 会随武器存档，一旦发布不可更改语义）</summary>
        internal const string GeneratedIdPrefix = "hybridforge_gen_";

        /// <summary>
        /// 「用法显示名」挂靠的原生 GameText id —— 显示名是它的**变体**，变体 id = 描述符 id。
        /// ⚠️ 全项目**唯一出口**：注册（`RegisterUsageText`）与查表（`EnsureUsageTextsRegistered`）都必须用它，
        ///    写死字符串一旦有一处打错，就是"注册了查不到"或"查不到以为没注册"，两边都不报错。
        /// </summary>
        private const string UsageTextId = "str_weapon_usage";

        /// <summary>用法单元</summary>
        [Flags]
        internal enum UsageUnit
        {
            None = 0,
            OneHanded = 1,
            TwoHanded = 2,
            Throwing = 4
        }

        /// <summary>6 种用法组合（维护者定稿：两两组合 3 种 + 单独 3 种）</summary>
        internal static readonly UsageUnit[] Combos = new UsageUnit[]
        {
            UsageUnit.OneHanded,
            UsageUnit.TwoHanded,
            UsageUnit.Throwing,
            UsageUnit.OneHanded | UsageUnit.TwoHanded,
            UsageUnit.OneHanded | UsageUnit.Throwing,
            UsageUnit.TwoHanded | UsageUnit.Throwing
        };

        /// <summary>与 Combos 一一对应的显示名（B-3 的 UI 要用；现在只进日志）</summary>
        internal static readonly string[] ComboNames = new string[]
        {
            "仅单手",
            "仅双手",
            "仅投掷",
            "单手+双手",
            "单手+投掷",
            "双手+投掷"
        };

        /// <summary>
        /// 3 个**混锻类型**：单手 / 双手 / 长杆。
        /// ⚠️ 这是**我们自己的类型集合**，不再从数据里读 9 类 —— 玩家看到的只有这 3 种；
        ///    具体每条用法落在哪个 class 由档案的 `Group` 推导（见 `ClassForGroup`）。
        /// ⚠️ 顺序即面板 / 日志顺序：**单手第一**（缩略图硬取 `Weapons[0]` 的 class）。
        /// </summary>
        private static readonly List<WeaponClass> _classes = new List<WeaponClass>
        {
            WeaponClass.OneHandedSword,
            WeaponClass.TwoHandedSword,
            WeaponClass.TwoHandedPolearm
        };

        /// <summary>
        /// **全部**真实出现过的 weapon_class（**含投掷类**）—— 描述符矩阵用它。
        /// ⚠️ 与 `_classes`（3 个混锻类型）分开：这里要覆盖**历史上所有进过存档的 id**
        ///    （B15 之前的旧武器还挂着 Mace / Dagger / 投掷类等 id）；
        ///    少一个就会让用那个 id 的旧武器在读档时重建失败（变成垃圾）。
        /// </summary>
        private static readonly List<WeaponClass> _allClasses = new List<WeaponClass>();

        /// <summary>三个用法单元的"样板"：0=单手 1=双手 2=投掷；来自现有 description</summary>
        private static readonly WeaponDescription[] _unitSamples = new WeaponDescription[3];

        /// <summary>已生成的描述符缓存：key = 描述符 id（`hybridforge_gen_<class>_<档案键><握法后缀>`）</summary>
        private static readonly Dictionary<string, WeaponDescription> _generated =
            new Dictionary<string, WeaponDescription>();

        /// <summary>
        /// 描述符 id → 用法手数（0=单手 / 1=双手 / 2=投掷）。
        /// 给 `HybridForgeModItemUsagePatch` 决定"纯刺组合用单手还是双手那一套"。
        /// ⛔ 不能按 id 后缀猜：B15 起同一把武器可以同时挂"单手（剑）"和"双手（斧）"两条用法，
        ///    class 与 id 都各不相同，只有生成时才知道每条用法的真实手数。
        /// </summary>
        private static readonly Dictionary<string, int> _usageKinds =
            new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>取用法手数；-1 = 不是我们的描述符 / 还没生成过（调用方回落旧判据）</summary>
        internal static int GetUsageKind(string descriptionId)
        {
            int kind;
            if (!string.IsNullOrEmpty(descriptionId) && _usageKinds.TryGetValue(descriptionId, out kind))
            {
                return kind;
            }
            return -1;
        }

        /// <summary>
        /// 描述符 id → **未被任何件排除过的**完整动作集串（= `ItemUsageFeatures` 把 `:` 换成 `_`）。
        ///
        /// 为什么需要它（2026-10-06 维护者定案）：
        ///   原生 `Crafting.GetItemUsage()` 会拿描述符的 features，再把**每个件自己声明的**
        ///   `excluded_item_usage_features` 从里面逐项 `Remove` 掉 ⇒ 件说"我不会砍"就把 `swing` 摘了。
        ///   于是"枪头（只有刺击）配单手剑用法"会拼出一个**原生根本不存在**的动作集
        ///   （`onehanded_block_shield_thrust`）⇒ 实机表现为「装上后无法攻击、只能防御」。
        ///   ⇒ 我们的口径：**动作集只由「武器类型（用法的 features）」决定**，
        ///     **能不能真打出伤害由刀身的伤害数据决定**（没写 `<Swing>` ⇒ `SwingDamageFactor = 0`、
        ///     `SwingDamageType = Invalid`）—— 两层各自独立，这正是原生的设计。
        ///   ⇒ 所以由 `HybridForgeModItemUsagePatch` 在生成组件时把这份完整串**放行**回去。
        /// </summary>
        private static readonly Dictionary<string, string> _fullItemUsage =
            new Dictionary<string, string>();

        /// <summary>
        /// 描述符 id → **用法显示名**（"单手" / "双手" / "投掷"）。
        ///
        /// 【为什么单独存一份（2026-10-07）】显示名与描述符对象是**两套完全独立的注册**：
        ///   对象走 `MBObjectManager`、文字走 `GameTextManager` 的变体。
        ///   而**每次载入战役都会把文字表整个换掉**：
        ///     `Campaign.DoLoadingForGameType`（InitializeFirstStep）→ `Game.Initialize()`
        ///     → `GameTextManager = new GameTextManager()` + `LoadGameTexts()` + `GameTexts.Initialize(...)`
        ///     （`Game.cs:297-300`）⇒ 运行期 `AddVariationWithId` 加进去的变体**全部消失**。
        ///   而描述符对象是**我们自己的缓存**（`_generated`，不受影响）⇒ 第二次读档走缓存、
        ///   **不再走生成分支** ⇒ 文字没人补 ⇒ 物品栏 tooltip 的"用法"一行变成
        ///   `ERROR: Text with id str_weapon_usage doesn't exist! Variation: hybridforge_gen_…`。
        ///   （实测指纹：同一进程**第一次读档正常、第二次读档必坏** —— 第一次读档时描述符是现场生成的，
        ///     顺手把文字注册进了当时那张表。）
        ///   ⇒ 生成时在这里记一笔，`EnsureUsageTextsRegistered()` 拿它**逐条自愈**。
        /// ⚠️ 与 `_generated` 同生命周期（进程级，从不清理）—— 两边必须一起活着：只有 id 没有对象 = 补不了，
        ///    只有对象没有 id = 补不出正确的显示名。
        /// </summary>
        private static readonly Dictionary<string, string> _usageDisplayNames =
            new Dictionary<string, string>();

        /// <summary>
        /// 取某个描述符的「完整动作集串」。
        /// ⚠️ 返回 null = **不是我们的描述符 / 还没生成过** ⇒ 调用方必须**原样放行**，绝不瞎改。
        /// </summary>
        internal static string GetFullItemUsage(string descriptionId)
        {
            if (string.IsNullOrEmpty(descriptionId))
            {
                return null;
            }
            string value;
            return _fullItemUsage.TryGetValue(descriptionId, out value) ? value : null;
        }

        /// <summary>
        /// 按 id 取我们**已经生成过**的描述符（给"武器用法存档"的读档还原用）。
        /// ⚠️ 返回 null = 没见过这个 id ⇒ 调用方必须**跳过该条**（绝不新建、绝不去 `MBObjectManager` 查）。
        /// ⚠️ 只查我们自己的缓存 —— 不用 `MBObjectManager.GetObject`，避免"制造预设对象"那类副作用。
        /// </summary>
        internal static WeaponDescription FindGenerated(string descriptionId)
        {
            if (string.IsNullOrEmpty(descriptionId))
            {
                return null;
            }
            WeaponDescription value;
            return _generated.TryGetValue(descriptionId, out value) ? value : null;
        }

        /// <summary>
        /// 模板当前挂着的**全部**描述符（= 36 个矩阵项，顺序固定）。
        /// ⚠️ 给"武器用法存档"的还原用：它要把整个矩阵的清单状态**临时切换**成某把武器的存档记录。
        /// </summary>
        internal static List<WeaponDescription> GetAllDescriptionsForRestore()
        {
            List<WeaponDescription> all = GetAllDescriptions();
            // v1.2.0：读档还原也要能临时开关「远程混锻」的两个描述符（否则远程弹药的可用件清单切不回来）
            try
            {
                List<WeaponDescription> ranged = HybridForgeModRangedState.GetDescriptionsForRestore();
                if (ranged != null && ranged.Count > 0)
                {
                    all.AddRange(ranged);
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("用法存档", "取远程混锻描述符表失败（只还原近战部分）：" + e.Message);
            }
            return all;
        }

        /// <summary>
        /// 当前武器的**类型下标**（= `_classes` 里的位置）。
        /// 【B16】不再由玩家选、也不再是"武器类型"：只作**参考类**（第一条非投掷用法的分组），供投掷配对与日志。
        /// </summary>
        private static int _selectedClassIndex;
        private static int _selectedComboIndex = 3;   // 默认「单手+双手」

        // ══════════════════════ B3：档案模式（主用法 / 副用法 / 特性 / 握法）══════════════════════
        //
        // ⚠️ 为什么用"4 个单选下拉"而不是"多选面板"：
        //    Gauntlet 里**新控件类型**（自定义 item 模板 + Command 绑定）无法在本地预览，
        //    写错的表现是"面板空白 / 点不动"，而原生下拉这套（`AnimatedDropdownWidget` + `MBoxBindingList`）
        //    在我们项目里**已经真机跑通过**（2026-10-06 起的种类 / 用法两个下拉）。
        //    ⇒ 用"主 + 副 + 特性 + 握法"四个单选表达玩家要的自由度（主/副可组合出 bastard 形态），
        //      真正"任意多块"的多选面板留到后续批次。
        private static bool _profileMode = true;
        // ══════════════════════ B8：多选真源 ══════════════════════
        //
        // 【为什么把「主 / 副」两个字段换成一个列表】B8 的独立面板允许多选（1~N 条用法），
        //   而窄条上那五行下拉是「主 + 副」两槽 —— 两者**必须共用一份真源**，否则面板与下拉互相覆盖
        //   （并存期最容易出的 bug）。所以真源统一成 `_profileKeys`，`MainProfileKey` / `SubProfileKey`
        //   退化成**派生只读镜像**（只给下拉显示），不再单独存储。
        //
        // 【顺序 = 优先级】列表顺序就是填充顺序，也是玩家在右栏用 ↑↓ 调的那个顺序。
        // 【上限】`Crafting.cs:583-611` 的 `num` 计算与 `GetStatDatas` 的线性搜（`CraftingTemplate.cs:81-103`）
        //   都会随用法数变慢，属性面板也会被撑高 ⇒ 6 条是"够玩且不卡"的折中。
        //
        // ⚠️⚠️ **默认值必须与旧版（B7 及以前）一致**：旧版是两个字段初始化器
        //   `_mainProfileKey = "oh_sword"` + `_subProfileKey = "th_sword"`。B8 第一版把列表建成**空**，
        //   结果读档时走进 `BuildProfileChosenIds` 的兜底分支 —— 日志实测（2026-10-20 22:21 pid 6880）：
        //   `档案选择为空（列表与特性都空）⇒ 退回「单手（剑）」`，**每把武器都退化成单用法**。
        //   那是行为退化、不是设计 ⇒ 初始化器必须带默认两条。
        private const string DefaultMainProfileKey = "oh_sword";
        private const string DefaultSubProfileKey = "th_sword";

        private static readonly List<string> _profileKeys =
            new List<string> { DefaultMainProfileKey, DefaultSubProfileKey };

        // ══════════ 【B16】总数上限 16（维护者定案：「属性限制直接打开，随意组合即可」） ══════════
        //   不再要求一主一副；列表顺序即优先级，任意 1~16 条。
        //   ⚠️ B16 起特性上限 3（全部），总数上限 16（全部档案）。
        private const int MaxProfileKeysConst = 16;

        /// <summary>
        /// 【B16】特性（骑枪冲刺 / 架矛 / 长枪）最多几条 —— 3 = 全部。
        /// 维护者定案：「属性限制直接打开，随意组合即可」。
        /// </summary>
        private const int MaxTraitCountConst = 3;

        // ══════════════════════ B8：两个可独立勾选的 WeaponFlags ══════════════════════
        //
        // 【为什么是"额外位"而不是写进描述符】描述符（种类 × 档案 × 握法）是**共享**的，
        //   而这两个勾选是**玩家的选择** ⇒ 写进描述符 id 会让 612 行再翻 4 倍；
        //   改由 `HybridForgeModItemUsagePatch.InitPostfix` 在生成组件时并进
        //   `WeaponComponentData.WeaponFlags`（**公开字段**，`WeaponComponentData.cs:19`）。
        private static string _traitProfileKey;       // null / 空 = 不要特性
        private static int _gripIndex;

        // ══════════════════════ 7 个可独立勾选的特性 ══════════════════════
        //
        // 分两层：前 5 个是 WeaponFlags（组件级，ItemUsagePatch 并进 WeaponComponentData.WeaponFlags）；
        //   后 2 个是 ItemFlags（整把武器，ThrownTypePatch 在 GenerateItem Postfix 里反射写）。
        // ⚠️ 只能是**加法**：WeaponFlags 是 OR 上去的，profile 表里原生带的特性取消不掉。
        internal static readonly string[] FeatureKeys =
        {
            "bonus_shield", "knockdown", "dismount", "hook", "crush",
            "civilian", "stealth"
        };

        /// <summary>面板上显示的名字（带括号说明效果；括号文案压到 8 字以内，两列每列只有 208 px）</summary>
        internal static readonly string[] FeatureNames =
        {
            "破盾（对盾伤害*2）", "击倒（可击倒敌人）", "击落（刺击落马）", "击落（挥击落马）", "破防（原版上劈概率）",
            "民用（可进城）", "隐蔽（潜行）"
        };

        /// <summary>摘要框用的短名（不带括号，一行放得下）</summary>
        /// <summary>摘要框用的短名（两个「击落」靠后缀区分：刺=刺击、挥=挥击）</summary>
        internal static readonly string[] FeatureShortNames =
        {
            "破盾", "击倒", "击落刺", "击落挥", "破防",
            "民用", "隐蔽"
        };

        private static readonly bool[] _featureOn = new bool[7];

        internal static bool GetFeature(string key)
        {
            int i = IndexOfFeature(key);
            return i >= 0 && _featureOn[i];
        }

        internal static void SetFeature(string key, bool on)
        {
            int i = IndexOfFeature(key);
            if (i < 0) return;
            if (_featureOn[i] != on)
            {
                _featureOn[i] = on;
                HybridForgeModDebug.Info("UsageMatrix", "特性「" + FeatureNames[i] + "」→ " + (on ? "开" : "关"));
            }
        }

        private static int IndexOfFeature(string key)
        {
            if (string.IsNullOrEmpty(key)) return -1;
            for (int i = 0; i < FeatureKeys.Length; i++)
            {
                if (string.Equals(FeatureKeys[i], key, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        /// <summary>当前勾选的物品级 flags（民用 / 隐蔽）；0 = 不覆盖刀身原有的</summary>
        internal static ItemFlags ExtraItemFlags
        {
            get
            {
                ItemFlags flags = (ItemFlags)0;
                if (GetFeature("civilian")) flags |= ItemFlags.Civilian;
                if (GetFeature("stealth")) flags |= ItemFlags.Stealth;
                return flags;
            }
        }

        internal static bool ProfileMode { get { return _profileMode; } }

        /// <summary>当前已选用法（**只读镜像**；顺序 = 优先级）</summary>
        internal static IList<string> SelectedProfileKeys
        {
            get { return _profileKeys.AsReadOnly(); }
        }

        /// <summary>
        /// 投掷武器一次锻造几根（1~8）。0/1 = 不覆盖原生行为。
        /// 由面板「锻造数量」写；实际产出在 `HybridForgeModCraftCountPatch` 的 Postfix 里。
        /// </summary>
        private static int _craftCount = 1;

        internal static int CraftCount
        {
            get { return _craftCount; }
        }

        /// <summary>设置锻造数量（夹到 1~8；面板只提供 1/2/3/4/6/8）</summary>
        internal static void SetCraftCount(int count)
        {
            if (count < 1) count = 1;
            if (count > 8) count = 8;
            if (_craftCount != count)
            {
                _craftCount = count;
                HybridForgeModDebug.Info("UsageMatrix", "锻造数量 = " + count + " 根");
            }
        }

        internal static int MaxProfileKeys
        {
            get { return MaxProfileKeysConst; }
        }

        /// <summary>【B11】特性最多几条（面板据此把勾满之后的其余特性置灰）</summary>
        internal static int MaxTraitCount
        {
            get { return MaxTraitCountConst; }
        }

        // ══════════ 【B13】挂载位置（玩家自选，与武器类型**完全解耦**） ══════════
        //
        // 维护者 2026-10-28：「我们目前的应该是完全解耦，就是说纯自定义位置，不管类型」。
        // ⇒ **不再按 `WeaponClass` 自动查表**（B11 那版做错了），改成玩家在面板里选，选择跟着每把武器存。
        //
        // 0 = 不指定（保持模板默认，**不猜**）｜1 = 左腰｜2 = 右腰｜3 = 背上
        // ⚠️ `item_holsters` 是 **4 个槽位**（对应 4 个武器栏）⇒ 每个模式给 4 个原生 holster 名。
        // ⚠️ 下面这些名字**逐字抄** `Native\ModuleData\crafting_templates.xml`（2026-10-28 实读），不自己编。
        private static int _holsterMode;

        internal static readonly string[] HolsterModeNames = new string[]
        {
            "不指定（原版默认）", "左腰", "右腰", "背上"
        };

        private static readonly string[][] HolsterModeSlots = new string[][]
        {
            null,                                                                              // 不指定 ⇒ 一个字节都不动
            new string[] { "sword_left_hip", "sword_left_hip_2", "sword_left_hip_3", "sword_back" },
            new string[] { "axe_right_hip", "axe_right_hip_2", "mace_right_hip", "axe_back" },
            new string[] { "sword_back", "sword_back_2", "sword_back_3", "sword_back_4" },
        };

        /// <summary>当前面板选中的挂载位置（0 不指定 / 1 左腰 / 2 右腰 / 3 背上）</summary>
        internal static int HolsterMode
        {
            get { return _holsterMode; }
            set { _holsterMode = (value < 0 || value >= HolsterModeNames.Length) ? 0 : value; }
        }

        internal static int HolsterModeCount
        {
            get { return HolsterModeNames.Length; }
        }

        /// <summary>该模式要写的 4 个 holster 名；**null = 不指定**（调用方必须原样不动）</summary>
        internal static string[] HolsterSlotsFor(int mode)
        {
            if (mode < 0 || mode >= HolsterModeSlots.Length)
            {
                return null;
            }
            return HolsterModeSlots[mode];
        }

        /// <summary>模式的显示名（日志/面板用）</summary>
        internal static string HolsterModeName(int mode)
        {
            if (mode < 0 || mode >= HolsterModeNames.Length)
            {
                return HolsterModeNames[0];
            }
            return HolsterModeNames[mode];
        }

        /// <summary>
        /// 【B11】这个档案键是不是「特性」（骑枪冲刺 / 架矛 / 长枪）。
        /// ⚠️ 判据走档案表的 `IsTrait`，**不按 key 前缀猜**（`couch`/`bracing` 之外的特性以后可能加）。
        /// </summary>
        internal static bool IsTraitKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            HybridForgeModProfileTable.Profile p;
            return HybridForgeModProfileTable.TryGet(key, out p) && p != null && p.IsTrait;
        }

        /// <summary>「主用法」= 列表第一条（兼容窄条下拉的显示）</summary>
        internal static string MainProfileKey
        {
            get { return _profileKeys.Count > 0 ? _profileKeys[0] : null; }
        }

        /// <summary>「副用法」= 列表第二条（兼容窄条下拉；面板多选时只代表第 2 条）</summary>
        internal static string SubProfileKey
        {
            get { return _profileKeys.Count > 1 ? _profileKeys[1] : null; }
        }

        internal static string TraitProfileKey { get { return _traitProfileKey; } }
        internal static int GripIndex { get { return _gripIndex; } }


        /// <summary>两个额外 flags 合并后的位（给 `InitPostfix` 用；0 = 不额外加）</summary>
        internal static WeaponFlags ExtraWeaponFlags
        {
            get
            {
                WeaponFlags flags = (WeaponFlags)0;
                // 5 个武器特性（面板「特性」区勾的）
                if (GetFeature("bonus_shield")) flags |= WeaponFlags.BonusAgainstShield;
                if (GetFeature("knockdown")) flags |= WeaponFlags.CanKnockDown;
                if (GetFeature("dismount")) flags |= WeaponFlags.CanDismount;
                if (GetFeature("hook")) flags |= WeaponFlags.CanHook;
                if (GetFeature("crush")) flags |= WeaponFlags.CanCrushThrough;
                return flags;
            }
        }

        internal static IReadOnlyList<WeaponClass> Classes
        {
            get { return _classes; }
        }

        internal static int SelectedClassIndex
        {
            get { return _selectedClassIndex; }
        }

        internal static int SelectedComboIndex
        {
            get { return _selectedComboIndex; }
        }

        /// <summary>
        /// 扫描一遍游戏数据：收集 class 全集（`_allClasses`）与三个「用法样板」。
        /// 只读表、不调 GetObject，随时可以重复调用（幂等）。
        /// </summary>
        internal static void Scan()
        {
            // ⚠️ 只清 `_allClasses`；`_classes` 是声明好的 3 个混锻类型，不参与扫描
            _allClasses.Clear();

            MBReadOnlyList<CraftingTemplate> templates = CraftingTemplate.All;
            if (templates == null)
            {
                return;
            }

            List<WeaponDescription> allDescriptions = new List<WeaponDescription>();
            for (int i = 0; i < templates.Count; i++)
            {
                CraftingTemplate template = templates[i];
                if (template == null || template.WeaponDescriptions == null)
                {
                    continue;
                }
                for (int j = 0; j < template.WeaponDescriptions.Length; j++)
                {
                    WeaponDescription description = template.WeaponDescriptions[j];
                    if (description != null && !allDescriptions.Contains(description))
                    {
                        allDescriptions.Add(description);
                    }
                }
            }

            // ---- ⓪ 「投掷类 ↔ 近战类」配对表：从**原生投掷模板**里读出来（读取式）----
            //   原生的做法就是"一个投掷模板里同时挂投掷用法与近战用法"：
            //     ThrowingAxe   = ThrowingAxe   + OneHandedAxe
            //     ThrowingKnife = ThrowingKnife + Dagger
            //     Javelin       = Javelin       + OneHandedPolearm_JavelinAlternative（class = OneHandedPolearm）
            //   ⇒ X 键能在这两个 usage 之间切，**正因为它们的 WeaponClass 不同**。
            //   ⚠️ 这就是"投掷类不能当种类用"的根因：拿投掷类去生成近战用法 ⇒ 两个 usage 的 class
            //      都是投掷类 ⇒ `Crafting.cs:135` 判定两条都走投掷分支 ⇒ 挥砍伤害被设成 0 ⇒ 砍不了。
            BuildThrowingPairs(templates);

            // ---- ① 只收 `_allClasses`（**全部**真实出现过的 weapon_class，含投掷类）----
            //   ⚠️⚠️ 矩阵必须覆盖**历史上所有可能被写进存档的 id**：武器存的是
            //      `WeaponComponentData.WeaponDescriptionId`，读档重建时要在模板的 `WeaponDescriptions`
            //      里按 id 找下标（找不到 ⇒ `_statDataValues[-1]` 崩，或者重建失败 ⇒ 武器被
            //      `DefaultItems.Trash` 顶替）。曾经把投掷类从矩阵里一起删掉 ⇒ 旧存档的
            //      `hybridforge_gen_ThrowingAxe_*` 全部消失 ⇒ 读档时报 `is not a valid valid anymore.`。
            //   ⚠️ `_classes`（3 个混锻类型）是声明好的常量集合，不从这里读 —— 见字段注释。
            for (int i = 0; i < allDescriptions.Count; i++)
            {
                WeaponClass weaponClass = allDescriptions[i].WeaponClass;
                if (weaponClass == WeaponClass.Undefined || _allClasses.Contains(weaponClass))
                {
                    continue;
                }
                _allClasses.Add(weaponClass);
            }

            // ---- ② 三个用法样板：按 features 里的 token 认，谁先出现用谁 ----
            for (int i = 0; i < 3; i++)
            {
                _unitSamples[i] = null;
            }
            for (int i = 0; i < allDescriptions.Count; i++)
            {
                WeaponDescription description = allDescriptions[i];
                string features = description.ItemUsageFeatures ?? string.Empty;

                int unit = -1;
                if (HasToken(features, "throwing"))
                {
                    unit = 2;
                }
                else if (HasToken(features, "twohanded"))
                {
                    unit = 1;
                }
                else if (HasToken(features, "onehanded"))
                {
                    unit = 0;
                }

                if (unit >= 0 && _unitSamples[unit] == null)
                {
                    _unitSamples[unit] = description;
                }
            }

            HybridForgeModDebug.Info("UsageMatrix", "混锻类型 " + _classes.Count + " 个（"
                + string.Join("、", BuildClassNames()) + "）；数据里 class " + _allClasses.Count
                + " 个（矩阵覆盖旧 id 用）；用法样板 单手=" + SampleName(0)
                + " / 双手=" + SampleName(1) + " / 投掷=" + SampleName(2));
        }

        // ---------- 「投掷类 ↔ 近战类」配对表（全部从原生数据读，不写死） ----------

        /// <summary>投掷类 → 它的近战搭档（来自原生投掷模板：ThrowingAxe ↔ OneHandedAxe 之类）</summary>
        private static readonly Dictionary<WeaponClass, WeaponClass> _throwingToMelee =
            new Dictionary<WeaponClass, WeaponClass>();

        /// <summary>近战类 → 它的投掷搭档（上表的反查）</summary>
        private static readonly Dictionary<WeaponClass, WeaponClass> _meleeToThrowing =
            new Dictionary<WeaponClass, WeaponClass>();

        /// <summary>所有投掷类（按在原生数据里首次出现的顺序）</summary>
        private static readonly List<WeaponClass> _throwingClasses = new List<WeaponClass>();

        /// <summary>
        /// 扫原生模板建配对表。判据只有一条：**同一条 description 的 `item_usage_features` 里有没有
        /// `throwing` token** —— 有就是投掷用法、没有就是近战用法。
        /// ⚠️ 扫两遍：第一遍只认 `item_type == Thrown` 的模板（**权威配对**，如 `ThrowingAxe` 模板），
        ///    第二遍扫其它模板补充（如 `TwoHandedPolearm` 模板里那个 `TwoHandedPolearm_Thrown`）。
        ///    已存在的键**不覆盖** ⇒ 权威配对优先。
        /// </summary>
        private static void BuildThrowingPairs(MBReadOnlyList<CraftingTemplate> templates)
        {
            _throwingToMelee.Clear();
            _meleeToThrowing.Clear();
            _throwingClasses.Clear();

            if (templates == null)
            {
                return;
            }

            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < templates.Count; i++)
                {
                    CraftingTemplate template = templates[i];
                    if (template == null || template.WeaponDescriptions == null)
                    {
                        continue;
                    }

                    // pass 0 = 只扫 Thrown 模板；pass 1 = 只扫其余模板
                    if ((pass == 0) != (template.ItemType == ItemObject.ItemTypeEnum.Thrown))
                    {
                        continue;
                    }

                    WeaponClass throwing = WeaponClass.Undefined;
                    List<WeaponClass> melee = new List<WeaponClass>();
                    for (int j = 0; j < template.WeaponDescriptions.Length; j++)
                    {
                        WeaponDescription description = template.WeaponDescriptions[j];
                        if (description == null || description.WeaponClass == WeaponClass.Undefined)
                        {
                            continue;
                        }
                        if (HasToken(description.ItemUsageFeatures ?? string.Empty, "throwing"))
                        {
                            if (throwing == WeaponClass.Undefined)
                            {
                                throwing = description.WeaponClass;
                            }
                        }
                        else if (!melee.Contains(description.WeaponClass))
                        {
                            melee.Add(description.WeaponClass);
                        }
                    }

                    if (throwing == WeaponClass.Undefined || melee.Count == 0)
                    {
                        continue;
                    }

                    if (!_throwingClasses.Contains(throwing))
                    {
                        _throwingClasses.Add(throwing);
                    }
                    if (!_throwingToMelee.ContainsKey(throwing))
                    {
                        _throwingToMelee[throwing] = melee[0];
                    }
                    for (int k = 0; k < melee.Count; k++)
                    {
                        if (_meleeToThrowing.ContainsKey(melee[k]))
                        {
                            continue;
                        }
                        // ⚠️⚠️ **第二遍（pass 1）只允许"基名同族"的映射**（2026-10-06 修正）：
                        //    第二遍扫的是**非 Thrown 模板**，原意是补 `TwoHandedPolearm_Thrown` 那种；
                        //    但它会把该模板里**所有**近战类一股脑塞给同一个投掷类 ⇒ **污染**第一遍的权威配对。
                        //    实测污染（日志）：`TwoHandedAxe→ThrowingKnife`、`TwoHandedPolearm→ThrowingKnife`
                        //    （正确应为 `ThrowingAxe` / `Javelin`）。
                        //    ⇒ 第二遍只在"名字同族"时才写（`TwoHandedAxe` 的基名 `Axe` 对不上
                        //      `ThrowingKnife` 的 `Knife` ⇒ 跳过）；剩下的交给
                        //      `ResolveThrowingClass` 的**基名回退**去兜（它会命中 `OneHandedAxe→ThrowingAxe`）。
                        if (pass == 1
                            && StripHandedness(melee[k].ToString()) != StripHandedness(throwing.ToString()))
                        {
                            continue;
                        }
                        _meleeToThrowing[melee[k]] = throwing;
                    }
                }
            }

            StringBuilder pairs = new StringBuilder();
            foreach (KeyValuePair<WeaponClass, WeaponClass> pair in _meleeToThrowing)
            {
                if (pairs.Length > 0)
                {
                    pairs.Append("、");
                }
                pairs.Append(pair.Key).Append("→").Append(pair.Value);
            }
            HybridForgeModDebug.Info("UsageMatrix", "投掷配对表：" + _throwingClasses.Count + " 个投掷类（"
                + string.Join("、", _throwingClasses.ConvertAll(c => c.ToString()).ToArray())
                + "）；近战→投掷 " + _meleeToThrowing.Count + " 组（" + pairs.ToString() + "）");
        }

        private static bool IsThrowingClass(WeaponClass weaponClass)
        {
            return _throwingToMelee.ContainsKey(weaponClass);
        }

        /// <summary>
        /// 把"玩家选的种类"翻成**投掷单元**该用的 class。
        /// ⚠️ 顺序：① 本身就是投掷类 ⇒ 自己；② 配对表直接有 ⇒ 用它；
        ///   ③ 按"去掉 OneHanded/TwoHanded 前缀的基名"找同家族 ⇒ 用那一家的投掷搭档；
        ///   ④ 都没有 ⇒ 退到第一个投掷类并**打一行 Warn**（原生确实没给这个家族配投掷）。
        /// </summary>
        private static WeaponClass ResolveThrowingClass(WeaponClass meleeClass)
        {
            if (IsThrowingClass(meleeClass))
            {
                return meleeClass;
            }

            WeaponClass direct;
            if (_meleeToThrowing.TryGetValue(meleeClass, out direct))
            {
                return direct;
            }

            string baseName = StripHandedness(meleeClass.ToString());
            foreach (KeyValuePair<WeaponClass, WeaponClass> pair in _meleeToThrowing)
            {
                if (StripHandedness(pair.Key.ToString()) == baseName)
                {
                    return pair.Value;
                }
            }

            if (_throwingClasses.Count > 0)
            {
                // ⚠️ 每个种类只提示**一次**（2026-10-20 真机日志里这条被刷了十几遍：`ApplyToTemplate` 会被反复调用）
                if (_throwingFallbackWarned.Add(meleeClass.ToString()))
                {
                    HybridForgeModDebug.Warn("UsageMatrix", "原生没给 " + meleeClass + " 配投掷搭档，"
                        + "投掷用法退到 " + _throwingClasses[0] + "（最近似，非原生对应）");
                }
                return _throwingClasses[0];
            }

            return meleeClass;
        }

        /// <summary>「投掷搭档退到兜底」这条 WARN 的去重集合（每个种类只提示一次）</summary>
        private static readonly HashSet<string> _throwingFallbackWarned = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>去掉手数前缀，用来找"同家族"（OneHandedAxe / TwoHandedAxe ⇒ Axe）</summary>
        private static string StripHandedness(string name)
        {
            if (name.StartsWith("OneHanded", StringComparison.Ordinal))
            {
                return name.Substring("OneHanded".Length);
            }
            if (name.StartsWith("TwoHanded", StringComparison.Ordinal))
            {
                return name.Substring("TwoHanded".Length);
            }
            if (name.StartsWith("Throwing", StringComparison.Ordinal))
            {
                return name.Substring("Throwing".Length);
            }
            return name;
        }

        private static string[] BuildClassNames()
        {
            string[] names = new string[_classes.Count];
            for (int i = 0; i < _classes.Count; i++)
            {
                names[i] = _classes[i].ToString();
            }
            return names;
        }

        private static string SampleName(int unit)
        {
            WeaponDescription sample = _unitSamples[unit];
            return (sample != null) ? sample.StringId : "缺失";
        }

        // ══════════════════════ 【B15】类型推导 ══════════════════════
        //
        // 维护者 2026-10-30：「武器类型就直接新造一个混锻，不管原生武器类型了，配件全通用，
        //   然后使用方法自选」「9 个 description 可以收敛到 4 个（单手 / 双手 / 长杆 / 投掷）」
        //   「就按剑类统一吧」。
        // ⇒ 面板不再有「种类」单选：每个用法档案按**自己的分组**落到 3 个 class 之一；
        //    整把武器的"类型"（日志 / 旧矩阵）取**主用法**的分组。

        /// <summary>
        /// 档案分组 → 武器 class（B15 的唯一映射表；⛔ 别再让玩家选 class）。
        /// 特性（骑枪冲刺 / 架矛 / 长枪）都是长杆动作 ⇒ 一律 TwoHandedPolearm。
        /// 投掷分组不返回（要按投掷配对表翻），由 `ClassForProfile` 处理。
        /// </summary>
        private static WeaponClass ClassForGroup(string group)
        {
            if (group == "单手") return WeaponClass.OneHandedSword;
            if (group == "双手") return WeaponClass.TwoHandedSword;
            if (group == "长杆" || group == "特性") return WeaponClass.TwoHandedPolearm;
            return WeaponClass.Undefined;
        }

        /// <summary>某条档案的描述符该用哪个 class（投掷按原生配对翻成投掷类）</summary>
        private static WeaponClass ClassForProfile(HybridForgeModProfileTable.Profile profile, WeaponClass baseClass)
        {
            if (profile == null) return baseClass;
            // 档案自己点名了 class（投掷三条各对应一套数值）⇒ 以它为准
            if (profile.ExplicitClass != WeaponClass.Undefined) return profile.ExplicitClass;
            WeaponClass mapped = ClassForGroup(profile.Group);
            if (mapped != WeaponClass.Undefined) return mapped;
            if (profile.UsageIdCandidates != null)
            {
                // ⚠️ 原生判"是不是投掷武器"是**硬编码按 WeaponClass** 的（`Crafting.cs:135`）
                //    ⇒ 投掷描述符必须换成投掷类，否则没有弹药 / 精度。
                // 【B15】3 类合并后按主用法类型配对（原生配对表只认 9 个旧类，直接查会落到兜底 Warn）：
                //   长杆 → Javelin（投矛）；单手 / 双手 → ThrowingKnife（飞刀，最接近"剑"的投掷物）。
                return (baseClass == WeaponClass.TwoHandedPolearm)
                    ? WeaponClass.Javelin
                    : WeaponClass.ThrowingKnife;
            }
            return baseClass == WeaponClass.Undefined ? WeaponClass.OneHandedSword : baseClass;
        }

        /// <summary>日志用的类型显示名（3 个混锻类型给中文，其它回落到枚举名）</summary>
        private static string ClassDisplayName(WeaponClass weaponClass)
        {
            switch (weaponClass)
            {
                case WeaponClass.OneHandedSword: return "单手";
                case WeaponClass.TwoHandedSword: return "双手";
                case WeaponClass.TwoHandedPolearm: return "长杆";
                default: return weaponClass.ToString();
            }
        }

        /// <summary>
        /// 【B16】「参考类」= 列表里**第一条非投掷用法**所在的分组（单手 / 双手 / 长杆）。
        /// 只服务两件事：① 投掷描述符的配对（单手/双手 → 飞刀，长杆 → 标枪）；② 日志。
        /// 物品的"类型"由模板定死，**不再由这里推导** —— 维护者定案。
        /// 特性不参与；只有投掷时退回 OneHandedSword（投掷配对落到 ThrowingKnife）。
        /// </summary>
        private static int DeriveReferenceClassIndex(IList<string> keys)
        {
            WeaponClass derived = WeaponClass.Undefined;
            if (keys != null)
            {
                for (int i = 0; i < keys.Count; i++)
                {
                    HybridForgeModProfileTable.Profile profile;
                    if (!HybridForgeModProfileTable.TryGet(keys[i], out profile) || profile == null)
                    {
                        continue;
                    }
                    if (profile.IsTrait)
                    {
                        continue;
                    }
                    WeaponClass mapped = ClassForGroup(profile.Group);
                    if (mapped != WeaponClass.Undefined)
                    {
                        derived = mapped;
                        break;
                    }
                }
            }
            if (derived == WeaponClass.Undefined)
            {
                derived = WeaponClass.OneHandedSword;
            }

            int index = _classes.IndexOf(derived);
            if (index >= 0)
            {
                return index;
            }
            // 理论上到不了（3 个类型是声明好的）；真到了要能看见，不静默用 0
            HybridForgeModDebug.Warn("UsageMatrix", "推导出的类型 " + derived
                + " 不在 3 个混锻类型里 ⇒ 退回 " + _classes[0]);
            return 0;
        }

        private static bool HasToken(string features, string token)
        {
            if (string.IsNullOrEmpty(features))
            {
                return false;
            }
            string[] parts = features.Split(':');
            for (int i = 0; i < parts.Length; i++)
            {
                if (string.Equals(parts[i], token, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 把「当前选择」应用到模板上：设置 WeaponDescriptions 与 _statDataValues（**必须成对**）。
        /// ⚠️ `_statDataValues` 是 `CraftingTemplate.cs:206` 按 `WeaponDescriptions.Length` 建的，
        ///    只改前者不改后者 ⇒ `GetStatDatas` 越界 / 空引用。
        /// ⇒ 做法：先把新数组全部准备好，再一次性替换两个字段。
        /// </summary>
        /// <summary>
        /// 供 UI（铁匠铺里的两个下拉框）调用的入口：设定「种类 + 用法」并立即应用到模板。
        /// ⚠️ 索引越界一律夹紧到 0，绝不抛异常给 UI。
        /// </summary>
        internal static bool ApplySelectionByIndex(int classIndex, int comboIndex)
        {
            if (_classes.Count == 0)
            {
                HybridForgeModDebug.Warn("UsageMatrix", "混锻类型表为空，选择无法应用（XML 可能还没加载好）");
                return false;
            }

            if (classIndex < 0 || classIndex >= _classes.Count)
            {
                classIndex = 0;
            }
            if (comboIndex < 0 || comboIndex >= Combos.Length)
            {
                comboIndex = 0;
            }

            _selectedClassIndex = classIndex;
            _selectedComboIndex = comboIndex;

            return ApplyToAllOurTemplates("选择未应用");
        }

        // ══════════════════════ B3：档案模式的选择入口 ══════════════════════

        /// <summary>档案行的描述符 id —— 与 `GetOrCreateProfile` 里算 id 的规则**必须逐字一致**</summary>
        internal static string ProfileDescriptorId(WeaponClass weaponClass, string profileKey, int grip)
        {
            return GeneratedIdPrefix + MakeToken(weaponClass.ToString()) + "_" + profileKey
                + HybridForgeModProfileTable.GripToken(grip);
        }

        /// <summary>按当前已选用法（1~N 条）+ 握法算出"要填满清单"的描述符 id 集合</summary>
        private static HashSet<string> BuildProfileChosenIds(WeaponClass weaponClass)
        {
            var ids = new HashSet<string>();
            for (int i = 0; i < _profileKeys.Count; i++)
            {
                AddProfileId(ids, weaponClass, _profileKeys[i]);
            }
            // 特性下拉的单选镜像（面板多选时特性已经在列表里，`HashSet` 去重不会重复计）
            AddProfileId(ids, weaponClass, _traitProfileKey);
            if (ids.Count == 0)
            {
                // 防御：一条都没选 ⇒ 退回「单手（剑）」，绝不产出"一条用法都没有"的武器
                HybridForgeModDebug.Warn("UsageMatrix", "档案选择为空（列表与特性都空）⇒ 退回「单手（剑）」");
                AddProfileId(ids, weaponClass, "oh_sword");
            }
            return ids;
        }

        /// <summary>
        /// 与 <see cref="BuildProfileChosenIds"/> **选中的东西完全一样**，但**保留玩家勾选顺序**。
        /// 用途：把选中项按顺序排到模板描述符数组最前面 —— 组件顺序 = 数组顺序
        /// （`Crafting` 按 `template.WeaponDescriptions` 顺序逐个生成 WeaponComponent），
        /// 不排的话「主用法」永远等于矩阵里最靠前的那条，而不是玩家列表的第一条。
        /// </summary>
        private static List<string> BuildProfileChosenIdList(WeaponClass weaponClass)
        {
            var ids = new List<string>();
            for (int i = 0; i < _profileKeys.Count; i++)
            {
                AddProfileIdOrdered(ids, weaponClass, _profileKeys[i]);
            }
            AddProfileIdOrdered(ids, weaponClass, _traitProfileKey);
            if (ids.Count == 0)
            {
                AddProfileIdOrdered(ids, weaponClass, "oh_sword");
            }
            return ids;
        }

        private static void AddProfileIdOrdered(List<string> ids, WeaponClass baseClass, string key)
        {
            if (ids == null || string.IsNullOrEmpty(key)) return;
            HybridForgeModProfileTable.Profile profile;
            if (!HybridForgeModProfileTable.TryGet(key, out profile) || profile == null) return;
            WeaponClass profileClass = ClassForProfile(profile, baseClass);
            WeaponDescription description = GetOrCreateProfile(profileClass, profile, _gripIndex);
            if (description != null && !ids.Contains(description.StringId))
            {
                ids.Add(description.StringId);
            }
        }

        private static void AddProfileId(HashSet<string> ids, WeaponClass baseClass, string key)
        {
            if (ids == null || string.IsNullOrEmpty(key)) return;
            HybridForgeModProfileTable.Profile profile;
            if (!HybridForgeModProfileTable.TryGet(key, out profile) || profile == null) return;
            // 【B15】每条档案的 class 由**它自己的分组**决定（不再由全局"种类"决定）：
            //   单手档 → OneHandedSword、双手档 → TwoHandedSword、长杆/特性 → TwoHandedPolearm
            //   ⇒ 同一把武器可以同时挂"单手（剑）"和"双手（斧）"，各吃各的熟练度。
            WeaponClass profileClass = ClassForProfile(profile, baseClass);
            WeaponDescription description = GetOrCreateProfile(profileClass, profile, _gripIndex);
            if (description != null) ids.Add(description.StringId);
        }

        /// <summary>
        /// 供 UI（铁匠铺的「主用法 / 副用法 / 特性 / 握法」四个下拉）调用的入口。
        /// ⚠️ 索引一律夹紧、绝不抛给 UI；`subIdx / traitIdx` 的 **0 = 不选**（其余从 1 起）。
        /// </summary>
        internal static bool ApplyProfileSelection(int classIndex, int mainIdx, int subIdx, int traitIdx, int gripIdx)
        {
            if (_classes.Count == 0)
            {
                HybridForgeModDebug.Warn("UsageMatrix", "混锻类型表为空，档案选择无法应用（XML 可能还没加载好）");
                return false;
            }
            if (classIndex < 0 || classIndex >= _classes.Count) classIndex = 0;

            var mains = HybridForgeModProfileTable.Mains;
            var traits = HybridForgeModProfileTable.Traits;
            if (mainIdx < 0 || mainIdx >= mains.Length) mainIdx = 0;

            HybridForgeModProfileTable.Profile sub = null;
            if (subIdx > 0 && subIdx <= mains.Length) sub = mains[subIdx - 1];

            HybridForgeModProfileTable.Profile trait = null;
            if (traitIdx > 0 && traitIdx <= traits.Length) trait = traits[traitIdx - 1];

            // 下行「主 + 副 (+ 特性)」折成 B8 的列表，交给**唯一真源**入口（面板看到的就是这份）
            var keys = new List<string>();
            keys.Add(mains[mainIdx].Key);
            if (sub != null) keys.Add(sub.Key);
            if (trait != null) keys.Add(trait.Key);

            return ApplyProfileKeys(classIndex, keys, gripIdx);
        }

        /// <summary>
        /// 【B8】面板入口：整份「已选用法」列表（1~N 条，**顺序 = 优先级**）替换进来。
        /// ⚠️ 这是**唯一真源写入口** —— 窄条下拉的 `ApplyProfileSelection` 也折成列表调这里，
        ///    否则并存期面板与下拉会各存一份、互相覆盖。
        /// ⚠️ 索引/内容一律夹紧并去重；**绝不抛给 UI**。
        /// </summary>
        internal static bool ApplyProfileKeys(int classIndex, IList<string> keys, int gripIdx)
        {
            // ⚠️ `classIndex` 是 B15 之前"玩家选种类"的入参，**已废弃**：
            //    保留签名只是为了让窄条下拉 / 配方的旧调用点不必一起改 —— 真正的类型由用法列表推导。
            if (_classes.Count == 0)
            {
                HybridForgeModDebug.Warn("UsageMatrix", "混锻类型表为空，档案选择无法应用（XML 可能还没加载好）");
                return false;
            }
            if (gripIdx < 0 || gripIdx >= HybridForgeModProfileTable.GripVariantCount) gripIdx = 0;

            // 规范化：去空、去重、只留认识的键、夹到上限
            var normalized = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (keys != null)
            {
                for (int i = 0; i < keys.Count; i++)
                {
                    string key = keys[i];
                    if (string.IsNullOrEmpty(key) || seen.Contains(key))
                    {
                        continue;
                    }
                    HybridForgeModProfileTable.Profile probe;
                    if (!HybridForgeModProfileTable.TryGet(key, out probe) || probe == null)
                    {
                        HybridForgeModDebug.Warn("UsageMatrix", "忽略不认识的档案键：" + key);
                        continue;
                    }
                    if (normalized.Count >= MaxProfileKeysConst)
                    {
                        HybridForgeModDebug.Warn("UsageMatrix", "已选超过上限 " + MaxProfileKeysConst + " 条，忽略：" + key);
                        continue;
                    }
                    seen.Add(key);
                    normalized.Add(key);
                }
            }
            if (normalized.Count == 0)
            {
                HybridForgeModDebug.Warn("UsageMatrix", "已选用法为空 ⇒ 兜底「单手（剑）+ 双手（剑）」（绝不产出没有用法的武器）");
                normalized.Add("oh_sword");
                normalized.Add("th_sword");
            }

            // 【B11 修2】「一主一副」是**目标**，不是编辑闸 —— 允许临时只有 1 条（玩家正在改配置时必然经过），
            //   否则「满了不能勾、又不能删」会形成死锁（2026-10-28 真机日志实证：连刷 5 条「不能删」）。
            //   ⚠️ 只有 1 条时仍**照常应用**，但打 Warn 让日志能看出成品只有一种用法。
            if (normalized.Count < 2)
            {
                HybridForgeModDebug.Warn("UsageMatrix", "已选用法只有 " + normalized.Count
                    + " 条（建议「1 主 + 1 副」）⇒ 仍按当前选择应用，但成品只会有一种用法");
            }

            // 【B16】不再约束「主用法必须非特性 / 特性上限 / 全特性拒绝」——
            //   维护者定案：「随意组合即可，只做到不崩溃、不报错」。
            //   列表顺序原样保留；空列表由上面兜底；全特性也允许（可能打不出主动攻击，属玩家层面）。
            var finalKeys = new List<string>(normalized);

            // 【B48】⚠️ **被动用法不能作主用法**（维护者定案 A：自动挪位，不禁止勾选）。
            //   主用法 = `WeaponComponent.PrimaryWeapon` = `item.Weapons[0]`；被动用法集（`passive_usage`：
            //   骑枪冲刺 / 架矛）里没有一个可主动挥 / 刺的 usage ⇒ 主位是它时**武器拿不出来**（真机现象）。
            //   ⇒ 第 0 条是被动时，把**第一条非被动用法**交换到第 0 位，被动落到那个位置并打 `Always`；
            //     全是被动（例如只勾两条特性）**不拦** —— B16 的边界本就是"打不出主动攻击属预期"。
            if (finalKeys.Count > 1 && HybridForgeModProfileTable.IsPassiveUsageProfile(finalKeys[0]))
            {
                int promote = -1;
                for (int i = 1; i < finalKeys.Count; i++)
                {
                    if (!HybridForgeModProfileTable.IsPassiveUsageProfile(finalKeys[i]))
                    {
                        promote = i;
                        break;
                    }
                }
                if (promote > 0)
                {
                    string passiveKey = finalKeys[0];
                    finalKeys[0] = finalKeys[promote];
                    finalKeys[promote] = passiveKey;
                    HybridForgeModDebug.Always("UsageMatrix", "被动用法不能作主用法：「"
                        + ProfileDisplayName(passiveKey) + "」挪到第 " + (promote + 1) + " 条（"
                        + ProfileDisplayName(finalKeys[0]) + " 作主用法）");
                }
                else
                {
                    // 没有可替换的主动用法（玩家刻意全选特性）⇒ 保持原样，但日志必须能看出原因
                    HybridForgeModDebug.Warn("UsageMatrix", "已选 " + finalKeys.Count
                        + " 条全是被动用法（没有可主动挥 / 刺的用法）⇒ 主用法无从替换，成品打不出主动攻击");
                }
            }

            // 【B16】类型不再由主用法推导 —— 这里算的只是「参考类」：
            //   第一条非投掷用法所在分组，供投掷配对与日志使用；物品类型由模板定死。
            int derivedClassIndex = DeriveReferenceClassIndex(finalKeys);

            _profileMode = true;
            _selectedClassIndex = derivedClassIndex;
            _profileKeys.Clear();
            _profileKeys.AddRange(finalKeys);
            _gripIndex = gripIdx;

            // 特性镜像：列表里**第一个**特性档案（窄条下拉只有一格；其余特性只在面板里可见）
            _traitProfileKey = null;
            for (int i = 0; i < _profileKeys.Count; i++)
            {
                HybridForgeModProfileTable.Profile p;
                if (HybridForgeModProfileTable.TryGet(_profileKeys[i], out p) && p != null && p.IsTrait)
                {
                    _traitProfileKey = p.Key;
                    break;
                }
            }

            HybridForgeModDebug.Info("UsageMatrix", "档案选择已应用：参考类=" + ClassDisplayName(_classes[derivedClassIndex])
                + "（" + _classes[derivedClassIndex] + "）"
                + "｜用法(" + _profileKeys.Count + ")=" + JoinProfileKeys()
                + "｜握法=" + HybridForgeModProfileTable.GripNames[gripIdx]);

            return ApplyToAllOurTemplates("档案选择未应用");
        }

        /// <summary>
        /// 【B9】面板「重置」：回到**出厂默认** —— 单手（剑）+ 双手（剑）、握法 0、额外 flags 清零。
        /// ⚠️ 先清 flags 再应用列表：`ApplyProfileKeys` 会重建描述符并带上当前 flags 状态。
        /// ⚠️ 别改成"清空列表" —— 空列表会被本类兜底成单用法（等于行为退化）。
        /// </summary>
        internal static void ResetToDefault()
        {
            ApplyProfileKeys(SelectedClassIndex,
                new List<string> { DefaultMainProfileKey, DefaultSubProfileKey }, 0);
        }

        /// <summary>档案显示名（日志用；查不到就回退 key，绝不抛）</summary>
        private static string ProfileDisplayName(string key)
        {
            HybridForgeModProfileTable.Profile p;
            if (HybridForgeModProfileTable.TryGet(key, out p) && p != null)
            {
                return p.DisplayName;
            }
            return key;
        }

        private static string JoinProfileKeys()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _profileKeys.Count; i++)
            {
                if (i > 0) sb.Append(" + ");
                sb.Append(_profileKeys[i]);
            }
            return sb.ToString();
        }

        /// <summary>按 id 找到我们自己的模板（读表，不碰 GetObject）</summary>
        /// <summary>
        /// 把近战选择应用到**近战模板**（hybridforge_any）。
        /// ⚠️ v1.2.0 起还有第二个模板 hybridforge_ranged（远程混锻），它只有 2 个描述符、
        ///    走 HybridForgeModRangedState 的独立轻量路径（ApplyToTemplate），**有意不在此列** ——
        ///    别把 612 行近战矩阵套到远程模板上。
        /// </summary>
        private static bool ApplyToAllOurTemplates(string failNote)
        {
            string[] ids = new string[] { HybridForgeModPoolBuilder.TemplateId };
            bool ok = true;
            for (int i = 0; i < ids.Length; i++)
            {
                CraftingTemplate template = FindTemplateById(ids[i]);
                if (template == null)
                {
                    HybridForgeModDebug.Error("UsageMatrix", "找不到模板 " + ids[i] + "，" + failNote);
                    ok = false;
                    continue;
                }
                if (!ApplyToTemplate(template))
                {
                    ok = false;
                }
            }
            return ok;
        }

        private static CraftingTemplate FindTemplateById(string id)
        {
            MBReadOnlyList<CraftingTemplate> all = CraftingTemplate.All;
            if (all == null)
            {
                return null;
            }
            for (int i = 0; i < all.Count; i++)
            {
                CraftingTemplate candidate = all[i];
                if (candidate != null && candidate.StringId == id)
                {
                    return candidate;
                }
            }
            return null;
        }

        /// <summary>
        /// 把「当前选择」应用到模板上。
        ///
        /// ⚠️⚠️ 核心设计（2026-10-06 B-4 定稿，**别改回"只挂选中的那几个"**）：
        ///   模板的 `WeaponDescriptions` **永远挂全量**（class × 3 单元 + class × 16 档案 × 3 握法），
        ///   而"哪些用法能生成"改由**可用件清单**决定：
        ///     选中   ⇒ 清单 = 全量件 ⇒ `Crafting.cs:593` 命中 4 次 ⇒ `num=0` ⇒ 生成
        ///     未选中 ⇒ 清单 = **空表** ⇒ 命中 0 次 ⇒ `num=4` ⇒ 不生成
        ///
        ///   为什么不挂"选中的那几个"：`CraftingTemplate.GetStatDatas(id,…)`（`:100-103`）会做
        ///   `_statDataValues[GetIndexOfUsageDataWithId(id)]`，**找不到时下标就是 -1** ⇒ 越界崩。
        ///   武器把 `WeaponDescriptionId` 存进了存档 —— 玩家改过选择之后，旧武器那个 id
        ///   就不在"选中的那几个"里了 ⇒ 打开它 / 读档就可能崩。
        ///   挂全量之后任何历史 id 都找得到 ⇒ 这条路彻底安全；
        ///   而且数组长度恒定 ⇒ `_statDataValues` 只建一次，换选择不再碰模板字段。
        /// </summary>
        /// <summary>
        /// 把**两套表**一起补齐：① 描述符对象（`MBObjectManager`）② 用法显示名（`GameTextManager` 的变体）。
        ///
        /// ⚠️ 它们**各自独立**（不同的表、不同的管理器、不同的失效时机）⇒ 必须**各自判据、各自补**；
        ///   只补其中一个，就是"武器能造出来、列表里也看得到，但 tooltip 的用法一行是 ERROR"这种半死状态
        ///   （2026-10-07 实测：第二次读档中招的正是这一条）。
        /// </summary>
        private static void EnsureDescriptorsRegistered()
        {
            EnsureDescriptorsInObjectManager();
            EnsureUsageTextsRegistered();
        }

        /// <summary>
        /// 确保我们的描述符**仍在 `MBObjectManager` 的表里**（按 id 查得到）。
        ///
        /// 【为什么需要】物品栏 tooltip 里那一行"用法"要过 `CampaignUIHelper.IsItemUsageApplicable`
        ///   （`ItemMenuVM.cs:818-820`）：
        ///     `MBObjectManager.Instance.GetObject&lt;WeaponDescription&gt;(weapon.WeaponDescriptionId)`
        ///   取不到（或 `IsHiddenFromUI` 为真）就返回 false ⇒ **整行不显示**。
        ///   而 `IsHiddenFromUI` 是 auto-property（默认 false，`Deserialize` 里**从不赋值**）⇒ 它永远为假
        ///   ⇒ 唯一会造成"用法不显示"的，就是**按 id 查不到**。
        ///   我们的描述符是**运行期 `CreateObject` 注册**的；载入战役会把对象表重建 ⇒ 表里查不到，
        ///   而武器的用法照样在（走我们 `_generated` 缓存里的对象指针）⇒ tooltip 哑掉。
        ///
        /// ⚠️ **先查后注册**：`RegisterObject` 遇到已存在的同 id **不是覆盖、而是把新对象改名**
        ///   （`IObjectTypeRecord.RegisterObject`）⇒ 无条件重注册会把 id 弄脏，必须查到 null 才补。
        /// ⚠️ 只在**池已建好之后**调（`ApplyToTemplate` 末尾）—— XML 未加载时调 `GetObject` 会造出"预设对象"。
        /// ⚠️ 对象补上了 ≠ 界面就正常：**文字表是另一套**，要一起补 → `EnsureUsageTextsRegistered()`。
        /// </summary>
        private static void EnsureDescriptorsInObjectManager()
        {
            try
            {
                MBObjectManager manager = MBObjectManager.Instance;
                if (manager == null || _generated.Count == 0)
                {
                    return;
                }

                int repaired = 0;
                foreach (KeyValuePair<string, WeaponDescription> kv in _generated)
                {
                    WeaponDescription d = kv.Value;
                    if (d == null)
                    {
                        continue;
                    }
                    WeaponDescription found = manager.GetObject<WeaponDescription>(kv.Key);
                    if (found != null)
                    {
                        continue;   // 还在表里 ⇒ 什么都不做（重注册会把 id 弄脏）
                    }
                    manager.RegisterObject<WeaponDescription>(d);
                    repaired++;
                }

                if (repaired > 0)
                {
                    HybridForgeModDebug.Warn("描述符查表", "有 " + repaired + "/" + _generated.Count
                        + " 个描述符不在 MBObjectManager 表里 ⇒ 已补注册"
                        + "（不补的话，物品栏 tooltip 的用法一行会整行不显示）");
                }
                else
                {
                    HybridForgeModDebug.Info("描述符查表", "全部 " + _generated.Count + " 个描述符都在表里 ✓");
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("描述符查表", "检查描述符注册状态时出错（已忽略）：" + e.Message);
            }
        }

        /// <summary>
        /// ② 用法**显示名**：保证每个描述符 id 都还是 `str_weapon_usage` 里的一个变体。
        ///
        /// 【为什么需要】物品栏 / 装备面板那一行"单手 / 双手 / 可投掷"来自
        ///   `GameTexts.FindText("str_weapon_usage", &lt;描述符id&gt;)`
        ///   （`ItemMenuVM.cs:820`、`WeaponDesignVM.cs:2130`、`WeaponDesignResultPopupVM.cs:432`）；
        ///   而文字表**每次载入战役都会被整个换掉**（`Game.Initialize()` → `new GameTextManager()`，
        ///   见 `_usageDisplayNames` 的注释）⇒ 换完之后我们运行期加的变体就没了。
        ///   描述符对象那边有 `_generated` 兜着，文字这边没有 ⇒ **必须自己补**。
        ///
        /// 【判据】不去猜"谁把表换了、什么时候换的"（那会随版本/加载路径变），只问一句
        ///   **"我要的那个变体在不在"** —— 与描述符那条同样是"先查后补"，
        ///   于是任何原因造成的丢失都能自愈，且**每次读档都会重新确认一遍**。
        ///
        /// ⚠️ `GameText.GetVariation` 是 `internal`（跨程序集不可见）⇒ 走公开的 `Variations` 遍历
        ///   （`GameText.GameTextVariation.Id` 是 public readonly 字段）。
        /// ⚠️ **绝不清空重建 `str_weapon_usage`**：里面还有**原生 22 个用法**的显示名，
        ///   动它就是"修好混锻、弄坏原生"。
        /// ⚠️ 补注册走的是同一个 `RegisterUsageText`（内含 `AddVariationWithId` 的判重），语义唯一。
        /// </summary>
        private static void EnsureUsageTextsRegistered()
        {
            try
            {
                if (_usageDisplayNames.Count == 0)
                {
                    return;
                }

                GameTextManager manager = GetGameTextManager();
                if (manager == null)
                {
                    // 文字表还没就绪 ⇒ 本次算了（`RegisterUsageText` 那边已有一条 Warn，这里不重复刷）
                    return;
                }

                int repaired = 0;
                foreach (KeyValuePair<string, string> kv in _usageDisplayNames)
                {
                    // ⚠️ 每轮重新取一次：表里原本没有 `str_weapon_usage` 时，补第一个会当场建出来
                    GameText text = manager.GetGameText(UsageTextId);
                    if (HasUsageVariation(text, kv.Key))
                    {
                        continue;
                    }
                    RegisterUsageText(kv.Key, kv.Value);
                    repaired++;
                }

                if (repaired > 0)
                {
                    HybridForgeModDebug.Warn("用法显示名", "有 " + repaired + "/" + _usageDisplayNames.Count
                        + " 个用法显示名不在文字表里 ⇒ 已补注册"
                        + "（不补的话，物品栏 tooltip 的用法一行会显示 ERROR）");
                }
                else
                {
                    HybridForgeModDebug.Info("用法显示名", "全部 " + _usageDisplayNames.Count
                        + " 个用法显示名都在文字表里 ✓");
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("用法显示名", "检查用法显示名注册状态时出错（已忽略）：" + e.Message);
            }
        }

        /// <summary>
        /// 文字表里有没有这个变体。
        /// ⚠️ `GameText.GetVariation` 是 `internal` ⇒ 只能遍历公开的 `Variations`（36 个 × 58 项，够便宜）。
        /// </summary>
        private static bool HasUsageVariation(GameText text, string variationId)
        {
            if (text == null)
            {
                return false;
            }
            foreach (GameText.GameTextVariation variation in text.Variations)
            {
                if (variation.Id == variationId)
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool ApplyToTemplate(CraftingTemplate template)
        {
            if (template == null || _classes.Count == 0)
            {
                HybridForgeModDebug.Error("UsageMatrix", "混锻类型表为空或模板为 null，无法应用选择");
                return false;
            }

            if (_selectedClassIndex < 0 || _selectedClassIndex >= _classes.Count)
            {
                _selectedClassIndex = 0;
            }
            if (_selectedComboIndex < 0 || _selectedComboIndex >= Combos.Length)
            {
                _selectedComboIndex = 0;
            }

            WeaponClass weaponClass = _classes[_selectedClassIndex];
            UsageUnit combo = Combos[_selectedComboIndex];

            // ① 全量描述符（顺序固定：class 下标 × 3 + 单元下标）
            List<WeaponDescription> all = GetAllDescriptions();
            int expected = ExpectedRowCount();
            if (all.Count != expected)
            {
                HybridForgeModDebug.Error("UsageMatrix", "描述符矩阵不完整（" + all.Count + " / " + expected
                    + "），本次不改变模板（宁可保持现状，也不留半个池）");
                return false;
            }

            if (HybridForgeModPoolBuilder.CurrentPieceCount == 0)
            {
                HybridForgeModDebug.Warn("UsageMatrix", "配件池还没建好，本次不应用选择"
                    + "（否则选中的用法也会被清成空清单 ⇒ 什么都造不出来）");
                return false;
            }

            // ② 本次选中的那几个（按描述符 id 认）
            List<string> chosenOrder = new List<string>();
            if (_profileMode)
            {
                chosenOrder = BuildProfileChosenIdList(weaponClass);
            }
            else
            {
                for (int unit = 0; unit < 3; unit++)
                {
                    if ((combo & (UsageUnit)(1 << unit)) == 0)
                    {
                        continue;
                    }
                    WeaponDescription generated = GetOrCreate(weaponClass, unit);
                    if (generated != null && !chosenOrder.Contains(generated.StringId))
                    {
                        chosenOrder.Add(generated.StringId);
                    }
                }
            }
            HashSet<string> chosenIds = new HashSet<string>(chosenOrder, StringComparer.Ordinal);

            // 把选中的描述符**按玩家勾选顺序排到数组最前面** —— 组件顺序 = 数组顺序，
            //   这样「列表第一条」才真的是「主用法」（主属性 / 类型判定 / 数量判定都看第一条）。
            //   其余描述符保持矩阵原顺序接在后面（它们清单是空的，不会被生成）。
            if (chosenOrder.Count > 0)
            {
                List<WeaponDescription> reordered = new List<WeaponDescription>(all.Count);
                HashSet<string> placed = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < chosenOrder.Count; i++)
                {
                    for (int j = 0; j < all.Count; j++)
                    {
                        if (all[j].StringId == chosenOrder[i] && placed.Add(all[j].StringId))
                        {
                            reordered.Add(all[j]);
                            break;
                        }
                    }
                }
                for (int i = 0; i < all.Count; i++)
                {
                    if (placed.Add(all[i].StringId))
                    {
                        reordered.Add(all[i]);
                    }
                }
                all = reordered;
            }
            if (chosenIds.Count == 0)
            {
                HybridForgeModDebug.Error("UsageMatrix", "选中的用法一个描述符都没生成出来，本次不改变模板");
                return false;
            }

            // ③ 用"清单满 / 空"表达选择
            for (int i = 0; i < all.Count; i++)
            {
                if (chosenIds.Contains(all[i].StringId))
                {
                    HybridForgeModPoolBuilder.FillAvailablePieces(all[i]);
                }
                else
                {
                    HybridForgeModPoolBuilder.ClearAvailablePieces(all[i]);
                }
            }

            // ④ 模板的数组：已经是这一份就不碰反射
            float[][] stats = GetStatsPrototype(template, all.Count);
            if (stats == null)
            {
                HybridForgeModDebug.Error("UsageMatrix", "拿不到可用的统计值数组，本次不改变模板（否则 GetStatDatas 会越界）");
                return false;
            }

            if (!IsTemplateReady(template, all))
            {
                if (!SetWeaponDescriptions(template, all.ToArray(), stats))
                {
                    return false;
                }
                HybridForgeModDebug.Always("UsageMatrix", "模板用法数组已归一为全量 " + all.Count + " 个（此后不再变动）");
            }

            HybridForgeModDebug.Info("UsageMatrix", "已应用选择：参考类=" + ClassDisplayName(weaponClass) + "（" + weaponClass + "，仅投掷配对用）"
                + (_profileMode
                    ? "｜用法(" + _profileKeys.Count + ")=" + JoinProfileKeys()
                      + "｜特性镜像=" + (_traitProfileKey ?? "（无）")
                      + "｜握法=" + HybridForgeModProfileTable.GripNames[_gripIndex]
                    : "｜用法=" + ComboNames[_selectedComboIndex])
                + " / 可生成 " + chosenIds.Count + " 个、已清空 " + (all.Count - chosenIds.Count)
                + " 个 / 模板共挂 " + all.Count + " 个");

            // ⭐ 每次应用选择之后，确认我们的描述符**还在 MBObjectManager 的表里**
            //    （否则物品栏 tooltip 的"用法"一行会整行不显示 —— 见方法注释）
            EnsureDescriptorsRegistered();
            return true;
        }

        /// <summary>
        /// 全部描述符，**顺序永久固定**：
        ///   ① 前段 = 旧矩阵「class × 3 个用法单元」（顺序 = class 下标 × 3 + 单元下标，**语义冻结**）；
        ///   ② 后段 = **B2 新增**「class × 16 条档案 × 3 种握法」（顺序 = class → 档案 → 握法）。
        /// ⚠️ 顺序必须稳定：`_statDataValues` 与它一一对应（`CraftingTemplate.cs:206`），
        ///    而且这些 id 会随武器进存档 ⇒ **只能往后加，绝不插入/重排**。
        /// ⚠️ 缺的当场补生成 —— `GetOrCreate` / `GetOrCreateProfile` 都有缓存，第二次起只查字典。
        /// </summary>
        private static List<WeaponDescription> GetAllDescriptions()
        {
            int oldCount = _allClasses.Count * 3;
            int profileCount = HybridForgeModProfileTable.All.Count * HybridForgeModProfileTable.GripVariantCount;
            int generatedBefore = _generated.Count;      // 诊断用：本次到底新建了几个（缓存命中就是 0）
            var sw = System.Diagnostics.Stopwatch.StartNew();

            List<WeaponDescription> all = new List<WeaponDescription>(oldCount + _allClasses.Count * profileCount);
            for (int c = 0; c < _allClasses.Count; c++)
            {

                for (int unit = 0; unit < 3; unit++)
                {
                    WeaponDescription description = GetOrCreate(_allClasses[c], unit);
                    if (description != null)
                    {
                        all.Add(description);
                    }
                }
            }

            // ── ② 档案行（B2）：每（class × 档案 × 握法）一行 ──
            //   ⚠️ B2 **不激活**这些行：`ApplyToTemplate` 只填"当前选择"命中的 id，其余（含全部档案行）一律清空
            //      ⇒ 玩家侧行为零变化，只是这些 id 从此**存在于模板数组里**（存档将来要用它们）。
            int profileRowsOk = 0;
            for (int c = 0; c < _allClasses.Count; c++)
            {
                for (int p = 0; p < HybridForgeModProfileTable.All.Count; p++)
                {
                    for (int g = 0; g < HybridForgeModProfileTable.GripVariantCount; g++)
                    {
                        WeaponDescription description =
                            GetOrCreateProfile(_allClasses[c], HybridForgeModProfileTable.All[p], g);
                        if (description != null)
                        {
                            all.Add(description);
                            profileRowsOk++;
                        }
                        else
                        {
                            // ⚠️ 备用行：数组长度必须恒定，缺一个就整个矩阵错位 ⇒ 用该 class 的「旧单手行」顶上占位
                            WeaponDescription fallback = GetOrCreate(_allClasses[c], 0);
                            if (fallback != null) all.Add(fallback);
                        }
                    }
                }
            }

            sw.Stop();
            // ⚠️ 这条只在**真的新建了描述符**时打（2026-10-20 真机：`ApplyToTemplate` 会被反复调用，
            //    原来那版每调一次就打一行，日志里刷了十几遍"耗时 0 ms"）。
            int createdNow = _generated.Count - generatedBefore;
            if (createdNow > 0 || sw.ElapsedMilliseconds >= 5)
            {
                HybridForgeModDebug.Info("UsageMatrix", "描述符矩阵构建：旧 " + oldCount + " + 档案 "
                    + profileRowsOk + " = " + all.Count + " 行（本次新建 " + createdNow
                    + " 个、耗时 " + sw.ElapsedMilliseconds + " ms）");
            }
            return all;
        }

        /// <summary>本次矩阵应有的总行数（判据用；调用方拿它和 `all.Count` 对）</summary>
        private static int ExpectedRowCount()
        {
            return _allClasses.Count * 3
                + _allClasses.Count * HybridForgeModProfileTable.All.Count * HybridForgeModProfileTable.GripVariantCount;
        }

        /// <summary>
        /// 模板是不是已经挂着这一份（长度、逐项引用、统计值数组长度全部对得上）。
        /// 对得上就**不碰反射** —— 模板字段一辈子只写一次，换选择只改可用件清单。
        /// </summary>
        private static bool IsTemplateReady(CraftingTemplate template, List<WeaponDescription> wanted)
        {
            WeaponDescription[] current = template.WeaponDescriptions;
            if (current == null || current.Length != wanted.Count)
            {
                return false;
            }

            float[][] stats = GetStatDataValues(template);
            if (stats == null || stats.Length != wanted.Count)
            {
                return false;
            }

            for (int i = 0; i < current.Length; i++)
            {
                if (!ReferenceEquals(current[i], wanted[i]))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 拿一份"统计值原型"并按需要复制成等长数组。
        /// 我们的 `<StatsData>` 不带 `weapon_description` 属性 ⇒ 原生给**所有**用法填的是同一份 ⇒
        /// 直接复用现有数组的第 0 项即可，长度对齐到 count。
        /// </summary>
        private static float[][] GetStatsPrototype(CraftingTemplate template, int count)
        {
            float[][] current = GetStatDataValues(template);
            if (current == null || current.Length == 0 || current[0] == null)
            {
                return null;
            }
            float[] prototype = current[0];
            float[][] result = new float[count][];
            for (int i = 0; i < count; i++)
            {
                result[i] = prototype;
            }
            return result;
        }

        /// <summary>
        /// 取（必要时生成）「某个 class + 某个用法单元」的描述符。
        /// 生成方式：拼一段 XML 喂给原生 `WeaponDescription.Deserialize` —— 由原生填字段，不碰 backing field。
        /// </summary>
        private static WeaponDescription GetOrCreate(WeaponClass weaponClass, int unit)
        {
            WeaponDescription sample = (unit >= 0 && unit < 3) ? _unitSamples[unit] : null;
            if (sample == null)
            {
                HybridForgeModDebug.Warn("UsageMatrix", "用法单元 " + unit + " 没有样板（游戏数据里找不到对应 features），跳过");
                return null;
            }

            string id = GeneratedIdPrefix + MakeToken(weaponClass.ToString()) + "_" + UnitToken(unit);
            WeaponDescription cached;
            if (_generated.TryGetValue(id, out cached) && cached != null)
            {
                return cached;
            }

            MBObjectManager manager = MBObjectManager.Instance;
            if (manager == null)
            {
                return null;
            }

            try
            {
                WeaponDescription created = manager.CreateObject<WeaponDescription>(id);   // new + 设 id + 注册
                if (created == null)
                {
                    HybridForgeModDebug.Error("UsageMatrix", "CreateObject 返回 null（id=" + id + "）");
                    return null;
                }

                // ⚠️ 投掷单元的 class **不能**直接用传入的 class：原生判"是不是投掷武器"是
                //    **硬编码按 WeaponClass** 的（`Crafting.cs:135` 与同文件的 `SetWeaponData`）
                //    ⇒ 近战用法若挂投掷类，挥砍伤害会被设成 0（砍不了）；反之投掷用法挂近战类则没有弹药/精度。
                //    ⇒ 投掷单元走配对表翻成投掷类；近战单元才用传入的 class。
                //    ⚠️ id 仍然只用「class + 单元」（**不含算出来的投掷类**）—— 存档里存的就是这个 id，
                //       配对表将来变了也不能让它跟着变。
                WeaponClass effectiveClass = (unit == 2) ? ResolveThrowingClass(weaponClass) : weaponClass;

                // ⚠️ 用原生的 Deserialize 填字段：class 取上面算出来的、用法(动作集与 flags)取样板
                XmlDocument document = new XmlDocument();
                document.LoadXml(BuildDescriptionXml(id, effectiveClass, sample));
                created.Deserialize(manager, document.DocumentElement);

                // ⚠️ 必须显式补一次：AfterInitialized 的实现是 `if (IsRegistered) IsReady = true;`
                //    漏了它 ⇒ 对象会在 UnregisterNonReadyObjects() 里被注销
                created.AfterInitialized();

                // 可用件清单先保证不为 null（真正的清单在 ApplyToTemplate 里统一填）
                HybridForgeModPoolBuilder.GetOrCreateAvailablePieces(created);

                _generated[id] = created;
                _usageKinds[id] = unit;   // 给动作集补丁判断"纯刺用单手还是双手组合"

                // 记下「未被件排除过的完整动作集」——给 HybridForgeModItemUsagePatch 放行用
                //   （`ItemUsageFeatures` 就是我们生成描述符时从样板抄进去的那个完整 features 串）
                string fullUsage = (created.ItemUsageFeatures == null)
                    ? null
                    : created.ItemUsageFeatures.Replace(':', '_');
                if (!string.IsNullOrEmpty(fullUsage))
                {
                    _fullItemUsage[id] = fullUsage;
                }

                // ⚠️ 必须**同时注册用法显示名**：UI 取名的链路是
                //    `GameTexts.FindText("str_weapon_usage", <描述符id>)`（WeaponDesignVM.cs:2130、
                //    ItemMenuVM.cs:820、WeaponDesignResultPopupVM.cs:432），查不到就兜底显示 ERROR
                //    —— 2026-10-06 实测踩过（属性面板里两个用法都是 ERROR）。
                //    因为同 id 只生成一次（上面的缓存），这里天然不会重复注册。
                string displayName = (unit == 0) ? "单手" : ((unit == 1) ? "双手" : "投掷");
                // ⭐ 记一笔（id → 显示名）：载入战役会把文字表整个换掉，之后靠它逐条补回来
                //    （见 `_usageDisplayNames` 与 `EnsureUsageTextsRegistered`）
                _usageDisplayNames[id] = displayName;
                RegisterUsageText(id, displayName);

                HybridForgeModDebug.Info("UsageMatrix", "生成描述符 " + id + "：weapon_class=" + effectiveClass
                    + "（基础 class=" + weaponClass + "）"
                    + " / features=" + sample.ItemUsageFeatures + " / 样板=" + sample.StringId
                    + " / 显示名=" + displayName);
                return created;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("UsageMatrix", "生成描述符失败（id=" + id + "）：" + e);
                return null;
            }
        }

        // ══════════════════════ 档案行（B2 新增） ══════════════════════

        /// <summary>
        /// 取（必要时生成）「某个 class + 某条档案 + 某种握法」的描述符。
        ///
        /// 与旧 `GetOrCreate(class, unit)` 的区别（旧的是"抄 3 个样板"，这里**每条档案自带用法集 id 与 flags**）：
        ///   · id   = `hybridforge_gen_<class>_<档案键><握法后缀>`；特性档的键自带 `couch`/`bracing`
        ///            ⇒ 天然满足 HUD 的 `WeaponDescriptionId.IndexOf("couch")` 判定；
        ///   · 用法 = 档案的用法集 id（投掷按传入 class 决定 knife / javelin）—— **B1 的白名单在数据里验过才用**；
        ///   · flags = 档案自带的 `<WeaponFlags>`（双手/长杆/破盾…… 照抄原生对应描述符）；
        ///   · 握法 = 由 `grip` 变体写进 `rotated_in_hand` / `use_center_of_mass_as_hand_base`
        ///            （⚠️ 必须进描述符：`Crafting.cs:222-231` 在 `Init` 之后才用它 SetFrame）。
        /// ⚠️ B2 **不激活**这些行（`ApplyToTemplate` 会把没被选中的行清单清空）⇒ 玩家侧零变化。
        /// </summary>
        private static WeaponDescription GetOrCreateProfile(WeaponClass weaponClass,
            HybridForgeModProfileTable.Profile profile, int grip)
        {
            if (profile == null)
            {
                return null;
            }

            string id = GeneratedIdPrefix + MakeToken(weaponClass.ToString()) + "_" + profile.Key
                + HybridForgeModProfileTable.GripToken(grip);

            WeaponDescription cached;
            if (_generated.TryGetValue(id, out cached) && cached != null)
            {
                return cached;
            }

            MBObjectManager manager = MBObjectManager.Instance;
            if (manager == null)
            {
                return null;
            }

            try
            {
                // ⚠️ 投掷档案的 class 必须换成投掷类（原生按 WeaponClass 决定走投掷伤害分支，
                //    见 `Crafting.cs:135`）—— 与旧矩阵 `GetOrCreate` 的 unit==2 处理保持一致。
                WeaponClass effectiveClass = profile.UsageIdCandidates != null
                    ? ResolveThrowingClass(weaponClass)
                    : weaponClass;

                string usageId = ResolveProfileUsageId(profile, effectiveClass);
                if (string.IsNullOrEmpty(usageId))
                {
                    HybridForgeModDebug.Warn("UsageMatrix",
                        "档案 " + profile.Key + " 解析不出用法集 id ⇒ 跳过该行（" + weaponClass + "）");
                    return null;
                }

                // ⭐ B1 的白名单：拼出来的 id 必须在数据里真实存在 —— 否则这把武器会"无法攻击"
                if (HybridForgeModProfileTable.WhitelistLoaded
                    && !HybridForgeModProfileTable.IsKnownUsage(usageId))
                {
                    HybridForgeModDebug.Error("UsageMatrix",
                        "档案行用法集 id 不在白名单里 ⇒ 该行不可用：" + profile.Key + " → " + usageId);
                    return null;
                }

                WeaponDescription created = manager.CreateObject<WeaponDescription>(id);
                if (created == null)
                {
                    HybridForgeModDebug.Error("UsageMatrix", "档案行 CreateObject 返回 null（id=" + id + "）");
                    return null;
                }

                // 原生 Javelin（Javelin / TwoHandedPolearm_Thrown）自带 rotated_in_hand="true" + use_center_of_mass_as_hand_base="true"：
                // 标枪手部瞄准骨骼朝向本身反向 180° 且握在重心，而弹药飞行 stickingFrame 只看 WeaponClass.Javelin。
                // 若不带此基准，正常持握(grip==0)会变成「尾部瞄准、弹药方向正常」。
                bool isJavelin = effectiveClass == WeaponClass.Javelin;
                bool rotatedInHand = isJavelin ? (grip != 1) : (grip == 1);
                bool centerOfMass = isJavelin || (grip == 2);

                XmlDocument document = new XmlDocument();
                document.LoadXml(BuildProfileDescriptionXml(id, effectiveClass, usageId,
                    profile.WeaponFlags, rotatedInHand, centerOfMass));
                created.Deserialize(manager, document.DocumentElement);

                // ⚠️ 必须显式补一次（否则 IsReady 不置位，会被 UnregisterNonReadyObjects 注销）
                created.AfterInitialized();

                HybridForgeModPoolBuilder.GetOrCreateAvailablePieces(created);
                _generated[id] = created;
                // 用法手数：投掷档 = 2；单手组 = 0；双手 / 长杆 / 特性 = 1
                _usageKinds[id] = (profile.UsageIdCandidates != null) ? 2 : (profile.Group == "单手" ? 0 : 1);

                // 完整动作集 = 用法集 id 本身（`GetItemUsage()` 按 ':' 拆再按 '_' 拼回，不含 ':' 的串原样返回）
                _fullItemUsage[id] = usageId;

                string displayName = profile.DisplayName + HybridForgeModProfileTable.GripDisplaySuffix(grip);
                _usageDisplayNames[id] = displayName;
                RegisterUsageText(id, displayName);

                HybridForgeModDebug.Info("UsageMatrix", "生成档案行 " + id
                    + "：class=" + effectiveClass + "（基础 class=" + weaponClass + "）"
                    + " / 用法集=" + usageId
                    + " / flags=" + profile.WeaponFlags
                    + " / 握法=" + grip
                    + " / 显示名=" + displayName);
                return created;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("UsageMatrix", "生成档案行失败（id=" + id + "）：" + e);
                return null;
            }
        }

        /// <summary>档案 → 具体用法集 id（投掷按**配对后的投掷类**挑 knife / axe / javelin）</summary>
        private static string ResolveProfileUsageId(HybridForgeModProfileTable.Profile profile,
            WeaponClass effectiveClass)
        {
            if (profile == null) return null;
            if (profile.UsageIdCandidates == null || profile.UsageIdCandidates.Length == 0)
            {
                return profile.UsageId;
            }
            // 自建用法集：投掷三条按配对后的投掷类挑**我们的**套
            string ourId;
            switch (effectiveClass)
            {
                case WeaponClass.ThrowingAxe: ourId = "hybridforge_throwing_axe"; break;
                case WeaponClass.ThrowingKnife: ourId = "hybridforge_throwing_knife"; break;
                case WeaponClass.Javelin: ourId = "hybridforge_throwing_javelin"; break;
                default: ourId = profile.UsageIdCandidates[0]; break;
            }
            // ⚠️ 安全阀：我们的套没读到 ⇒ 回退原生（见 ProfileTable.ResolveLiveUsageId）
            return HybridForgeModProfileTable.ResolveLiveUsageId(ourId);
        }

        /// <summary>
        /// 拼档案行的描述符 XML（与旧 `BuildDescriptionXml` 的差别：**不抄样板**，features/flags/握法全部按档案给）。
        /// ⚠️ `item_usage_features` 这里直接写**用法集 id**：引擎 `GetItemUsage()` 是按 ':' 拆、按 '_' 拼回
        ///    ⇒ 不含 ':' 的串原样返回；副作用是"件自带的 `excluded_item_usage_features` 删不动它"
        ///    —— 对档案行来说这正是我们要的（动作集由玩家选，不由配件否决）。
        /// </summary>
        private static string BuildProfileDescriptionXml(string id, WeaponClass weaponClass,
            string usageId, string weaponFlagNames, bool rotatedInHand, bool centerOfMassAsHandBase)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<WeaponDescription id=\"").Append(id).Append('"');
            sb.Append(" weapon_class=\"").Append(weaponClass.ToString()).Append('"');
            sb.Append(" item_usage_features=\"").Append(usageId).Append('"');
            if (rotatedInHand)
            {
                sb.Append(" rotated_in_hand=\"true\"");
            }
            if (centerOfMassAsHandBase)
            {
                sb.Append(" use_center_of_mass_as_hand_base=\"true\"");
            }
            sb.Append('>');

            sb.Append("<WeaponFlags>");
            if (!string.IsNullOrEmpty(weaponFlagNames))
            {
                foreach (string raw in weaponFlagNames.Split(','))
                {
                    string trimmed = raw.Trim();
                    if (trimmed.Length > 0 && trimmed != "0")
                    {
                        sb.Append("<WeaponFlag value=\"").Append(trimmed).Append("\" />");
                    }
                }
            }
            sb.Append("</WeaponFlags>");

            // ⚠️ 至少要有一条 <AvailablePiece>，否则 _availablePieces 为 null ⇒ `Crafting.cs:593` 的 foreach NRE
            sb.Append("<AvailablePieces><AvailablePiece id=\"hybridforge_empty_blade\" /></AvailablePieces>");
            sb.Append("</WeaponDescription>");
            return sb.ToString();
        }

        private static System.Reflection.FieldInfo _gameTextManagerField;
        private static bool _gameTextManagerResolved;

        /// <summary>
        /// 反射取**当前**的 `GameTextManager` 实例（取不到返回 null）。
        /// ⚠️ **每次重新取**，绝不缓存实例：每次载入战役都会 `new GameTextManager()` 换掉它
        ///    （`Game.cs:297-300`）⇒ 缓存实例 = 往一张已经废弃的表里注册，界面上永远看不到。
        ///    （可以缓存的只有 `FieldInfo` —— 字段本身不会换。）
        /// </summary>
        private static GameTextManager GetGameTextManager()
        {
            if (!_gameTextManagerResolved)
            {
                _gameTextManagerResolved = true;
                _gameTextManagerField = typeof(GameTexts).GetField(
                    "_gameTextManager",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                if (_gameTextManagerField == null)
                {
                    HybridForgeModDebug.Error("UsageMatrix",
                        "反射不到 GameTexts._gameTextManager ⇒ 用法显示名注册不了，UI 里会显示 ERROR");
                }
            }
            if (_gameTextManagerField == null)
            {
                return null;
            }
            return _gameTextManagerField.GetValue(null) as GameTextManager;
        }

        /// <summary>
        /// 注册「用法显示名」——**必须**注册成 key = `str_weapon_usage` 的**变体**。
        ///
        /// ⚠️ 为什么不能用 `GameTexts.AddGameTextWithVariation("str_weapon_usage." + id).Variation(name)`：
        ///    UI 取名的链路是 `GameTexts.FindText("str_weapon_usage", &lt;描述符id&gt;)`
        ///    （`WeaponDesignVM.cs:2130`、`ItemMenuVM.cs:820`、`WeaponDesignResultPopupVM.cs:432`），
        ///    而 `GameTextManager.TryGetText` 是 **先用 `id` 查表、再按 `variation` 取变体**
        ///    （`GameTextManager.cs:57-79`）⇒ 那种写法建的 key 与默认变体**两样都对不上**
        ///    ⇒ `GetVariation(id)` 取不到 ⇒ UI 显示
        ///    `ERROR: Text with id str_weapon_usage doesn't exist! Variation: &lt;id&gt;`（`:91`）。
        ///    ⇒ 正解：拿 `GameTextManager` → `AddGameText("str_weapon_usage")` →
        ///      `AddVariationWithId(&lt;描述符id&gt;, 文本, new List&lt;ChoiceTag&gt;())`。
        /// ⚠️⚠️ 第三个参数**绝不能传 null**（2026-10-06 实测修正）：`GameTextVariation` 是 struct，
        ///    构造器里 `Tags = choiceTags.ToArray()`（`GameText.cs:17-22`）**没有任何 null 保护**
        ///    ⇒ 传 null 当场 NRE，被本方法的 catch 吞成一行 Warn
        ///    ⇒ 表现就是"注册从来没成功过、UI 一直显示 ERROR"，而日志里只有一句 Message。
        /// ⚠️ `GameTextManager` 实例只能从 `GameTexts` 的私有静态字段反射取得（没有公开口）。
        /// </summary>
        private static void RegisterUsageText(string descriptionId, string displayName)
        {
            try
            {
                GameTextManager manager = GetGameTextManager();
                if (manager == null)
                {
                    HybridForgeModDebug.Warn("UsageMatrix", "GameTextManager 尚为 null（文本表未就绪），用法显示名未注册");
                    return;
                }

                GameText text = manager.AddGameText(UsageTextId);
                // ⚠️ 第三参传**空 List**而不是 null：GameTextVariation 构造器里 Tags = choiceTags.ToArray()
                text.AddVariationWithId(descriptionId, new TaleWorlds.Localization.TextObject("{=!}" + displayName),
                    new System.Collections.Generic.List<GameTextManager.ChoiceTag>());
                HybridForgeModDebug.Always("UsageMatrix",
                    "已注册用法显示名：" + UsageTextId + " / " + descriptionId + " = " + displayName);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("UsageMatrix", "注册用法显示名失败（UI 会显示 ERROR）：" + e.Message);
            }
        }

        /// <summary>拼描述符的 XML 片段。id / class / features 都是标识符，不需要转义。</summary>
        private static string BuildDescriptionXml(string id, WeaponClass weaponClass, WeaponDescription sample)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<WeaponDescription id=\"").Append(id).Append('"');
            sb.Append(" weapon_class=\"").Append(weaponClass.ToString()).Append('"');

            if (!string.IsNullOrEmpty(sample.ItemUsageFeatures))
            {
                sb.Append(" item_usage_features=\"").Append(sample.ItemUsageFeatures).Append('"');
            }
            if (sample.RotatedInHand)
            {
                sb.Append(" rotated_in_hand=\"true\"");
            }
            if (sample.UseCenterOfMassAsHandBase)
            {
                sb.Append(" use_center_of_mass_as_hand_base=\"true\"");
            }
            sb.Append('>');

            // WeaponFlags 是 [Flags] ulong，ToString() 给出逗号分隔的名字
            sb.Append("<WeaponFlags>");
            foreach (string flagName in sample.WeaponFlags.ToString().Split(','))
            {
                string trimmed = flagName.Trim();
                if (trimmed.Length > 0 && trimmed != "0")
                {
                    sb.Append("<WeaponFlag value=\"").Append(trimmed).Append("\" />");
                }
            }
            sb.Append("</WeaponFlags>");

            // 至少要有一条 <AvailablePiece>：否则 _availablePieces 为 null ⇒ Crafting.cs:593 的 foreach 会 NRE
            sb.Append("<AvailablePieces><AvailablePiece id=\"hybridforge_empty_blade\" /></AvailablePieces>");
            sb.Append("</WeaponDescription>");
            return sb.ToString();
        }

        private static string UnitToken(int unit)
        {
            switch (unit)
            {
                case 0: return "OneHanded";
                case 1: return "TwoHanded";
                case 2: return "Throwing";
                default: return "Unknown";
            }
        }

        /// <summary>把枚举名变成合法的 id 片段（只留字母数字）</summary>
        private static string MakeToken(string value)
        {
            StringBuilder sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        // ---------- 下面两个用反射读写 CraftingTemplate 的私有成员 ----------

        private static System.Reflection.FieldInfo _descriptionsField;
        private static System.Reflection.FieldInfo _statDataField;
        private static bool _fieldsResolved;
        private static bool _fieldsMissing;

        private static void ResolveFields()
        {
            if (_fieldsResolved)
            {
                return;
            }
            _fieldsResolved = true;

            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Public;

            // WeaponDescriptions 是 { get; private set; } ⇒ 走 backing field
            _descriptionsField = typeof(CraftingTemplate).GetField("<WeaponDescriptions>k__BackingField", flags);
            if (_descriptionsField == null)
            {
                _descriptionsField = typeof(CraftingTemplate).GetField("_weaponDescriptions", flags);
            }
            _statDataField = typeof(CraftingTemplate).GetField("_statDataValues", flags);

            if (_descriptionsField == null || _statDataField == null)
            {
                _fieldsMissing = true;
                HybridForgeModDebug.Error("UsageMatrix", "反射不到 CraftingTemplate 的 "
                    + ( _descriptionsField == null ? "WeaponDescriptions" : "_statDataValues")
                    + "（游戏版本可能改过字段名）⇒ 选择无法应用到模板，会保持现有行为");
            }
        }

        private static float[][] GetStatDataValues(CraftingTemplate template)
        {
            ResolveFields();
            if (_fieldsMissing)
            {
                return null;
            }
            return _statDataField.GetValue(template) as float[][];
        }

        /// <summary>把描述符数组与等长的统计值数组**一起**写进模板（成对，避免中间态）</summary>
        private static bool SetWeaponDescriptions(CraftingTemplate template, WeaponDescription[] descriptions, float[][] stats)
        {
            ResolveFields();
            if (_fieldsMissing)
            {
                return false;
            }
            try
            {
                _descriptionsField.SetValue(template, descriptions);
                _statDataField.SetValue(template, stats);
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("UsageMatrix", "写入模板失败：" + e);
                return false;
            }
        }
    }
}