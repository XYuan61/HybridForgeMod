using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace HybridForgeMod
{
    /// <summary>
    /// 模组主入口。
    ///
    /// 生命周期要点（照抄工作区各 mod 的踩坑结论）：
    ///   · ⚠️ OnSubModuleLoad 会被**展开多次**（每多一个走 loader 的 mod，次数还会变）
    ///     ⇒ 入口静态守卫必须放在最前面。
    ///   · ⚠️ 绝不在加载期 patch VM 类型与引擎热方法 ⇒ 订单补丁放到 OnGameStart 才挂。
    ///   · ⚠️ OnGameStart 每次开档 / 读档都会调用 ⇒ 补丁用一次性标志（挂第二次会出错）。
    ///
    /// ⚠️⚠️ 填池时机（2026-10-06 实测事故后重写）：
    ///   **OnGameStart 触发得比 XML 加载还早**（实测：OnGameStart 在 09:34:04.445，
    ///   而 `opening .../HybridForgeMod/ModuleData/crafting_pieces.xml` 在 09:34:04.633）。
    ///   在那之前调用 `MBObjectManager.GetObject&lt;T&gt;(id)` 会**登记一个"预设对象"**，
    ///   把随后 XML 里真正的对象挡住 ⇒ 模板永远"未就绪" ⇒ 被 `UnregisterNonReadyObjects()` 注销。
    ///   ⇒ 现在改成「**多层触发 + 启动期兜底重试**」：
    ///       ① OnBeforeInitialModuleScreenSetAsRoot（主菜单前，XML 已加载）
    ///       ② OnGameStart（进战役 / 读档）
    ///       ③ OnApplicationTick 兜底（节流重试，直到成功或达到上限）
    ///   而"能不能开工"的判断放在 PoolBuilder 里（表非空才动 GetObject）。
    /// </summary>
    public class HybridForgeModSubModule : MBSubModuleBase
    {
        /// <summary>版本号（与 SubModule.xml、AssemblyInfo.cs 三处保持一致；改版本需维护者授权）</summary>
        internal const string ModVersion = "1.2.0";

        /// <summary>配件池重试上限（按帧节流，给足启动期时间；到顶就放弃并报错）</summary>
        private const int MaxPoolAttempts = 2000;

        /// <summary>tick 兜底重试的节流间隔（帧）—— 热路径，判据都在拼串之前</summary>
        private const int PoolRetryTickInterval = 30;

        private static bool _loadedGuard;
        private static bool _orderFilterApplied;
        private static bool _partOriginApplied;
        private static bool _typeTextApplied;

        /// <summary>
        /// 已处理过的 GameStarter 引用（照 MeritMod 修法）。
        /// `OnGameStart` 每次开档 / 读档都要执行（必须每次都注册），这里只挡"同一次会话被重复展开"。
        /// </summary>
        private static object _lastGameStarter;

        private static bool _poolReady;
        private static int _poolAttempts;
        private static int _tickCounter;

        /// <summary>UIExtenderEx 实例（管 Mixin 与 PrefabExtension 的注入）</summary>
        private static Bannerlord.UIExtenderEx.UIExtender _uiExtender;

        // ============ 2026-10-06 loader 双加载修复（照 MountMod 2026-09-18 那一套方法） ============
        //
        // 【现象】实测日志里 `入口 … 已加载` 打了**两遍**；两条流各自独立计数（`第 233 次尝试` 出现两次）；
        //   量具每把武器打**两遍** ⇒ 本 mod 被加载了**两份**，两份都挂了 Harmony 补丁、都改了同一个模板。
        //
        // 【为什么 `_loadedGuard` 没挡住】它是**静态字段**，只有"同一个程序集的两份实例"才共享。
        //   MountMod / MeritMod 当年那次是同一程序集 ⇒ 静态守卫够用；
        //   我们是 **5 个版本 dll 同目录**，加载器第二趟把已加载的 v1.4.8 过滤掉之后，
        //   会 fallback 去加载"剩下里最新的那个"⇒ **两个不同的程序集** ⇒
        //   两份类各有各的静态字段 ⇒ 静态守卫**根本看不见对方**。
        //   ⭐ 所以判据必须放在**进程级共享**的地方（`AppDomain`）—— 这也是 MeritMod 那两条
        //     `GetUIExtenderFor != null 就跳过` / `ReferenceEquals(_lastGameStarter, …)` 真正管用的原因。
        //
        // 【做法】谁先把标记写进 `AppDomain`，谁就是**主份**；另一份**整体让位**（所有回调第一行就返回）。
        //   ⚠️ 让位必须留正面日志 —— 否则"没跑"与"跑了没用"在日志里同形。

        /// <summary>进程级"主份"标记的键（跨程序集共享 ⇒ 静态字段挡不住时靠它）</summary>
        private const string PrimaryGuardKey = "HybridForgeMod.PrimaryInstanceOwner";

        /// <summary>本程序集的主份实例（⚠️ 必须按**实例**判身份：单靠 static bool 挡不住同程序集 new 出的第二个实例）。</summary>
        private static object _primaryOwner;

        /// <summary>本实例是不是主份（回调与卸载一律用它判，不用 static bool）。</summary>
        private bool IsPrimaryHere { get { return ReferenceEquals(_primaryOwner, this); } }

        /// <summary>【诊断】本份看到的 OnSubModuleLoad 调用次数（照 MountMod 的排查手法）</summary>
        private static int _loadCallCount;

        /// <summary>
        /// 认领"主份"—— **先到先得**。把**入口实例**存进 AppDomain 当令牌：同一实例重入
        /// （ModuleLoader 把本实例展开多次）仍算主份；另一个程序集来抢 ⇒ 返回 false 让位。
        /// ⚠️ 兜底必须是 `true`：`AppDomain` 万一出问题，宁可两份都跑，也绝不能两份都不干活（mod 全废）。
        /// </summary>
        private bool ClaimPrimary()
        {
            try
            {
                // ⚠️ 认领必须**原子**：锁要用跨程序集共享的对象（各 dll 自己的 static lock 互相不认），
                //    这里锁 AppDomain 域对象本身；否则两个程序集可能同时读到空键、各自认领成功。
                lock (AppDomain.CurrentDomain)
                {
                    object owner = AppDomain.CurrentDomain.GetData(PrimaryGuardKey);
                    if (owner != null) return ReferenceEquals(owner, this);
                    AppDomain.CurrentDomain.SetData(PrimaryGuardKey, this);
                    return true;
                }
            }
            catch
            {
                return true;
            }
        }

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();

            // 【日志出口】本次运行清空重建（幂等 + 进程级认领；必须在任何一行日志之前）
            HybridForgeModLogFile.Init();

            // ---- 诊断（MountMod 手法）：第几次调用 + **本份到底是哪个 dll** ----
            //   ⚠️ 这一行是本轮"到底是同一程序集两份、还是两个不同版本 dll"的**唯一判据**，
            //      留着它，下次再遇到双加载一眼就能看出来。
            _loadCallCount++;

            string asmLocation;
            try
            {
                asmLocation = GetType().Assembly.Location;
            }
            catch
            {
                asmLocation = "<取不到>";
            }
            HybridForgeModDebug.Always("入口", "OnSubModuleLoad 第 " + _loadCallCount + " 次调用｜程序集 = " + asmLocation);
            if (_loadCallCount > 1)
            {
                HybridForgeModDebug.Warn("入口", "本份看到的重复调用堆栈：" + Environment.NewLine
                    + new System.Diagnostics.StackTrace(true));
            }

            // ---- 静态守卫：挡"同一程序集被 new 出两份实例"的那种双加载 ----
            if (_loadedGuard)
            {
                HybridForgeModDebug.Warn("入口", "OnSubModuleLoad 被重复调用（同一程序集），跳过一次性初始化");
                return;
            }
            _loadedGuard = true;

            // ---- 进程级守卫：挡"两个不同程序集各来一份"的那种双加载 ----
            if (!ClaimPrimary())
            {
                HybridForgeModDebug.Warn("入口",
                    "本份不是主份（进程内已有另一份 HybridForgeMod 生效）⇒ 整体让位："
                    + "不挂补丁、不注册 UI 扩展、不填池、不播报。"
                    + "｜本份程序集 = " + asmLocation);
                return;
            }
            _primaryOwner = this;

            // CrashDiag 2026-10-13: install global managed-exception hook + ownership verdict.
            //   Position matters: AFTER the idempotent guard (no double install), and as EARLY as possible.
            //   Only captures MANAGED (C#) exceptions; native (C++) crashes have no managed stack (dump only).
            //   Pass null -> auto-resolves to <this dll>/../../logs/ (= Modules\<Mod>\logs\).
            HybridForgeModCrashDiag.Install(null);
            HybridForgeModNativeCrashGuard.Install(null);

            HybridForgeModDebug.Always("入口", "HybridForgeMod v" + ModVersion + " 已加载（模板 id = "
                + HybridForgeModPoolBuilder.TemplateId + "）");

            // ⭐ 2026-10-20 B1（混锻自由配置第一批）：占用**只读**的档案表 + 用法集白名单校验。
            //   ⚠️ 本步**不改任何行为**：只读 `Modules\Native\ModuleData\item_usage_sets.xml`（+ 声明了它的其它模块）
            //      → 校验 16 条用法档案的 id 是否真实存在 → 打日志。
            //   ⚠️ 放在主份判据之后（副份让位，不重复读/不重复打）。
            //   判据：日志出现 `[档案] 用法集白名单 N 套（…）` 与 `[档案] 档案校验通过：16/16（…）`。
            HybridForgeModProfileTable.VerifyOnce();

            // UI 扩展（Mixin + PrefabExtension）：UIExtenderEx 会扫描本程序集上的特性
            //   ⇒ HybridForgeModUsageSelectorMixin（给 WeaponDesignVM 加两个下拉属性）
            //   ⇒ HybridForgeModUsageSelectorPrefab（把两个下拉插进 CraftingCategory）
            // ⚠️⚠️ **双保险**（照 MeritMod 修法）：`Register` 发现同名实例已存在时**不抛异常**、
            //    只留 `_runtime == null` ⇒ 紧接着的 `Enable()` 必然 `MessageUtils.Fail` ⇒ `Trace.Fail`
            //    ⇒ `Debugger.Break` ⇒ **弹断言框 / 崩游戏**（日志表现：卡住几十秒，之后还打出"成功"的假象）。
            //    2026-09-18 MeritMod/MountMod 就是这么崩的。
            try
            {
                if (Bannerlord.UIExtenderEx.UIExtender.GetUIExtenderFor("HybridForgeMod") != null)
                {
                    HybridForgeModDebug.Warn("入口", "UIExtenderEx 已存在同名实例，跳过重复注册（避免 Enable 失败弹框 / 崩游戏）");
                }
                else
                {
                    _uiExtender = Bannerlord.UIExtenderEx.UIExtender.Create("HybridForgeMod");
                    _uiExtender.Register(typeof(HybridForgeModSubModule).Assembly);
                    _uiExtender.Enable();
                    HybridForgeModDebug.Always("入口", "UIExtenderEx 已注册并启用（铁匠铺的「混锻配置」面板 / 入口按钮）");
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error("入口", "UIExtenderEx 注册失败，界面上的选择器不会出现：" + e);
            }
        }

        /// <summary>主菜单之前 —— XML 这时已经全部加载完毕，是最早的安全时机</summary>
        protected override void OnBeforeInitialModuleScreenSetAsRoot()
        {
            base.OnBeforeInitialModuleScreenSetAsRoot();
            if (!IsPrimaryHere)
            {
                return;   // 副份整体让位（见 OnSubModuleLoad 里的双加载说明）
            }
            TryBuildPool("OnBeforeInitialModuleScreenSetAsRoot");
        }

        protected override void OnGameStart(Game game, IGameStarter gameStarterObject)
        {
            base.OnGameStart(game, gameStarterObject);

            if (!IsPrimaryHere)
            {
                return;   // 副份整体让位
            }

            // ⚠️ 同一次会话被重复展开时跳过（照 MeritMod 修法）：OnGameStart 每次开档 / 读档都要跑，
            //    所以**不能**用"只做一次"的守卫；这里只挡"同一个 GameStarter 又调了一次"，
            //    否则补丁与补池会被重复执行（`_orderFilterApplied` 这类静态标志在跨程序集时挡不住）。
            if (ReferenceEquals(_lastGameStarter, gameStarterObject))
            {
                return;
            }
            _lastGameStarter = gameStarterObject;

            // ① 读取式配件池（若前面已经成功，这里会直接返回）
            TryBuildPool("OnGameStart");

            // ② 订单过滤补丁：只挂一次
            if (!_orderFilterApplied)
            {
                _orderFilterApplied = HybridForgeModOrderFilterPatch.Apply();
                if (!_orderFilterApplied)
                {
                    HybridForgeModDebug.Warn("入口", "订单过滤补丁未能挂上 —— 城镇订单可能抽到混锻模板（本条每次开档都会再试）");
                }
            }

            // ③ 配件悬浮介绍补丁（追加「原本用于」一行）：只挂一次
            if (!_partOriginApplied)
            {
                _partOriginApplied = HybridForgeModPartOriginPatch.Apply();
            }

            // ④ 武器类型排序补丁（把「混锻」固定排到铁匠铺列表最后）：只挂一次
            if (!HybridForgeModTemplateOrderPatch.IsApplied)
            {
                HybridForgeModTemplateOrderPatch.Apply();
            }

            // ⑤ ⚠️ 读档安全网：在"生成/重建武器"之前确保配件池已填。
            //    2026-10-06 的读档崩溃就是因为：XML 在 12:09:40.7 才加载完，
            //    而读档流程在 0.2 秒内连续跑完、中间没有 tick ⇒ 那套"按帧兜底重试"来不及跑
            //    ⇒ 模板 Pieces 停在占位 ⇒ 存档武器重建返回 null ⇒ 崩。
            if (!HybridForgeModLazyPoolPatch.IsApplied)
            {
                HybridForgeModLazyPoolPatch.Apply();
            }

            // ⑥ ⭐ 动作集放行补丁：把件 XML 里自己声明的 `excluded_item_usage_features` 抢回来。
            //    2026-10-06 维护者定案：**动作集只由「武器类型（用法的 features）」决定**，
            //    **能不能真打出伤害由刀身的伤害数据决定**（没写 `<Swing>` ⇒ 因子 0、类型 Invalid）。
            //    不这么做的话，"枪头 + 单/双手用法"会拼出原生根本不存在的动作集
            //    ⇒ 实机表现 = **装上后无法攻击、只能防御**（详见 HybridForgeModItemUsagePatch 的注释）。
            //    只挂一次。
            if (!HybridForgeModItemUsagePatch.IsApplied)
            {
                HybridForgeModItemUsagePatch.Apply();
            }

            // ⑦ ⭐ 武器用法存档（方案乙）：让每把混锻武器**保持自己的用法**，不被"当前选择"改写。
            //    机制：保存前把每把武器的实际用法抄进存档（`SyncData` 的 **Prefix**）；
            //          读档逐把重建时按记录把模板清单**临时整表切换**成这把武器当初的样子，重建完立刻恢复
            //          （`Crafting.InitializePreCraftedWeaponOnLoad` 的 Prefix/Postfix）。
            //    ⚠️ 本功能上线**之前**造的武器没有记录 ⇒ 仍会按当前选择重算（已知且已接受的边界）。
            if (!HybridForgeModUsageStorePatch.IsApplied)
            {
                HybridForgeModUsageStorePatch.Apply();
            }

            // ⑧ 混锻类型文本（B16）：装备详情 / 物品菜单 / 地上武器都把类型显示成「混锻」。
            //    只改显示层，不动 ItemTypeEnum / WeaponClass。只挂一次。
            if (!_typeTextApplied)
            {
                _typeTextApplied = HybridForgeModTypeTextPatch.Apply();
            }

            // ⑨ 锻造数量（B25）：投掷武器一次造几根（Postfix 补数量 + 反射写 MaxDataValue）。
            //    ⚠️ 只对 ItemType==Thrown 生效，近战武器照旧一次一把。只挂一次。
            if (!HybridForgeModCraftCountPatch.IsApplied)
            {
                HybridForgeModCraftCountPatch.Apply();
            }

            // ⑩ 投掷类型修正：**不单开模板** —— 主武器是投掷类（ThrowingAxe / ThrowingKnife / Javelin）
            //    就把 ItemObject.Type 改成 Thrown。挂 InitCraftedItemObject 一处，
            //    新锻造与读档重建都收敛到那里。只挂一次。
            if (!HybridForgeModThrownTypePatch.IsApplied)
            {
                HybridForgeModThrownTypePatch.Apply();
            }

            // ⑪ 【v1.2.0】远程混锻生成期补丁：弹药数 / 伤害兜底 / 类型（Arrows↔Bolts）/ 工程器械头（火罐爆炸、葡萄弹）/ 飞行网格。
            if (!HybridForgeModRangedPatch.IsApplied)
            {
                HybridForgeModRangedPatch.Apply();
            }
        }

        /// <summary>读档进游戏 —— 给玩家播报一行"mod 到底活了没"</summary>
        public override void OnGameLoaded(Game game, object initializerObject)
        {
            base.OnGameLoaded(game, initializerObject);
            if (!IsPrimaryHere)
            {
                return;
            }
            AnnounceToPlayer();
        }

        /// <summary>开新档进游戏 —— 同上</summary>
        public override void OnNewGameCreated(Game game, object initializerObject)
        {
            base.OnNewGameCreated(game, initializerObject);
            if (!IsPrimaryHere)
            {
                return;
            }
            AnnounceToPlayer();
        }

        /// <summary>
        /// 启动期兜底：XML 加载是异步的，什么时候好不确定 ⇒ 按帧节流重试到成功为止。
        /// ⚠️ 热路径：成功 / 放弃之后本方法第一行就返回，不做任何拼串。
        /// </summary>
        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);

            if (!IsPrimaryHere)
            {
                return;   // 副份整体让位（连重试都不做）
            }

            if (_poolReady || _poolAttempts >= MaxPoolAttempts)
            {
                return;
            }

            _tickCounter++;
            if (_tickCounter < PoolRetryTickInterval)
            {
                return;
            }
            _tickCounter = 0;

            TryBuildPool(null);
        }

        protected override void OnSubModuleUnloaded()
        {
            // ⚠️ 副份不许卸：Unapply 是按 HarmonyId 精确撤的，副份卸会把主份挂的一起撤掉
            if (!IsPrimaryHere)
            {
                base.OnSubModuleUnloaded();
                return;
            }

            HybridForgeModTemplateOrderPatch.Unapply();
            HybridForgeModPartOriginPatch.Unapply();
            HybridForgeModOrderFilterPatch.Unapply();
            HybridForgeModLazyPoolPatch.Unapply();
            HybridForgeModItemUsagePatch.Unapply();
            HybridForgeModUsageStorePatch.Unapply();
            HybridForgeModTypeTextPatch.Unapply();
            HybridForgeModRangedPatch.Unapply();

            // ⚠️ 复位守卫状态（照 MeritMod 修法）：否则"卸载后再加载"时会直接被自己的守卫挡住。
            //    进程级标记也一起清 —— 下次加载时重新认领主份。
            _loadedGuard = false;
            _orderFilterApplied = false;
            _partOriginApplied = false;
            _typeTextApplied = false;
            _primaryOwner = null;
            _lastGameStarter = null;
            try
            {
                AppDomain.CurrentDomain.SetData(PrimaryGuardKey, null);
            }
            catch
            {
                // 清不掉也不影响本次卸载
            }
            base.OnSubModuleUnloaded();
        }

        /// <summary>副份让位时的"已留痕"标记（避免每次 tick 都打一行日志）。</summary>
        private static bool _announceSkipLogged;

        /// <summary>
        /// 本次进程是否**已经播报过**（⭐ 2026-10-07：维护者报"开局提示刷两遍"的真因 ——
        /// `AnnounceToPlayer` 至少被 3 处调用：`OnGameLoaded` / `OnNewGameCreated` / `TryBuildPool` 成功分支，
        /// 同一毫秒内被调两次就会在屏幕上出现两条一模一样的提示；审计日志打两次也是同一原因）。
        /// ⇒ **每进程只播一次**，无论被调几次。刻意不按会话复位：这条提示的语义只是"mod 到底活了没"。
        /// </summary>
        private static bool _announceDone;

        /// <summary>
        /// 屏幕播报 mod 状态（成功绿 / 失败红）。
        /// ⚠️ 给玩家看的：只回答"能不能用"，技术细节一律留在运行日志里。
        /// </summary>
        private static void AnnounceToPlayer()
        {
            // ⚠️⚠️ 副份（loader 多展开出来的那一份）**绝不播报** —— 2026-10-07 维护者报「开局加载提示刷了两遍」：
            //   本方法的 4 个调用点里，`:268 / :279` 前面有主份守卫，但
            //   **`TryBuildPool` 的成功分支与 tick 那两处没有** ⇒ 副份走到那里也会播一次
            //   （物证：日志里 `[锻造审计] … 本次跳过` 出现两次，正是这两次调用）。
            //   ⭐ 守卫放在**方法内部** = 一处覆盖所有调用点（连同下面的 `CraftedAudit.Report()` 一起挡掉）。
            // ⚠️ 这里在 **static 方法**里，拿不到 this ⇒ 判"本程序集是否已有主份实例"：
            //    副份程序集的 _primaryOwner 恒为 null（认领失败从不赋值）⇒ 天然挡住副份。
            if (_primaryOwner == null)
            {
                if (!_announceSkipLogged)
                {
                    _announceSkipLogged = true;   // 只留一次痕，避免 tick 反复调用把日志刷爆
                    HybridForgeModDebug.Always("入口", "副份：跳过屏幕播报与读档审计（AnnounceToPlayer 让位）");
                }
                return;
            }
            // ⚠️ 文案格式与工作区其它 mod **对齐**（2026-10-06 维护者指出"局内提示不统一"）：
            //   · MountMod        → `[MountMod v1.0.0] 骑兵增强已加载`
            //   · ForgeLibraryMod → `[ForgeLibraryMod] 锻造武器库已加载 v0.1.0（库内 N 件）`
            //   ⇒ 统一口径 = **`[模块名 v版本] 中文功能名已加载（补充信息）`**。
            //   ⚠️ 原来用的是短前缀 `[混锻]`、版本还在方括号外 —— 与谁都不一样。
            //   ⚠️ 原来还带「用法 N 类」：那是**旧的 9 个描述符数**；现在用法由玩家自选
            //      （矩阵固定挂 36 个），这个数字会误导 ⇒ 去掉。
            const string DisplayName = "混锻武器";

            if (_poolReady)
            {
                if (_announceDone) return;   // ⭐ 每进程只播一次（本方法有 3 处调用点，见字段注释）
                _announceDone = true;
                HybridForgeModDebug.PlayerMessage(
                    "[HybridForgeMod v" + ModVersion + "] " + DisplayName + "已加载（配件 "
                    + HybridForgeModPoolBuilder.LastPieceCount + " 件）",
                    HybridForgeModDebug.SuccessColor);
            }
            else if (_poolAttempts >= MaxPoolAttempts)
            {
                // ⚠️ 只有"重试到顶、确实放弃"才报红（"失败路径绝不静默"）
                if (_announceDone) return;
                _announceDone = true;
                HybridForgeModDebug.PlayerMessage(
                    "[HybridForgeMod v" + ModVersion + "] " + DisplayName
                    + "加载失败：配件池没建起来（详见运行日志）",
                    HybridForgeModDebug.FailColor);
            }
            else
            {
                // ⚠️⚠️ **还在按帧重试时一律不播报** —— 2026-10-06 维护者报的"开局先报错、随后又播正常"
                //    就是这个：进游戏那一刻池通常还没建好（`OnGameStart` 实测比我们自己的 XML 早 0.2 秒），
                //    这里若报红，几秒后池建好又会播一条绿 ⇒ 玩家看到"先错后对"。
                //    ⇒ 没到放弃之前**静默等待**，成功时由 `TryBuildPool` 的成功分支播绿字。
            }

            // 读档审计：看原生那本"锻造武器字典"里我们的武器还在不在
            //   ——"武器变成垃圾物品（DefaultItems.Trash）"就是从这里判定的（2026-10-06 维护者报）
            HybridForgeModCraftedAudit.Report();
        }

        /// <summary>
        /// 尝试建池。成功 / 失败 / 还没到时候 三种结果分开处理：
        ///   · Success    ⇒ 打一行正面日志（含第几次尝试、哪个触发点），此后不再重试
        ///   · NotReadyYet⇒ **静默**（XML 还没加载完是正常现象，不能刷屏）
        ///   · Failed     ⇒ 有明确触发点时打 Warn；只有到重试上限才打 Error 并放弃
        /// </summary>
        private static void TryBuildPool(string reason)
        {
            if (_poolReady || _poolAttempts >= MaxPoolAttempts)
            {
                return;
            }

            _poolAttempts++;
            PoolBuildResult result = HybridForgeModPoolBuilder.Build();

            if (result == PoolBuildResult.Success)
            {
                _poolReady = true;
                HybridForgeModDebug.Always("入口", "配件池构建成功（第 " + _poolAttempts + " 次尝试，"
                    + (string.IsNullOrEmpty(reason) ? "由启动兜底重试触发" : "触发点 " + reason) + "）");

                // 若这一刻玩家已经在战役里（说明是进档之后才靠重试建好的），当场补一条屏幕播报
                if (Campaign.Current != null)
                {
                    AnnounceToPlayer();
                }
                return;
            }

            if (result != PoolBuildResult.Failed)
            {
                return;   // NotReadyYet：XML 还没加载完，静默等待
            }

            if (!string.IsNullOrEmpty(reason))
            {
                HybridForgeModDebug.Warn("入口", "配件池构建失败（触发点 " + reason + "，第 " + _poolAttempts
                    + " 次尝试）—— 会继续按帧重试");
            }
            else if (_poolAttempts >= MaxPoolAttempts)
            {
                HybridForgeModDebug.Error("入口", "配件池连续失败 " + MaxPoolAttempts
                    + " 次，已放弃重试 —— 铁匠铺里不会出现可用的混锻模板（原因见上面 PoolBuilder 的诊断行）");
                // ⚠️ 这条才是**真失败** ⇒ 补一条玩家看得见的红字（平时那条路是静默的）
                if (Campaign.Current != null)
                {
                    AnnounceToPlayer();
                }
            }
        }
    }
}
