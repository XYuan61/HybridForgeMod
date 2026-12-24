using TaleWorlds.Library;

namespace HybridForgeMod
{
    /// <summary>
    /// HybridForgeMod 的日志门面。
    /// ⚠️ 项目内**禁止裸 Debug.Print**，一律走这里（照抄工作区各 mod 的门面纪律）。
    /// ⚠️ 这里用的是 TaleWorlds.Library.Debug（写进 logs\rgl_log_&lt;pid&gt;.txt），
    ///    不是 System.Diagnostics.Debug —— 所以本文件刻意不 using System.Diagnostics。
    /// 级别约定（工作区规范 §三 · 2026-10-06 加 MCM 总开关后重排）：
    ///   · **`Error` / `Warn` / `Summary` / `Always` = 永远输出**（失败路径绝不静默 + 关键节点必留痕）
    ///   · **`Info` = 受 MCM「调试日志总开关」控制**（详细诊断、逐条量具都走这里）
    /// ⚠️ 判定必须在**拼串之前**（热路径纪律）；`MasterEnabled` 自带缓存，改开关即时生效。
    /// </summary>
    internal static class HybridForgeModDebug
    {
        private const string Prefix = "[HybridForgeMod]";

        private static bool? _masterCache;

        /// <summary>
        /// MCM「调试日志总开关」（带缓存；设置变更时由 `InvalidateCache` 复位 ⇒ 即时生效）。
        /// ⚠️ 只控 `Info`。`Error` / `Warn` / `Summary` / `Always` **不受它管**（失败路径绝不静默）。
        /// ⚠️ **默认关**（2026-10-06 维护者定）：MCM 还没就绪（`Instance == null`）时**按"关"处理、且不写缓存** ——
        ///    · 按"关" —— 与 MCM 里的默认值一致，平时不刷屏；
        ///    · 不写缓存 —— MCM 一就绪，下一次调用就能读到玩家的真实设置。
        /// </summary>
        internal static bool MasterEnabled
        {
            get
            {
                if (_masterCache.HasValue)
                {
                    return _masterCache.Value;
                }
                HybridForgeModSettings s;
                try
                {
                    s = HybridForgeModSettings.Instance;
                }
                catch
                {
                    return false;   // MCM 自身抛异常 ⇒ 按**默认值（关）**处理，且不缓存
                }
                if (s == null)
                {
                    // MCM 还没就绪：按**默认值（关）**处理，且**不写缓存**
                    // ⇒ MCM 一就绪，下一次调用就能读到玩家的真实设置。
                    return false;
                }
                _masterCache = s.VerboseDebugLog;
                return _masterCache.Value;
            }
        }

        /// <summary>设置变更后复位缓存（`HybridForgeModSettings` 的 setter 会调它）</summary>
        internal static void InvalidateCache()
        {
            _masterCache = null;
        }

        /// <summary>
        /// 关键节点（**永远输出**，与 MCM 开关无关）：模块加载、补丁挂 / 卸成功、
        /// 配件池建成、用法显示名注册这些"验收判据直接引用"的行。
        /// ⚠️ 它是"开关关掉之后日志里还剩什么"的底线 —— 判据仍要能被检查到。
        /// ⚠️ 2026-10-11 起：本文件 + 游戏运行日志**双写**。
        /// </summary>
        internal static void Always(string tag, string message)
        {
            HybridForgeModLogFile.WriteInfo(Prefix + "[" + tag + "] " + message);
        }

        /// <summary>一般信息 —— **受 MCM「调试日志总开关」控制**（详细诊断走这里）：**只进本 mod 的日志文件**。</summary>
        internal static void Info(string tag, string message)
        {
            if (!MasterEnabled)
            {
                return;
            }
            HybridForgeModLogFile.WriteTrace(Prefix + "[" + tag + "] " + message);
        }

        /// <summary>警告（永远输出）—— 用于"让位 / 跳过 / 降级"这类必须留下痕迹的场合。</summary>
        internal static void Warn(string tag, string message)
        {
            HybridForgeModLogFile.WriteWarn(Prefix + "[WARN][" + tag + "] " + message);
        }

        /// <summary>错误（永远输出）。</summary>
        internal static void Error(string tag, string message)
        {
            HybridForgeModLogFile.WriteError(Prefix + "[ERROR][" + tag + "] " + message);
        }

        /// <summary>阶段性汇总（永远输出）—— 用来一眼看到"这轮到底做了什么"。</summary>
        internal static void Summary(string message)
        {
            HybridForgeModLogFile.WriteInfo(Prefix + "[SUMMARY] " + message);
        }

        /// <summary>
        /// 成功色 —— **原生 `Colors.Green`（纯绿 0,255,0）**。
        /// ⚠️ 原来用的是 `Color.FromUint(0xFF00C853)`（RGB 0,200,83 = **深绿**），
        ///    维护者 2026-10-06 实测反馈「局内颜色不对、深绿色了」。
        /// ⚠️ 依据：工作区里**加载提示**这一类（MeritMod / MountMod / ProwessMod）
        ///    用的都是 `Colors.Green`；那个深绿只出现在"操作反馈"上（如 ProwessMod 的改名成功）。
        /// </summary>
        internal static readonly Color SuccessColor = Colors.Green;

        /// <summary>
        /// 失败色 —— **原生 `Colors.Red`（纯红 1,0,0）**，与 ProwessMod 一致。
        /// ⚠️ 原来用的 `0xFFD50000` 同样是"偏暗"的那一档。
        /// </summary>
        internal static readonly Color FailColor = Colors.Red;

        /// <summary>
        /// **局内屏幕播报**（`InformationManager.DisplayMessage`）。
        /// ⚠️ 与上面几个方法的区别：那些只写**运行日志**（`logs\rgl_log_&lt;pid&gt;.txt`），
        ///    这个是给**玩家**看的、显示在屏幕左上角。
        /// ⚠️ 绝不自建 UI 控件 —— 原生提示一律走这里（工作区规范 §三）。
        /// ⚠️ 文案只陈述事实，不猜场景、不塞技术细节（细节留运行日志）。
        /// </summary>
        internal static void PlayerMessage(string text, Color color)
        {
            InformationManager.DisplayMessage(new InformationMessage(text, color));
        }
    }
}
