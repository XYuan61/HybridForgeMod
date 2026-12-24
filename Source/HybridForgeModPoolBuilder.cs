using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;

namespace HybridForgeMod
{
    /// <summary>
    /// 配件池构建的结果。调用方靠它决定"还没到时候"还是"真失败"。
    /// </summary>
    internal enum PoolBuildResult
    {
        /// <summary>XML 还没加载完 —— 静默等待，**不要报错**</summary>
        NotReadyYet = 0,
        Success = 1,
        Failed = 2
    }

    /// <summary>
    /// 【读取式】配件池构建器 —— 本 mod 的核心。
    ///
    /// 它做三件事（全部在**运行期**、从**游戏自己的数据**里读，不写死任何配件清单）：
    ///   ① 把我们的锻造模板的配件池（CraftingTemplate.Pieces）换成 CraftingPiece.All 的全量；
    ///   ② 建"件 → 它原本属于哪些原生模板"的反向索引（配件悬浮介绍用，见 PartOriginPatch）；
    ///   ③ 给 3 个类型描述符（单手 / 双手 / 长杆）填**全量件**。
    ///
    /// 【B15 · 2026-10-30】类型不再由手柄决定：玩家只选用法，武器 class 由用法档案自己的 group
    ///   推导（见 HybridForgeModUsageMatrix）。填池也不再按柄过滤 —— 那套"装哪类柄就只出哪类
    ///   用法"的归属表已随本批退役（历史见 `内部归档\` 与 `内部方案文档\B15_…_方案_20261030.md`）。
    ///
    /// 为什么填全量件：原生生成逻辑（Crafting.cs:583-611）对模板的每个 WeaponDescription 数一句
    ///   「这件武器所有有效槽上的件，是不是都在我的 AvailablePieces 里」，全中才生成该用法。
    ///   哪个描述符"能生成"由 UsageMatrix 用清单满/空表达（选中的填满、其余清空）；
    ///   这里填满的 3 个类型描述符是**恒可用的兜底**（空柄也不会产出没有任何攻击数据的空壳）。
    ///
    /// 为什么必须"读取式"：
    ///   实测发现模板的配件表**不止来自 crafting_templates.xml** ——
    ///   NavalDLC 的 150 件配件是靠 XSLT 在合并期注入 &lt;UsablePiece&gt; 的
    ///   （OneHandedSword 的柄数因此从 137 变成 149）。
    ///   任何**静态**清单都必然漏掉它们、也漏掉其它 mod 追加的配件。
    ///
    /// ⚠️⚠️ 调用时机铁律（2026-10-06 实测事故）：
    ///   **XML 加载完成之前，绝对不能调用 `MBObjectManager.GetObject&lt;T&gt;(id)`。**
    ///   因为它在对象不存在时会**创建并登记一个"预设对象"**，
    ///   之后 XML 真加载时那个 id 已被占用 ⇒ 真对象永远停在"未就绪" ⇒
    ///   最后被 `MBObjectManager.UnregisterNonReadyObjects()`（:1437-1459）**注销掉**，
    ///   日志里只留一行 `Null object reference found with ID: &lt;id&gt;`，
    ///   表现就是"铁匠铺里根本没有这个模板"。
    ///   ⇒ 本类因此把"XML 是否已加载"的判据放在最前面：
    ///      `CraftingTemplate.All.Count &gt; 0`（读表，不碰 GetObject，安全）。
    /// </summary>
    internal static class HybridForgeModPoolBuilder
    {
        /// <summary>我们的锻造模板 id（与 crafting_templates.xml 一致；⚠️ 已发布 ⇒ 不可更改）</summary>
        internal const string TemplateId = "hybridforge_any";

        /// <summary>
        /// 我们的模板 id 集合：近战「混锻」+ 远程「远程混锻」（v1.2.0 新增）。
        /// ⚠️ 投掷仍不单开模板（靠主用法判断，见 HybridForgeModThrownTypePatch）。
        /// </summary>
        private static readonly string[] AllTemplateIds = new string[] { TemplateId, HybridForgeModRangedState.TemplateId };

        /// <summary>是不是我们的模板（近战混锻 / 远程混锻）</summary>
        internal static bool IsOurTemplateId(string templateId)
        {
            return templateId == TemplateId || templateId == HybridForgeModRangedState.TemplateId;
        }

        /// <summary>我们的用法 id 前缀（与 weapon_descriptions.xml 一致）</summary>
        internal const string UsagePrefix = "hybridforge_any_";

        /// <summary>
        /// 我们的 3 个混锻类型 —— 每个元素是一条 `weapon_descriptions.xml` 描述符的后缀，
        /// 完整 id = `UsagePrefix + 它`（如 `hybridforge_any_OneHandedSword`）。
        ///
        /// 【B15 · 2026-10-30】9 类收敛为 3 类：剑 / 斧 / 锤在熟练度、ItemType、动作集上本就同组，
        /// 玩家能感觉到的差别只剩「一刀穿多人 / 卡刀 / 价值系数」，按剑类统一后由破防穿透承担。
        /// 玩家只选用法，武器 class 由用法档案的 group 推导（见 HybridForgeModUsageMatrix）。
        /// ⚠️ 投掷不在这里：它要独立模板（`item_type="Thrown"` + 弹药数），见 B12 方案。
        /// ⚠️ 顺序有意义：「单手」必须第一 —— 原生缩略图硬取 `Weapons[0]` 的 class 决定相机与摆位。
        /// </summary>
        private static readonly string[] SourceTemplateIds = new string[]
        {
            "OneHandedSword",
            "TwoHandedSword",
            "TwoHandedPolearm"
        };

        private static FieldInfo _availablePiecesField;
        private static bool _availablePiecesFieldResolved;
        private static bool _availablePiecesFieldMissing;

        /// <summary>我们自己所有 id 的前缀（用来区分"我们自建的件"与原生件）</summary>
        private const string OurIdPrefix = "hybridforge_";

        /// <summary>
        /// 件 → 它原本属于哪些原生模板的显示名（如"单手剑、匕首"）。
        /// 给配件悬浮介绍用；不属于任何原生模板的件（我们的空件）不在表里。
        /// </summary>
        private static readonly Dictionary<CraftingPiece, string> _partOrigin = new Dictionary<CraftingPiece, string>();

        /// <summary>最近一次成功构建后的配件总数（0 = 还没成功过）—— 给进档播报当一个"量具"</summary>
        internal static int LastPieceCount { get; private set; }

        /// <summary>最近一次成功构建后的用法数（0 = 还没成功过）</summary>
        internal static int LastUsageCount { get; private set; }

        /// <summary>
        /// 上一次**成功处理过**的模板对象（引用比较）。
        /// ⚠️⚠️ 判据必须是"**当前这个模板对象**填过没有"，**不能**是"曾经成功过"（2026-10-06 踩过）：
        ///    换档 / 重新加载 XML 会让我们的模板**重新反序列化成一个新对象**，它的 `Pieces` 又变回空的，
        ///    而旧的 `LastPieceCount` 还 &gt; 0 ⇒ 老判据直接 return ⇒ 池没填 ⇒ 读档重建武器时
        ///    `Crafting.cs:575` 判"件不在 `template.Pieces` 里" ⇒ 返回 **null** ⇒ 武器被
        ///    `DefaultItems.Trash` 顶替（日志里那一串 `X is not a valid valid anymore.` 就是它）。
        /// </summary>
        private static readonly HashSet<CraftingTemplate> _filledTemplates = new HashSet<CraftingTemplate>();

        /// <summary>
        /// 供**读档安全网**调用的入口：确保**当前这个模板对象**的配件池与用法矩阵都已就绪。
        /// ⚠️ 同一个模板对象不重复处理 —— 否则会把玩家在 UI 里选好的用法重置掉。
        /// ⚠️ 没处理过就当场试一次：调用点是"生成/重建武器"，那时 XML 必然已加载完，通常一次就成。
        /// </summary>
        internal static void EnsureBuilt()
        {
            bool allFilled = true;
            MBReadOnlyList<CraftingTemplate> all = CraftingTemplate.All;
            if (all == null)
            {
                allFilled = false;
            }
            else
            {
                for (int i = 0; i < AllTemplateIds.Length; i++)
                {
                    CraftingTemplate t = FindTemplateById(all, AllTemplateIds[i]);
                    if (t == null || !_filledTemplates.Contains(t))
                    {
                        allFilled = false;
                        break;
                    }
                }
            }
            if (allFilled)
            {
                return;
            }
            Build();
        }

        /// <summary>按 id 找我们的模板（读表，不碰 GetObject —— 那会造出"僵尸预设对象"）</summary>
        private static CraftingTemplate FindTemplateById(MBReadOnlyList<CraftingTemplate> all, string id)
        {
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
        /// 尝试构建（幂等；**可以在没到时机时反复调用**，那时会返回 NotReadyYet 且什么都不做）。
        /// 整段 try-catch 包住：这里失败绝不能让开档流程崩掉，但**必须留下错误日志**。
        /// </summary>
        internal static PoolBuildResult Build()
        {
            try
            {
                MBObjectManager manager = MBObjectManager.Instance;
                if (manager == null)
                {
                    return PoolBuildResult.NotReadyYet;
                }

                // ⚠️⚠️ 时机判据：读"表"（GetObjectTypeList）是安全的；
                //     只要表还空着，就说明 XML 尚未加载 ⇒ 一个字都不许碰 GetObject。
                MBReadOnlyList<CraftingTemplate> allTemplates = CraftingTemplate.All;
                if (allTemplates == null || allTemplates.Count == 0)
                {
                    return PoolBuildResult.NotReadyYet;
                }

                // ⚠️ 还要等**我们自己的**模板就位：原生模板先加载，我们那份在同一个 XML 阶段里稍后才到。
                //     只判"表非空"会在这个中间态误判成 Failed（实测 2026-10-06：第 253 次尝试打了假失败）。
                //     仍然只读表、不碰 GetObject（不能用 GetObject 来"探"，那会造出僵尸预设对象）。
                for (int t = 0; t < AllTemplateIds.Length; t++)
                {
                    if (FindTemplateById(allTemplates, AllTemplateIds[t]) == null)
                    {
                        return PoolBuildResult.NotReadyYet;
                    }
                }

                // 走到这里说明原生与我们的模板都已经在了 ⇒ XML 加载完毕 ⇒ 现在调用 GetObject 是安全的。
                return BuildInternal(manager) ? PoolBuildResult.Success : PoolBuildResult.Failed;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("PoolBuilder", "填池过程抛异常，本次放弃：" + e);
                return PoolBuildResult.Failed;
            }
        }

        private static bool BuildInternal(MBObjectManager manager)
        {
            CraftingTemplate template = manager.GetObject<CraftingTemplate>(TemplateId);
            CraftingTemplate rangedTemplate = manager.GetObject<CraftingTemplate>(HybridForgeModRangedState.TemplateId);
            if (template == null || rangedTemplate == null)
            {
                ReportDiagnostics(manager);
                return false;
            }

            MBReadOnlyList<CraftingPiece> allPieces = CraftingPiece.All;
            if (allPieces == null || allPieces.Count == 0)
            {
                HybridForgeModDebug.Error("PoolBuilder", "CraftingPiece.All 为空，放弃填池");
                return false;
            }

            // ---------- ① 模板配件池 = 全量（先建好新表，成功了再替换，避免中途失败留下半个空池）----------
            // ⚠️ 排除"隐形的空件"：材料全 0 **且没有模型**的那几个原生件
            //    （default_polearm_guard / default_polearm_pommel）—— 它们的职责改由我们自建的
            //    四个空件承担，留着会让配件列表里出现两个一模一样的「无」。
            //    ⚠️ 判据必须带"没有模型"这一条：18 面旗子 spear_banner_* 同样是材料全 0，
            //       但它们有模型、是原生真实配件（长矛挂旗），**必须保留**。
            List<CraftingPiece> newPieces = new List<CraftingPiece>(allPieces.Count);
            List<CraftingPiece> rangedExtraHeads = new List<CraftingPiece>();
            int skippedInvisibleEmpty = 0;
            for (int i = 0; i < allPieces.Count; i++)
            {
                CraftingPiece piece = allPieces[i];
                if (piece == null || !piece.IsValid)
                {
                    continue;
                }
                if (piece.IsEmptyPiece
                    && string.IsNullOrEmpty(piece.MeshName)
                    && !piece.StringId.StartsWith(OurIdPrefix, StringComparison.Ordinal))
                {
                    skippedInvisibleEmpty++;
                    continue;
                }
                if (IsRangedOnlyPiece(piece))
                {
                    rangedExtraHeads.Add(piece);   // 远程池置顶要用；近战池也照常收（维护者定：火罐 / 葡萄弹也进近战混锻）
                }
                newPieces.Add(piece);
            }

            if (newPieces.Count == 0)
            {
                // ⚠️ 这**不是**错误：启动期 XML 还没加载完时，配件数自然是 0 —— 外面那套"按帧重试"会再来。
                //    （实测：一次启动能重试到 1000+ 次，原来每次都打 ERROR ⇒ 日志噪音 + 误导排查方向）
                //    ⇒ 真正的"重试到顶、确实放弃"由 `HybridForgeModSubModule.TryBuildPool` 报 Error。
                HybridForgeModDebug.Info("PoolBuilder", "此刻有效配件数为 0（XML 可能还没加载完）⇒ 本次填池跳过、稍后重试");
                return false;
            }

            // ⚠️ 配件列表的显示顺序 = 我们填充的顺序（Crafting.Init 按 Template.Pieces 建池，
            //    WeaponDesignVM 再按同样顺序生成列表项）⇒ 这里按**等阶由高到低**排。
            //    同阶用 StringId 做 tie-break，保证顺序确定（List.Sort 本身不稳定）。
            newPieces.Sort(ComparePieceByTierDescending);

            // ---------- ①b 远程混锻配件池 = 空件置顶 + 两个工程器械头 + 其余全量 ----------
            //   空件放最前 ⇒ Crafting.Init / SelectDefaultPiecesForCurrentTemplate 默认选「空」
            //   （维护者定：默认是空的）；火罐 / 葡萄弹紧跟空件。
            List<CraftingPiece> rangedPieces = BuildRangedPieceList(newPieces, rangedExtraHeads);

            // 建"件 → 它原本属于哪些原生模板"的反向索引（配件悬浮介绍用，见 PartOriginPatch）
            BuildPartOriginIndex();

            template.Pieces.Clear();
            template.Pieces.AddRange(newPieces);
            HybridForgeModDebug.Info("PoolBuilder", "模板 " + template.StringId + " 的配件池 = " + newPieces.Count + " 件"
                + (skippedInvisibleEmpty > 0 ? "（含已排除的 " + skippedInvisibleEmpty + " 个隐形原生空件）" : ""));

            rangedTemplate.Pieces.Clear();
            rangedTemplate.Pieces.AddRange(rangedPieces);
            HybridForgeModDebug.Info("PoolBuilder", "模板 " + rangedTemplate.StringId + " 的配件池 = " + rangedPieces.Count
                + " 件（空件 4 置顶 + 工程器械头 " + rangedExtraHeads.Count + "）");

            // ---------- ② 给 3 个类型描述符填**全量件**（B15：类型不再由手柄决定）----------
            //   玩家只选用法；"能生成哪条用法"由 `HybridForgeModUsageMatrix.ApplyToTemplate`
            //   按"清单满 / 空"控制。这里先把 3 个样板描述符填满 ⇒ 恒有可用兜底
            //   （空柄 / 不属于任何原生模板的件，也不会产出没有任何攻击数据的空壳武器）。
            int filledUsages = 0;
            for (int i = 0; i < SourceTemplateIds.Length; i++)
            {
                string sourceId = SourceTemplateIds[i];
                string usageId = UsagePrefix + sourceId;
                WeaponDescription description = manager.GetObject<WeaponDescription>(usageId);
                if (description == null)
                {
                    HybridForgeModDebug.Warn("PoolBuilder", "找不到用法定义 " + usageId
                        + "（检查 weapon_descriptions.xml 与 crafting_templates.xml 的 id 是否成对）");
                    continue;
                }

                MBList<CraftingPiece> target = GetOrCreateAvailablePieces(description);
                if (target == null)
                {
                    HybridForgeModDebug.Error("PoolBuilder", "拿不到 " + usageId + " 的可用件容器，这一个用法跳过");
                    continue;
                }

                target.Clear();
                target.AddRange(newPieces);
                filledUsages++;

                HybridForgeModDebug.Info("PoolBuilder", "类型描述符 " + usageId + " 已填 "
                    + target.Count + " 件（全量）");
            }

            if (filledUsages == 0)
            {
                HybridForgeModDebug.Error("PoolBuilder", "一个用法都没填上，视为失败（模板会退化成 XML 里的占位清单）");
                return false;
            }


            LastPieceCount = newPieces.Count;
            LastUsageCount = filledUsages;
            _currentPieces = newPieces;      // 近战：供「用法」矩阵给新生成的描述符填清单
            _rangedPieces = rangedPieces;    // 远程：给两个远程描述符填清单（v1.2.0）

            HybridForgeModDebug.Summary("混锻配件池就绪：类型 " + filledUsages + "/" + SourceTemplateIds.Length
                + " 个（单手 / 双手 / 长杆）/ 配件 " + newPieces.Count + " 件");
            // ⭐ 判据行（`内部交接记录` B15 验收直接引用）：3 个类型 + 全量件
            HybridForgeModDebug.Always("PoolBuilder", "用法描述符 " + filledUsages
                + " 个（单手 / 双手 / 长杆）｜可用件 = 全量 " + newPieces.Count + " 件");

            // ---- B15：扫描「用法」矩阵，并把**当前选择**应用到模板 ----
            //   ⚠️ 这一步会把模板的 WeaponDescriptions **整组换成运行期矩阵**
            //      （类型 × 档案 × 握法），并且只把"玩家勾选的那 1~2 条"的 AvailablePieces 填满
            //      ⇒ 生成时就只出这几条用法（其余描述符保持空表 ⇒ num=4 ⇒ 不生成）。
            //   ⚠️ 类型不再由手柄决定：玩家只选用法，class 由用法档案的 group 推导。
            HybridForgeModUsageMatrix.Scan();
            if (!HybridForgeModUsageMatrix.ApplyToTemplate(template))
            {
                HybridForgeModDebug.Error("PoolBuilder", "模板 " + template.StringId + " 应用用法矩阵失败");
                return false;
            }
            // ⚠️ 标记"**这个模板对象**已处理过"（供 EnsureBuilt 判断，理由见那边的注释）
            _filledTemplates.Add(template);

            // ---- v1.2.0：远程混锻的「弓 / 弩」选择应用到它自己的模板（两个描述符开一个关一个） ----
            if (!HybridForgeModRangedState.ApplyToTemplate())
            {
                HybridForgeModDebug.Error("PoolBuilder", "远程混锻模板应用选择失败");
                return false;
            }
            _filledTemplates.Add(rangedTemplate);

            return true;
        }

        /// <summary>只进远程混锻池的「工程器械头」（火罐 / 葡萄弹）</summary>
        private static bool IsRangedOnlyPiece(CraftingPiece piece)
        {
            if (piece == null)
            {
                return false;
            }
            return piece.StringId == HybridForgeModRangedState.FirePotPieceId
                || piece.StringId == HybridForgeModRangedState.GrapeshotPieceId;
        }

        /// <summary>
        /// 远程混锻配件池：空件 4 置顶（默认选「空」）→ 工程器械头 2（火罐、葡萄弹）→ 其余按近战池顺序。
        /// </summary>
        private static List<CraftingPiece> BuildRangedPieceList(List<CraftingPiece> meleePieces, List<CraftingPiece> extraHeads)
        {
            List<CraftingPiece> result = new List<CraftingPiece>(
                (meleePieces == null ? 0 : meleePieces.Count) + (extraHeads == null ? 0 : extraHeads.Count) + 4);
            HashSet<string> added = new HashSet<string>(StringComparer.Ordinal);

            string[] emptyIds = new string[]
            {
                "hybridforge_empty_blade", "hybridforge_empty_guard", "hybridforge_empty_handle", "hybridforge_empty_pommel"
            };
            for (int i = 0; i < emptyIds.Length; i++)
            {
                CraftingPiece p = FindPieceInList(meleePieces, emptyIds[i]);
                if (p != null && added.Add(p.StringId)) result.Add(p);
            }

            string[] headIds = new string[]
            {
                HybridForgeModRangedState.FirePotPieceId, HybridForgeModRangedState.GrapeshotPieceId
            };
            for (int i = 0; i < headIds.Length; i++)
            {
                CraftingPiece p = FindPieceInList(extraHeads, headIds[i]);
                if (p != null && added.Add(p.StringId)) result.Add(p);
            }

            if (meleePieces != null)
            {
                for (int i = 0; i < meleePieces.Count; i++)
                {
                    CraftingPiece p = meleePieces[i];
                    if (p != null && added.Add(p.StringId)) result.Add(p);
                }
            }
            return result;
        }

        private static CraftingPiece FindPieceInList(List<CraftingPiece> list, string id)
        {
            if (list == null || string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < list.Count; i++)
            {
                CraftingPiece p = list[i];
                if (p != null && p.StringId == id) return p;
            }
            return null;
        }

        /// <summary>
        /// 走到这里 = XML 明明加载完了、却找不到我们的模板 ⇒ 真问题，打全量诊断（给量具）。
        /// </summary>
        /// <summary>配件排序：等阶由高到低；同阶用 StringId 兜底，保证顺序确定（List.Sort 本身不稳定）</summary>
        private static int ComparePieceByTierDescending(CraftingPiece a, CraftingPiece b)
        {
            int byTier = b.PieceTier.CompareTo(a.PieceTier);
            return (byTier != 0) ? byTier : string.CompareOrdinal(a.StringId, b.StringId);
        }

        /// <summary>
        /// 建"件 → 它原本属于哪些原生模板"的反向索引（配件悬浮介绍用）。
        /// 唯一来源 = 原生模板自己的配件表（`template.Pieces`），**不写死任何清单**。
        /// 遍历 `CraftingTemplate.All` 并排除我们自己的模板 ⇒ 连其它 mod 追加的模板也会被算进来。
        /// </summary>
        private static void BuildPartOriginIndex()
        {
            _partOrigin.Clear();

            MBReadOnlyList<CraftingTemplate> allTemplates = CraftingTemplate.All;
            if (allTemplates == null)
            {
                return;
            }

            for (int i = 0; i < allTemplates.Count; i++)
            {
                CraftingTemplate source = allTemplates[i];
                if (source == null || source.Pieces == null || IsOurTemplateId(source.StringId))
                {
                    continue;   // 跳过我们自己（近战 / 远程混锻的池子都是混装的，不能当"原本属于谁"的依据）
                }

                string displayName = (source.TemplateName != null) ? source.TemplateName.ToString() : source.StringId;

                for (int j = 0; j < source.Pieces.Count; j++)
                {
                    CraftingPiece piece = source.Pieces[j];
                    if (piece == null)
                    {
                        continue;
                    }

                    string current;
                    if (_partOrigin.TryGetValue(piece, out current))
                    {
                        if (current.IndexOf(displayName, StringComparison.Ordinal) < 0)
                        {
                            _partOrigin[piece] = current + "、" + displayName;
                        }
                    }
                    else
                    {
                        _partOrigin[piece] = displayName;
                    }
                }
            }
        }

        /// <summary>查某个配件"原本用于"哪些武器类型；查不到返回 null（我们自己建的空件就是这种）</summary>
        internal static string GetPartOrigin(CraftingPiece piece)
        {
            if (piece == null)
            {
                return null;
            }
            string origin;
            return _partOrigin.TryGetValue(piece, out origin) ? origin : null;
        }

        private static bool _diagnosticsReported;

        private static void ReportDiagnostics(MBObjectManager manager)
        {
            if (_diagnosticsReported)
            {
                return;   // ⚠️ 本方法会被"按帧重试"反复调到，不设一次性守卫会刷屏
            }
            _diagnosticsReported = true;

            try
            {
                int templateCount = -1;
                MBReadOnlyList<CraftingTemplate> all = CraftingTemplate.All;
                if (all != null)
                {
                    templateCount = all.Count;
                }

                MBReadOnlyList<CraftingPiece> pieces = CraftingPiece.All;
                int pieceCount = (pieces != null) ? pieces.Count : -1;

                bool emptyBladeExists = manager.GetObject<CraftingPiece>("hybridforge_empty_blade") != null;
                bool emptyHandleExists = manager.GetObject<CraftingPiece>("hybridforge_empty_handle") != null;
                bool firstUsageExists = manager.GetObject<WeaponDescription>(UsagePrefix + "OneHandedSword") != null;

                HybridForgeModDebug.Error("PoolBuilder", "找不到模板 " + TemplateId + "。诊断："
                    + "已注册锻造模板数 = " + templateCount
                    + " / 已注册配件数 = " + pieceCount
                    + " / 空刃 hybridforge_empty_blade = " + (emptyBladeExists ? "在" : "缺失")
                    + " / 空柄 hybridforge_empty_handle = " + (emptyHandleExists ? "在" : "缺失")
                    + " / 用法 " + UsagePrefix + "OneHandedSword = " + (firstUsageExists ? "在" : "缺失")
                    + "。⇒ 若前两项正常而空刃/用法缺失，先查 ModuleData 下三个 XML 的 schema 报错"
                    + "（游戏日志里搜 Error: 或 opening）；若模板数正常但本模板缺失，检查 SubModule.xml 的 Xmls 声明与 id 拼写");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("PoolBuilder", "诊断过程本身出错：" + e.Message);
            }
        }

        /// <summary>
        /// 取得（必要时创建）某用法背后的私有可用件容器。
        /// WeaponDescription._availablePieces 是 private MBList&lt;CraftingPiece&gt;，
        /// 而 AvailablePieces 只暴露 MBReadOnlyList ⇒ **没有任何公开的追加口**，只能反射。
        /// ⚠️ 只动我们自己新建的用法，绝不碰原生 description（它们被原生模板共用）。
        /// </summary>
        internal static MBList<CraftingPiece> GetOrCreateAvailablePieces(WeaponDescription description)
        {
            if (!_availablePiecesFieldResolved)
            {
                _availablePiecesFieldResolved = true;
                _availablePiecesField = typeof(WeaponDescription).GetField(
                    "_availablePieces", BindingFlags.Instance | BindingFlags.NonPublic);
                if (_availablePiecesField == null)
                {
                    _availablePiecesFieldMissing = true;
                    HybridForgeModDebug.Error("PoolBuilder",
                        "反射不到 WeaponDescription._availablePieces（游戏版本可能改过字段名）⇒ 配件池填不了，模板会退化成 XML 占位");
                }
            }

            if (_availablePiecesFieldMissing || _availablePiecesField == null)
            {
                return null;
            }

            MBList<CraftingPiece> list = _availablePiecesField.GetValue(description) as MBList<CraftingPiece>;
            if (list == null)
            {
                list = new MBList<CraftingPiece>();
                _availablePiecesField.SetValue(description, list);
            }
            return list;
        }

        // ---------- 供「用法」矩阵使用 ----------

        /// <summary>最近一次成功构建出来的全量配件清单（给新生成的描述符填表用）</summary>
        private static List<CraftingPiece> _currentPieces;

        /// <summary>远程混锻模板的配件清单（空件 4 置顶 + 工程器械头 2 + 其余全量；v1.2.0）</summary>
        private static List<CraftingPiece> _rangedPieces;

        /// <summary>
        /// 当前全量配件数（0 = 池还没建好）。
        /// ⚠️ 给"应用选择"做前置检查用：池没建好就去清清单，会让选中的用法也变成空表
        ///    ⇒ 铁匠铺里什么都造不出来（静默失败），所以必须挡在前面。
        /// </summary>
        internal static int CurrentPieceCount
        {
            get { return _currentPieces == null ? 0 : _currentPieces.Count; }
        }

        /// <summary>远程混锻模板的全量件数（0 = 远程池还没建好）</summary>
        internal static int RangedPieceCount
        {
            get { return _rangedPieces == null ? 0 : _rangedPieces.Count; }
        }

        /// <summary>
        /// 把"当前全量配件清单"填进某个描述符。
        /// ⚠️ B15 起**所有用法都用全量件** —— 玩家只选用法，类型不再由手柄决定，
        ///    所以这里不做任何按柄过滤。
        /// ⚠️ 只动我们自己的描述符；绝不去改原生 description。
        /// </summary>
        internal static void FillAvailablePieces(WeaponDescription description)
        {
            if (description == null)
            {
                return;
            }
            // v1.2.0：远程两个描述符填「远程池」（含工程器械头）；其余填近战全量池
            List<CraftingPiece> source = HybridForgeModRangedState.IsRangedDescriptionId(description.StringId)
                ? _rangedPieces
                : _currentPieces;
            if (source == null || source.Count == 0)
            {
                return;
            }

            MBList<CraftingPiece> target = GetOrCreateAvailablePieces(description);
            if (target == null)
            {
                return;
            }

            target.Clear();
            target.AddRange(source);
            HybridForgeModDebug.Info("UsageMatrix", "描述符 " + description.StringId + " 已填 " + target.Count + " 件（全量）");
        }

        /// <summary>
        /// 把某个描述符的可用件清单**清空**（保留空表本身，绝不置 null）。
        ///
        /// ⚠️⚠️ 这是 B-4 的关键机制，别改成"不填"：
        ///    B-4 之后模板**永远挂着全部描述符**（这样 `CraftingTemplate.GetStatDatas`
        ///    在任何时候都能按 id 找到下标，不会取到 `_statDataValues[-1]` 而崩），
        ///    "哪些用法能生成"改由**这张清单**决定 ——
        ///    `Crafting.cs:585-605` 的判定是 `num = 4 − 无效槽数 − 命中件数`，`num ≤ 0` 才生成
        ///    ⇒ 空表命中 0 次、`num` 保持 4 ⇒ **不生成**。
        /// ⚠️ 绝不能置 null：`Crafting.cs:593` 直接 `foreach (description.AvailablePieces)`，null 当场 NRE。
        /// ⚠️ 静默不打印：每次应用选择都会清掉几十个，逐条打会刷屏（汇总在 UsageMatrix 那边打）。
        /// </summary>
        internal static void ClearAvailablePieces(WeaponDescription description)
        {
            if (description == null)
            {
                return;
            }

            MBList<CraftingPiece> target = GetOrCreateAvailablePieces(description);
            if (target != null && target.Count > 0)
            {
                target.Clear();
            }
        }
    }
}
