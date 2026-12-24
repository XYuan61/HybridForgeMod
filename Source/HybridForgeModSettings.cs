using MCM.Abstractions.Attributes;
using MCM.Abstractions.Attributes.v2;
using MCM.Abstractions.Base.Global;

namespace HybridForgeMod
{
    /// <summary>
    /// HybridForgeMod 的 MCM 全局设置。
    ///
    /// 【当前只有一组】「**名誉作者**」—— 2026-10-06 维护者要求：
    ///   把「**瓦兰迪亚枪武士**」作为本模组的**创意提出者**留存下来。
    ///
    /// ⚠️ 为什么用 Bool 而不是 Text：MCM v5 只提供
    ///   Bool / Button / Dropdown / Integer / FloatingInteger / Text 六种控件，**没有"只读文本"**；
    ///   而维护者的 UI 规范明确**不要输入框**（`Text` 会变成一个可编辑的文本框）。
    ///   ⇒ 这里用一个 **Bool 承载署名**：名称就是人名、提示里说明来历、**默认勾上**；
    ///     **勾或不勾都不影响任何功能**，纯粹是留在设置界面里的署名。
    ///
    /// ⚠️ 本类**不碰版本号**（版本号只有维护者要求才改）。
    /// ⚠️ JSON 实际路径：`文档\Mount and Blade II Bannerlord\Configs\ModSettings\Global\HybridForgeMod\HybridForgeMod_GlobalSettings.json`
    ///   （⚠️ 中间有 `Global\` 这一层）—— 改默认值时要么换键名、要么让玩家删掉配置重建。
    /// ⚠️ MCM 会用反射自动发现 `AttributeGlobalSettings&lt;T&gt;` 子类 ⇒ **不需要**在 SubModule 里手动注册。
    /// </summary>
    public sealed class HybridForgeModSettings : AttributeGlobalSettings<HybridForgeModSettings>
    {
        public override string Id { get { return "HybridForgeMod_GlobalSettings"; } }

        public override string DisplayName { get { return "W-HybridForgeMod 混锻武器"; } }

        public override string FolderName { get { return "HybridForgeMod"; } }

        public override string FormatType { get { return "json"; } }

        // ===== 名誉作者 =====

        private bool _credits = true;

        /// <summary>
        /// 创意提出者署名（默认勾上）。**不影响任何功能**，只是把名字留在 MCM 里。
        /// </summary>
        [SettingPropertyBool("瓦兰迪亚枪武士", RequireRestart = false,
            HintText = "本模组的创意由「瓦兰迪亚枪武士」提出。此项仅为署名留存，不影响任何功能。")]
        [SettingPropertyGroup("名誉作者")]
        public bool Credits
        {
            get { return _credits; }
            set
            {
                if (_credits == value)
                {
                    return;
                }
                _credits = value;
                OnPropertyChanged(nameof(Credits));
            }
        }

        // ===== 开发者选项 =====

        private bool _verboseDebugLog = false;

        /// <summary>
        /// 调试日志总开关（**默认关**）。
        ///
        /// 【它管什么】只控 **`Info` 级**（详细诊断、每把混锻武器的配件 / 用法量具都走这一级）。
        /// 【它不管什么】`Error` / `Warn` / `Summary` 以及关键节点（模块加载、补丁挂载、
        ///   配件池建成、用法显示名注册）**永远输出** —— 关掉开关不等于"出问题没痕迹"。
        ///
        /// ⚠️ 2026-10-06 维护者定：**默认关**（平时不该刷屏）。要排查问题（例如复现崩溃看量具）
        ///    就在 MCM 里**临时打开**，改完即时生效、不用重启。
        /// ⚠️ 属性名从 `DebugLogMaster` 改成了 `VerboseDebugLog` —— **这是有意的**：
        ///    MCM 的 JSON 按**属性名**存值，只改默认值是无效的（老配置里那条 `true` 会一直压着），
        ///    **必须换键名**才让新默认值生效（老配置里的 `DebugLogMaster` 会被忽略并留成垃圾键）。
        /// </summary>
        [SettingPropertyBool("调试日志总开关", RequireRestart = false,
            HintText = "开启后会输出详细调试日志（含每把混锻武器的配件与用法明细），平时建议关闭。关闭时仍会保留错误、警告与关键节点日志。默认关闭")]
        [SettingPropertyGroup("开发者选项")]
        public bool VerboseDebugLog
        {
            get { return _verboseDebugLog; }
            set
            {
                if (_verboseDebugLog == value)
                {
                    return;
                }
                _verboseDebugLog = value;
                HybridForgeModDebug.InvalidateCache();
                OnPropertyChanged(nameof(VerboseDebugLog));
            }
        }
    }
}
