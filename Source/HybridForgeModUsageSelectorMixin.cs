using System;
using System.Collections.Generic;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.ViewModels;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.WeaponCrafting.WeaponDesign;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace HybridForgeMod
{
    /// <summary>
    /// 铁匠铺「混锻」面板上的选择器：**种类 / 主用法 / 副用法 / 特性 / 握法 / 配方**（B3~B6）。
    ///
    /// ⚠️ 与属性面板里那个原生「次级用法」的区别（维护者 2026-10-06 特意指出）：
    ///   原生那个是**展示性质**的（只决定属性面板显示哪一组数值），不参与生成 —— 我们不动它。
    ///   本文件提供的是**我们自己的选择入口**：改的是 `CraftingTemplate.WeaponDescriptions`，
    ///   于是下一件造出来的武器就按所选口径生成。
    ///
    /// ⚠️⚠️ 为什么是"若干单选下拉"而不是"多选面板"：
    ///   Gauntlet 里**新控件类型**（自定义 item 模板 + Command 绑定）在本机无法预览，
    ///   写错的表现是"面板空白 / 点不动"；而 `AnimatedDropdownWidget` 这套**本项目已真机跑通**
    ///   （2026-10-06 起的两个下拉）。
    ///   ⇒ 用维度化单选表达自由度：主用法 + 副用法（组合出 bastard 形态）+ 特性（冲刺/架矛/长枪）+ 握法。
    ///
    /// 【配方】（B6）零新控件实现：**最后一个下拉**的第 0 项是「（不套用）」、最后一项是「＋ 保存当前为配方」，
    ///   中间是已存配方名 —— 选一个即套用、选最后一项即保存。不用按钮、不用输入框（项目规范也不许自建输入框）。
    /// </summary>
    [ViewModelMixin("RefreshValues")]
    public class HybridForgeModUsageSelectorMixin : BaseViewModelMixin<WeaponDesignVM>
    {
        public static HybridForgeModUsageSelectorMixin Current { get; private set; }

        /// <summary>配方下拉里「不套用」那一项的文案</summary>
        private const string PresetNoneText = "（配方）不套用";

        /// <summary>配方下拉里「保存当前」那一项的文案</summary>
        private const string PresetSaveText = "＋ 保存当前为配方";

        private HybridForgeModDropdownVM _classDropdown;
        private HybridForgeModDropdownVM _mainDropdown;
        private HybridForgeModDropdownVM _subDropdown;
        private HybridForgeModDropdownVM _traitDropdown;
        private HybridForgeModDropdownVM _gripDropdown;
        private HybridForgeModDropdownVM _presetDropdown;

        /// <summary>【B8】独立配置面板的 VM（浮层自带 DataSource，不依赖窄条的绑定基点）</summary>
        private readonly HybridForgeModConfigPanelVM _configPanel;

        /// <summary>【v1.2.0】远程混锻的简化配置面板 VM（浮层）</summary>
        private readonly HybridForgeModRangedPanelVM _rangedPanel;

        /// <summary>当前武器类型是不是「混锻」—— 下拉只在混锻下出现（维护者 2026-10-06 要求）</summary>
        private bool _isHybridSelected;

        /// <summary>【v1.2.0】当前武器类型是不是「远程混锻」</summary>
        private bool _isRangedHybridSelected;

        private static System.Reflection.FieldInfo _craftingField;
        private static bool _craftingFieldResolved;

        public HybridForgeModUsageSelectorMixin(WeaponDesignVM vm) : base(vm)
        {
            Current = this;

            _classDropdown = new HybridForgeModDropdownVM();
            _classDropdown.OnSelected = OnAnySelected;

            _mainDropdown = new HybridForgeModDropdownVM();
            _mainDropdown.OnSelected = OnAnySelected;

            _subDropdown = new HybridForgeModDropdownVM();
            _subDropdown.OnSelected = OnAnySelected;

            _traitDropdown = new HybridForgeModDropdownVM();
            _traitDropdown.OnSelected = OnAnySelected;

            _gripDropdown = new HybridForgeModDropdownVM();
            _gripDropdown.OnSelected = OnAnySelected;

            _presetDropdown = new HybridForgeModDropdownVM();
            _presetDropdown.OnSelected = OnPresetSelected;

            // ── B8：独立配置面板（与窄条下拉**共用同一个下拉 VM 与同一份真源**） ──
            _configPanel = new HybridForgeModConfigPanelVM();
            _configPanel.PresetDropdown = _presetDropdown;

            // ── v1.2.0：远程混锻的简化配置面板 ──
            _rangedPanel = new HybridForgeModRangedPanelVM();

            // 面板上的三个配方按钮 → 本实例的既有逻辑（单向跳板，见 HybridForgeModUsageSelectorCallbacks 注释）
            HybridForgeModUsageSelectorCallbacks.SaveCurrentAsPreset = OnPanelSavePreset;
            HybridForgeModUsageSelectorCallbacks.ApplySelectedPreset = OnPanelApplyPreset;
            HybridForgeModUsageSelectorCallbacks.DeleteSelectedPreset = OnPanelDeletePreset;
            HybridForgeModUsageSelectorCallbacks.RenameSelectedPreset = OnPanelRenamePreset;

            DebugLogInfo("Mixin 构造完成（种类 + 主/副/特性/握法 + 配方 + B8 配置面板）");
        }

        [DataSourceProperty]
        public HybridForgeModDropdownVM UsageClassDropdown
        {
            get { return _classDropdown; }
            set { if (_classDropdown != value) { _classDropdown = value; OnPropertyChanged(nameof(UsageClassDropdown)); } }
        }

        [DataSourceProperty]
        public HybridForgeModDropdownVM UsageMainDropdown
        {
            get { return _mainDropdown; }
            set { if (_mainDropdown != value) { _mainDropdown = value; OnPropertyChanged(nameof(UsageMainDropdown)); } }
        }

        [DataSourceProperty]
        public HybridForgeModDropdownVM UsageSubDropdown
        {
            get { return _subDropdown; }
            set { if (_subDropdown != value) { _subDropdown = value; OnPropertyChanged(nameof(UsageSubDropdown)); } }
        }

        [DataSourceProperty]
        public HybridForgeModDropdownVM UsageTraitDropdown
        {
            get { return _traitDropdown; }
            set { if (_traitDropdown != value) { _traitDropdown = value; OnPropertyChanged(nameof(UsageTraitDropdown)); } }
        }

        [DataSourceProperty]
        public HybridForgeModDropdownVM UsageGripDropdown
        {
            get { return _gripDropdown; }
            set { if (_gripDropdown != value) { _gripDropdown = value; OnPropertyChanged(nameof(UsageGripDropdown)); } }
        }

        [DataSourceProperty]
        public HybridForgeModDropdownVM UsagePresetDropdown
        {
            get { return _presetDropdown; }
            set { if (_presetDropdown != value) { _presetDropdown = value; OnPropertyChanged(nameof(UsagePresetDropdown)); } }
        }

        /// <summary>
        /// 【B8】「混锻配置」按钮打开的独立面板。
        /// ⚠️ **没有 setter**：面板 VM 由 Mixin 自己持有，XML 只读它（`DataSource="{ConfigPanel}"`）。
        /// </summary>
        [DataSourceProperty]
        public HybridForgeModConfigPanelVM ConfigPanel
        {
            get { return _configPanel; }
        }

        /// <summary>【v1.2.0】「远程混锻配置」按钮打开的简化面板（只读属性，XML 用 DataSource="{RangedPanel}"）</summary>
        [DataSourceProperty]
        public HybridForgeModRangedPanelVM RangedPanel
        {
            get { return _rangedPanel; }
        }

        /// <summary>【v1.2.0】当前模板是不是「远程混锻」（XML 用它做入口按钮 / 面板的 IsVisible）</summary>
        [DataSourceProperty]
        public bool IsRangedHybridSelected
        {
            get { return _isRangedHybridSelected; }
            set
            {
                if (_isRangedHybridSelected != value)
                {
                    _isRangedHybridSelected = value;
                    OnPropertyChanged(nameof(IsRangedHybridSelected));
                }
            }
        }

        /// <summary>
        /// 当前武器类型是不是「混锻」（XML 用它做 `IsVisible`）。
        /// ⚠️ 取"当前模板"的链路：`WeaponDesignVM` **没有**公开的模板属性 ⇒ 反射它的私有
        ///    `_crafting`（类型 `TaleWorlds.Core.Crafting`），再读公开的 `CurrentCraftingTemplate`。
        /// ⚠️ 任何一步取不到 ⇒ **保持 false**（不显示）—— 宁可少显示，也不给玩家一个点了没反应的控件。
        /// </summary>
        [DataSourceProperty]
        public bool IsHybridSelected
        {
            get { return _isHybridSelected; }
            set
            {
                if (_isHybridSelected != value)
                {
                    _isHybridSelected = value;
                    OnPropertyChanged(nameof(IsHybridSelected));
                    DebugLogInfo("混锻选中 = " + value + " ⇒ 选择器" + (value ? "显示" : "隐藏"));
                }
            }
        }

        public override void OnRefresh()
        {
            base.OnRefresh();
            UpdateHybridVisibility();
            RebuildOptions();
            // B8：把矩阵真源镜像进面板（面板自己不维护第二份选择）
            if (_configPanel != null) _configPanel.RefreshFromMatrix();
            // v1.2.0：把远程状态镜像进远程面板
            if (_rangedPanel != null) _rangedPanel.RefreshFromState();
        }

        private void UpdateHybridVisibility()
        {
            bool visible = false;
            bool rangedVisible = false;
            try
            {
                if (!_craftingFieldResolved)
                {
                    _craftingFieldResolved = true;
                    _craftingField = typeof(WeaponDesignVM).GetField("_crafting",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (_craftingField == null)
                    {
                        DebugLogWarn("反射不到 WeaponDesignVM._crafting ⇒ 选择器无法按模板显隐（一律不显示）");
                    }
                }

                Crafting crafting = (_craftingField == null || ViewModel == null)
                    ? null
                    : _craftingField.GetValue(ViewModel) as Crafting;
                if (crafting != null)
                {
                    CraftingTemplate template = crafting.CurrentCraftingTemplate;
                    visible = template != null && template.StringId == HybridForgeModPoolBuilder.TemplateId;
                    rangedVisible = template != null && template.StringId == HybridForgeModRangedState.TemplateId;
                }
            }
            catch (Exception e)
            {
                DebugLogWarn("取当前模板失败（选择器按不显示处理）：" + e.Message);
            }

            IsHybridSelected = visible;
            IsRangedHybridSelected = rangedVisible;

            foreach (HybridForgeModDropdownVM dd in AllDropdowns())
            {
                if (dd != null) dd.IsHybridSelected = visible;
            }

            // B8：面板与入口按钮同一个显隐判据
            if (_configPanel != null) _configPanel.IsHybridSelected = visible;
        }

        private IEnumerable<HybridForgeModDropdownVM> AllDropdowns()
        {
            yield return _classDropdown;
            yield return _mainDropdown;
            yield return _subDropdown;
            yield return _traitDropdown;
            yield return _gripDropdown;
            yield return _presetDropdown;
        }

        private void RebuildOptions()
        {
            try
            {
                HybridForgeModUsageMatrix.Scan();

                IReadOnlyList<WeaponClass> classes = HybridForgeModUsageMatrix.Classes;
                if (classes == null || classes.Count == 0)
                {
                    DebugLogWarn("混锻类型表为空（XML 可能还没加载好），本次不重建选项");
                    return;
                }

                // ① 种类
                string[] classTexts = ClassTexts();
                _classDropdown.SetItems(classTexts, HybridForgeModUsageMatrix.SelectedClassIndex);

                // ② 主用法（13 条非特性档案）
                HybridForgeModProfileTable.Profile[] mains = HybridForgeModProfileTable.Mains;
                string[] mainTexts = new string[mains.Length];
                int mainIndex = 0;
                for (int i = 0; i < mains.Length; i++)
                {
                    mainTexts[i] = mains[i].DisplayName;
                    if (mains[i].Key == HybridForgeModUsageMatrix.MainProfileKey) mainIndex = i;
                }
                _mainDropdown.SetItems(mainTexts, mainIndex);

                // ③ 副用法（「（无）」+ 13 条）
                string[] subTexts = SubTexts(mains);
                int subIndex = 0;
                string subKey = HybridForgeModUsageMatrix.SubProfileKey;
                for (int i = 0; i < mains.Length; i++)
                {
                    if (!string.IsNullOrEmpty(subKey) && mains[i].Key == subKey) subIndex = i + 1;
                }
                _subDropdown.SetItems(subTexts, subIndex);

                // ④ 特性（「（无）」+ 冲刺 / 架矛 / 长枪）
                HybridForgeModProfileTable.Profile[] traits = HybridForgeModProfileTable.Traits;
                string[] traitTexts = TraitTexts(traits);
                int traitIndex = 0;
                string traitKey = HybridForgeModUsageMatrix.TraitProfileKey;
                for (int i = 0; i < traits.Length; i++)
                {
                    if (!string.IsNullOrEmpty(traitKey) && traits[i].Key == traitKey) traitIndex = i + 1;
                }
                _traitDropdown.SetItems(traitTexts, traitIndex);

                // ⑤ 握法（3 档）
                _gripDropdown.SetItems(HybridForgeModProfileTable.GripNames, HybridForgeModUsageMatrix.GripIndex);

                // ⑥ 配方（不套用 / 已存配方… / ＋保存当前）
                RebuildPresetItems(-1);
            }
            catch (Exception e)
            {
                DebugLogWarn("重建选项失败：" + e.Message);
            }
        }

        private string[] ClassTexts()
        {
            IReadOnlyList<WeaponClass> classes = HybridForgeModUsageMatrix.Classes;
            string[] texts = new string[classes.Count];
            for (int i = 0; i < classes.Count; i++) texts[i] = GetClassDisplayName(classes[i]);
            return texts;
        }

        private static string[] SubTexts(HybridForgeModProfileTable.Profile[] mains)
        {
            string[] texts = new string[mains.Length + 1];
            texts[0] = "（无）";
            for (int i = 0; i < mains.Length; i++) texts[i + 1] = mains[i].DisplayName;
            return texts;
        }

        private static string[] TraitTexts(HybridForgeModProfileTable.Profile[] traits)
        {
            string[] texts = new string[traits.Length + 1];
            texts[0] = "（无）";
            for (int i = 0; i < traits.Length; i++) texts[i + 1] = traits[i].DisplayName;
            return texts;
        }

        /// <summary>配方下拉的选项：`[不套用] + 已存配方名… + [＋保存当前]`；`keepIndex = -1` 表示尽量保持当前选中</summary>
        private void RebuildPresetItems(int keepIndex)
        {
            try
            {
                HybridForgeModPresetStore.EnsureLoaded();
                IReadOnlyList<HybridForgeModPresetStore.Preset> presets = HybridForgeModPresetStore.All;

                string[] texts = new string[presets.Count + 2];
                texts[0] = PresetNoneText;
                for (int i = 0; i < presets.Count; i++) texts[i + 1] = presets[i].Name;
                texts[texts.Length - 1] = PresetSaveText;

                int index = keepIndex;
                if (index < 0 || index >= texts.Length)
                {
                    index = _presetDropdown != null ? _presetDropdown.SelectedIndex : 0;
                    if (index >= texts.Length) index = 0;
                }
                _presetDropdown.SetItems(texts, index);

                if (!HybridForgeModPresetStore.Writable)
                {
                    DebugLogWarn("配方库当前不可落盘（只在本局有效）—— 检查 Modules\\HybridForgeMod\\Configs 是否可写");
                }
            }
            catch (Exception e)
            {
                DebugLogWarn("重建配方选项失败：" + e.Message);
            }
        }

        /// <summary>
        /// 种类显示名 —— 优先用原生本地化（`str_inventory_weapon`），取不到退回枚举名。
        /// ⚠️ 2026-10-30（B15）：面板的「种类」单选已删（类型由用法推导），这份映射现在只给
        ///    `ClassTexts()` 的老下拉路径用（无 XML 引用）；保留是为了不拆死代码以外的调用点。
        /// </summary>
        internal static string GetClassDisplayName(WeaponClass weaponClass)
        {
            try
            {
                return GameTexts.FindText("str_inventory_weapon", weaponClass.ToString()).ToString();
            }
            catch
            {
                return weaponClass.ToString();
            }
        }

        // ══════════════════════ 应用选择 ══════════════════════

        /// <summary>任何一个「选择维度」下拉变了 ⇒ 把五个维度的当前选中项一起应用（幂等）</summary>
        private void OnAnySelected(int index)
        {
            try
            {
                bool ok = HybridForgeModUsageMatrix.ApplyProfileSelection(
                    _classDropdown != null ? _classDropdown.SelectedIndex : 0,
                    _mainDropdown != null ? _mainDropdown.SelectedIndex : 0,
                    _subDropdown != null ? _subDropdown.SelectedIndex : 0,
                    _traitDropdown != null ? _traitDropdown.SelectedIndex : 0,
                    _gripDropdown != null ? _gripDropdown.SelectedIndex : 0);
                if (!ok)
                {
                    DebugLogWarn("应用档案选择失败（索引越界或模板未就绪）");
                    return;
                }

                if (ViewModel != null)
                {
                    ViewModel.RefreshValues();
                }
            }
            catch (Exception e)
            {
                DebugLogWarn("应用选择时出错：" + e.Message);
            }
        }

        /// <summary>配方下拉：第 0 项 = 不套用；中间项 = 套用；最后一项 = 保存当前</summary>
        private void OnPresetSelected(int index)
        {
            try
            {
                HybridForgeModPresetStore.EnsureLoaded();
                IReadOnlyList<HybridForgeModPresetStore.Preset> presets = HybridForgeModPresetStore.All;
                int firstPreset = 1;
                int lastIndex = presets.Count + 1;

                if (index < firstPreset || index > lastIndex)
                {
                    return;
                }

                if (index == lastIndex)
                {
                    // ── 保存当前（自动命名 `种类·主用法`，同名覆盖） ──
                    HybridForgeModPresetStore.Preset saved = HybridForgeModPresetStore.Save(
                        null, CurrentClassId(), HybridForgeModUsageMatrix.MainProfileKey,
                        HybridForgeModUsageMatrix.SubProfileKey, HybridForgeModUsageMatrix.TraitProfileKey,
                        HybridForgeModUsageMatrix.GripIndex, HybridForgeModUsageMatrix.CraftCount, CurrentFeatureKeys());

                    int newIndex = firstPreset;
                    for (int i = 0; i < presets.Count; i++)
                    {
                        if (string.Equals(presets[i].Name, saved.Name, StringComparison.Ordinal))
                        {
                            newIndex = i + firstPreset;
                            break;
                        }
                    }
                    RebuildPresetItems(newIndex);
                    return;
                }

                // ── 套用已存配方 ──
                HybridForgeModPresetStore.Preset preset = presets[index - firstPreset];
                if (preset == null)
                {
                    return;
                }

                // 【B15】配方里的 `class` 是**旧版字段**：类型现在由主用法推导 ⇒ 忽略它。
                //   旧 `presets.json` 原样可读（不迁移、不报错）；只在名字对不上时留一行说明。
                if (!string.IsNullOrEmpty(preset.Class)
                    && !string.Equals(preset.Class, CurrentClassId(), StringComparison.Ordinal))
                {
                    DebugLogInfo("配方「" + preset.Name + "」的种类字段 '" + preset.Class
                        + "' 是旧版字段，已忽略（类型现在由主用法推导）");
                }
                int classIdx = 0;   // ⚠️ 已废弃入参（ApplyProfileKeys 内部按用法推导）

                // 【B8】优先按 `blocks` 套用（新格式）；旧配方由 `TryGetBlocks()` 折成
                // `[main] (+ sub) (+ trait)` ⇒ 旧 `presets.json` 原样可用。
                List<string> blocks = preset.TryGetBlocks();
                int gripIdx = preset.Grip;
                if (gripIdx < 0 || gripIdx >= HybridForgeModProfileTable.GripVariantCount) gripIdx = 0;

                if (!HybridForgeModUsageMatrix.ApplyProfileKeys(classIdx, blocks, gripIdx))
                {
                    DebugLogWarn("套用配方失败（矩阵拒绝）：「" + preset.Name + "」");
                    return;
                }

                // 锻造数量：旧配方没存这一项（Count = 0）⇒ 不动当前值，免得把玩家刚选的数冲掉
                if (preset.Count > 0)
                {
                    HybridForgeModUsageMatrix.SetCraftCount(preset.Count);
                }

                // 特性：旧配方没有 features ⇒ 不动当前勾选；有则先全部清掉再按列表勾上
                if (preset.Features != null && preset.Features.Length > 0)
                {
                    for (int fi = 0; fi < HybridForgeModUsageMatrix.FeatureKeys.Length; fi++)
                    {
                        HybridForgeModUsageMatrix.SetFeature(HybridForgeModUsageMatrix.FeatureKeys[fi], false);
                    }
                    for (int fi = 0; fi < preset.Features.Length; fi++)
                    {
                        HybridForgeModUsageMatrix.SetFeature(preset.Features[fi], true);
                    }
                }

                // 把窄条五个下拉拨到配方上（**显示用**；`SetItems` 内部抑制回调 ⇒ 不会递归应用）
                int mainIdx = IndexOfMain(HybridForgeModUsageMatrix.MainProfileKey);
                string subKey = HybridForgeModUsageMatrix.SubProfileKey;
                int subIdx = string.IsNullOrEmpty(subKey) ? 0 : IndexOfMain(subKey) + 1;
                int traitIdx = string.IsNullOrEmpty(HybridForgeModUsageMatrix.TraitProfileKey)
                    ? 0 : IndexOfTrait(HybridForgeModUsageMatrix.TraitProfileKey) + 1;

                HybridForgeModProfileTable.Profile[] mains = HybridForgeModProfileTable.Mains;
                HybridForgeModProfileTable.Profile[] traits = HybridForgeModProfileTable.Traits;

                string[] mainTexts = new string[mains.Length];
                for (int i = 0; i < mains.Length; i++) mainTexts[i] = mains[i].DisplayName;

                _classDropdown.SetItems(ClassTexts(), classIdx);
                _mainDropdown.SetItems(mainTexts, mainIdx < 0 ? 0 : mainIdx);
                _subDropdown.SetItems(SubTexts(mains), subIdx);
                _traitDropdown.SetItems(TraitTexts(traits), traitIdx);
                _gripDropdown.SetItems(HybridForgeModProfileTable.GripNames, gripIdx);

                if (ViewModel != null)
                {
                    ViewModel.RefreshValues();
                }
                DebugLogInfo("已套用配方：" + preset.Name + "｜" + preset.Summary());
            }
            catch (Exception e)
            {
                DebugLogWarn("处理配方下拉时出错：" + e.Message);
            }
        }

        // ══════════════════════ B8：面板上的配方按钮 ══════════════════════

        /// <summary>
        /// 「保存配方」（B11 修3）：先弹**原生输入框**让玩家自己命名，确认后才落盘。
        /// 维护者 2026-10-28：「配方不能命名」⇒ 默认名填 `种类·首条`（与自动命名同一套口径），
        /// 玩家可以直接回车不改，也可以自己起名；**重名会覆盖**（沿用原 Upsert 语义）。
        /// ⚠️ 弹窗用 `InformationManager.ShowTextInquiry` + `TextInquiryData`
        ///    （`ShowTextInputPrompt` 在 v1.3 不存在，这是跨版本唯一可行写法；SmithMod 同款已验证）。
        /// </summary>
        private void OnPanelSavePreset()
        {
            try
            {
                HybridForgeModPresetStore.EnsureLoaded();
                string suggested = HybridForgeModPresetStore.SuggestName(
                    CurrentClassId(), HybridForgeModUsageMatrix.MainProfileKey);
                InformationManager.ShowTextInquiry(new TextInquiryData(
                    "保存配方",
                    "给这个配方起个名字（重名会覆盖）：",
                    true,
                    true,
                    "保存",
                    "取消",
                    OnPresetNameEntered,
                    null,
                    false,
                    null,
                    string.Empty,
                    suggested));
            }
            catch (Exception e)
            {
                DebugLogWarn("打开「保存配方」命名框失败：" + e.Message);
            }
        }

        /// <summary>命名框确认回调：带着玩家输入的名字落盘</summary>
        private void OnPresetNameEntered(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name) || name.Trim().Length == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("配方名不能为空，已取消保存"));
                    return;
                }
                HybridForgeModPresetStore.Preset saved = HybridForgeModPresetStore.Save(
                    name.Trim(), CurrentClassId(), HybridForgeModUsageMatrix.SelectedProfileKeys,
                    HybridForgeModUsageMatrix.GripIndex, HybridForgeModUsageMatrix.CraftCount, CurrentFeatureKeys());
                if (saved == null)
                {
                    return;
                }
                RebuildPresetItems(IndexOfPreset(saved.Name) + 1);
                InformationManager.DisplayMessage(new InformationMessage(
                    "配方已保存：" + saved.Name, Color.FromUint(0xFF00C853)));
                DebugLogInfo("面板已保存配方：" + saved.Name + "｜" + saved.Summary());
            }
            catch (Exception e)
            {
                DebugLogWarn("面板保存配方失败：" + e.Message);
            }
        }

        /// <summary>
        /// 「改名」（B11 修3）：对**配方下拉当前选中的那条**弹输入框改名。
        /// ⚠️ 名字是配方主键 ⇒ 重名会被拒绝（`PresetStore.Rename` 里判）。
        /// </summary>
        private void OnPanelRenamePreset()
        {
            try
            {
                HybridForgeModPresetStore.EnsureLoaded();
                IReadOnlyList<HybridForgeModPresetStore.Preset> presets = HybridForgeModPresetStore.All;
                int index = _presetDropdown != null ? _presetDropdown.SelectedIndex : 0;
                if (index < 1 || index > presets.Count)
                {
                    InformationManager.DisplayMessage(new InformationMessage("先在配方下拉里选中一条要改名的配方"));
                    DebugLogWarn("改名：当前下拉项不是已存配方（index=" + index + "）");
                    return;
                }
                HybridForgeModPresetStore.Preset target = presets[index - 1];
                if (target == null)
                {
                    return;
                }
                _renamingPresetName = target.Name;
                InformationManager.ShowTextInquiry(new TextInquiryData(
                    "配方改名",
                    "新的名字（重名会被拒绝）：",
                    true,
                    true,
                    "改名",
                    "取消",
                    OnPresetRenameEntered,
                    null,
                    false,
                    null,
                    string.Empty,
                    target.Name));
            }
            catch (Exception e)
            {
                DebugLogWarn("打开「配方改名」框失败：" + e.Message);
            }
        }

        /// <summary>改名确认回调</summary>
        private void OnPresetRenameEntered(string newName)
        {
            try
            {
                string oldName = _renamingPresetName;
                _renamingPresetName = null;
                if (string.IsNullOrEmpty(newName) || newName.Trim().Length == 0)
                {
                    InformationManager.DisplayMessage(new InformationMessage("新名字不能为空，已取消改名"));
                    return;
                }
                if (HybridForgeModPresetStore.Rename(oldName, newName.Trim()))
                {
                    RebuildPresetItems(IndexOfPreset(newName.Trim()) + 1);
                    InformationManager.DisplayMessage(new InformationMessage(
                        "配方已改名：" + newName.Trim(), Color.FromUint(0xFF00C853)));
                }
                else
                {
                    InformationManager.DisplayMessage(new InformationMessage(
                        "改名失败（可能已有同名配方）"));
                }
            }
            catch (Exception e)
            {
                DebugLogWarn("配方改名失败：" + e.Message);
            }
        }

        /// <summary>改名时要改的那条（输入框是异步的，得先记住旧名字）</summary>
        private string _renamingPresetName;

        /// <summary>「套用配方」：套用下拉当前选中的那条（与窄条下拉走同一段逻辑）</summary>
        private void OnPanelApplyPreset()
        {
            int index = _presetDropdown != null ? _presetDropdown.SelectedIndex : 0;
            if (index <= 0)
            {
                DebugLogWarn("套用配方：下拉停在「不套用」上，没有可套用的配方");
                return;
            }
            OnPresetSelected(index);
        }

        /// <summary>「删除配方」：删掉下拉当前选中的那条，删完把下拉拨回「不套用」</summary>
        private void OnPanelDeletePreset()
        {
            try
            {
                HybridForgeModPresetStore.EnsureLoaded();
                IReadOnlyList<HybridForgeModPresetStore.Preset> presets = HybridForgeModPresetStore.All;
                int index = _presetDropdown != null ? _presetDropdown.SelectedIndex : 0;
                int firstPreset = 1;
                int lastPreset = presets.Count;   // 下拉里第 N+1 项是「＋保存当前」，不能删
                if (index < firstPreset || index > lastPreset)
                {
                    DebugLogWarn("删除配方：当前下拉项不是已存配方（index=" + index + "）");
                    return;
                }
                HybridForgeModPresetStore.Preset target = presets[index - firstPreset];
                if (target == null)
                {
                    return;
                }
                string name = target.Name;
                if (HybridForgeModPresetStore.Delete(name))
                {
                    RebuildPresetItems(0);
                    DebugLogInfo("面板已删除配方：" + name);
                }
            }
            catch (Exception e)
            {
                DebugLogWarn("面板删除配方失败：" + e.Message);
            }
        }

        private static int IndexOfPreset(string name)
        {
            IReadOnlyList<HybridForgeModPresetStore.Preset> presets = HybridForgeModPresetStore.All;
            for (int i = 0; i < presets.Count; i++)
            {
                if (string.Equals(presets[i].Name, name, StringComparison.Ordinal)) return i;
            }
            return 0;
        }

        /// <summary>当前勾选的特性 key 列表（存配方用；空数组 = 一个都没勾）</summary>
        private static string[] CurrentFeatureKeys()
        {
            List<string> list = new List<string>();
            for (int i = 0; i < HybridForgeModUsageMatrix.FeatureKeys.Length; i++)
            {
                if (HybridForgeModUsageMatrix.GetFeature(HybridForgeModUsageMatrix.FeatureKeys[i]))
                {
                    list.Add(HybridForgeModUsageMatrix.FeatureKeys[i]);
                }
            }
            return list.ToArray();
        }

        /// <summary>当前类型的 id（配方的旧 `class` 字段；B15 起只写不读）</summary>
        private string CurrentClassId()
        {
            try
            {
                IReadOnlyList<WeaponClass> classes = HybridForgeModUsageMatrix.Classes;
                int i = HybridForgeModUsageMatrix.SelectedClassIndex;
                if (classes != null && i >= 0 && i < classes.Count) return classes[i].ToString();
            }
            catch
            {
            }
            return null;
        }


        private static int IndexOfMain(string key)
        {
            if (string.IsNullOrEmpty(key)) return -1;
            HybridForgeModProfileTable.Profile[] mains = HybridForgeModProfileTable.Mains;
            for (int i = 0; i < mains.Length; i++)
            {
                if (string.Equals(mains[i].Key, key, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        private static int IndexOfTrait(string key)
        {
            if (string.IsNullOrEmpty(key)) return -1;
            HybridForgeModProfileTable.Profile[] traits = HybridForgeModProfileTable.Traits;
            for (int i = 0; i < traits.Length; i++)
            {
                if (string.Equals(traits[i].Key, key, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        private static void DebugLogInfo(string message)
        {
            HybridForgeModDebug.Info("UsageSelector", message);
        }

        private static void DebugLogWarn(string message)
        {
            HybridForgeModDebug.Warn("UsageSelector", message);
        }
    }
}
