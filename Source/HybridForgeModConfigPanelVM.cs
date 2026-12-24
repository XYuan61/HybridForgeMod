using System;
using System.Collections.Generic;
using System.Text;
using TaleWorlds.Library;

namespace HybridForgeMod
{
    /// <summary>
    /// 【B8 · 混锻独立配置面板】左栏一项 = 一条「可用用法」（= 一条档案）。
    ///
    /// 【它为什么长这样】
    ///   · 勾选底图**照抄原生铁匠铺的 Tier 过滤器**（`CraftingCategory.xml:43-52`）：
    ///     `ButtonWidget Brush="Crafting.Checkbox.Empty.Button"` + 子 `ImageWidget Brush="Crafting.Checkbox.Full.Button"
    ///     IsVisible="@IsSelected"` ⇒ **不新造控件**，样式与原生一致。
    ///   · `ButtonType` 保持默认（**不用 Toggle**）：Toggle 会让按钮自己翻 `IsSelected`（`ButtonWidget.cs:293-296`），
    ///     与本 mod「选择状态只由 VM 说了算」的口径冲突 ⇒ 统一走 `Command.Click="ExecuteToggle"`。
    ///
    /// ⚠️ 上限由 `HybridForgeModUsageMatrix.MaxProfileKeys` 决定；到顶时 `CanSelect=false`（原生 item 模板靠它做 `IsEnabled`）。
    /// </summary>
    public sealed class HybridForgeModUsageOptionVM : ViewModel
    {
        private readonly HybridForgeModConfigPanelVM _owner;
        private bool _isSelected;
        private bool _canSelect = true;

        /// <summary>档案键（`HybridForgeModProfileTable` 的 Key）</summary>
        internal readonly string ProfileKey;

        /// <summary>分组名（单手 / 双手 / 长杆 / 特性 / 投掷）——只用于日志排查</summary>
        internal readonly string GroupName;

        private string _name;

        [DataSourceProperty]
        public string Name
        {
            get { return _name; }
            set
            {
                if (_name != value)
                {
                    _name = value;
                    OnPropertyChanged(nameof(Name));
                }
            }
        }

        /// <summary>是否已勾选（**唯一真源在 `HybridForgeModUsageMatrix`**，这里只是镜像）</summary>
        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected == value)
                {
                    return;
                }
                _isSelected = value;
                OnPropertyChanged(nameof(IsSelected));
                if (_owner != null)
                {
                    _owner.OnOptionToggled(this, value);
                }
            }
        }

        /// <summary>还能不能再勾（到上限时为 false ⇒ 按钮置灰）</summary>
        [DataSourceProperty]
        public bool CanSelect
        {
            get { return _canSelect; }
            set
            {
                if (_canSelect != value)
                {
                    _canSelect = value;
                    OnPropertyChanged(nameof(CanSelect));
                }
            }
        }

        internal HybridForgeModUsageOptionVM(HybridForgeModConfigPanelVM owner, string key, string name, string group)
        {
            _owner = owner;
            ProfileKey = key;
            GroupName = group;
            _name = name;
        }

        /// <summary>点击命令（XML: `Command.Click="ExecuteToggle"`）</summary>
        public void ExecuteToggle()
        {
            IsSelected = !IsSelected;
        }

        /// <summary>外部同步用（不回触发 owner 回调）</summary>
        internal void SetSilently(bool value)
        {
            if (_isSelected == value)
            {
                return;
            }
            _isSelected = value;
            OnPropertyChanged(nameof(IsSelected));
        }
    }

    /// <summary>
    /// 【B8】右栏一项 = 一条「已选用法」。
    /// `Index` 在**每次重建列表**时按新顺序重算 ⇒ 不缓存旧下标（移动/删除后整表重建）。
    /// </summary>
    public sealed class HybridForgeModChosenVM : ViewModel
    {
        private readonly HybridForgeModConfigPanelVM _owner;
        private int _index;
        private string _orderText;
        private string _name;

        [DataSourceProperty]
        public int Index
        {
            get { return _index; }
            set
            {
                if (_index != value)
                {
                    _index = value;
                    OnPropertyChanged(nameof(Index));
                }
            }
        }

        /// <summary>显示序号（"1." 这种；顺序即优先级）</summary>
        [DataSourceProperty]
        public string OrderText
        {
            get { return _orderText; }
            set
            {
                if (_orderText != value)
                {
                    _orderText = value;
                    OnPropertyChanged(nameof(OrderText));
                }
            }
        }

        [DataSourceProperty]
        public string Name
        {
            get { return _name; }
            set
            {
                if (_name != value)
                {
                    _name = value;
                    OnPropertyChanged(nameof(Name));
                }
            }
        }

        internal HybridForgeModChosenVM(HybridForgeModConfigPanelVM owner, int index, string name)
        {
            _owner = owner;
            _index = index;
            // 【B16】不再有「主 / 副」：放开组合后一律 1. 2. 3.（顺序仍表示优先级）
            _orderText = (index + 1).ToString();
            _name = name;
        }

        public void ExecuteMoveUp()
        {
            if (_owner != null) _owner.MoveChosen(_index, -1);
        }

        public void ExecuteMoveDown()
        {
            if (_owner != null) _owner.MoveChosen(_index, +1);
        }

        public void ExecuteRemove()
        {
            if (_owner != null) _owner.RemoveChosenAt(_index);
        }
    }

    /// <summary>
    /// 【B8】「特性与握法」栏的一个勾选项：
    /// · `wide` = 宽握（`WeaponFlags.WideGrip`）· `idle` = 骑马时双手闲置（`WeaponFlags.TwoHandIdleOnMount`）
    ///   —— 这两项**不挑档案**，由 `HybridForgeModItemUsagePatch.InitPostfix` 在生成时并进组件 flags；
    /// · `reversed` / `center` = 握法两档，**互斥**（都不勾 = 正常持握）⇒ 走描述符 id 后缀，不是 flags。
    /// </summary>
    public sealed class HybridForgeModToggleVM : ViewModel
    {
        private readonly HybridForgeModConfigPanelVM _owner;
        private bool _isChecked;
        private string _name;

        /// <summary>`wide` / `idle` / `reversed` / `center`</summary>
        internal readonly string Key;

        [DataSourceProperty]
        public string Name
        {
            get { return _name; }
            set
            {
                if (_name != value)
                {
                    _name = value;
                    OnPropertyChanged(nameof(Name));
                }
            }
        }

        [DataSourceProperty]
        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (_isChecked == value)
                {
                    return;
                }
                _isChecked = value;
                OnPropertyChanged(nameof(IsChecked));
                if (_owner != null)
                {
                    _owner.OnToggleChanged(this, value);
                }
            }
        }

        internal HybridForgeModToggleVM(HybridForgeModConfigPanelVM owner, string key, string name)
        {
            _owner = owner;
            Key = key;
            _name = name;
        }

        public void ExecuteToggle()
        {
            IsChecked = !IsChecked;
        }

        internal void SetSilently(bool value)
        {
            if (_isChecked == value)
            {
                return;
            }
            _isChecked = value;
            OnPropertyChanged(nameof(IsChecked));
        }
    }

    /// <summary>
    /// 【B8】「混锻 · 自由配置」面板根 VM。
    ///
    /// 【数据流（单向，不各存一份）】
    ///   面板 → `HybridForgeModUsageMatrix`（唯一真源）→ 下次 `Refresh` 再把状态镜像回各个 item VM。
    ///   ⚠️ 绝对不在这里维护"第二份选择"：那会和五行下拉互相覆盖（B8 与下拉并存期最容易出的 bug）。
    ///
    /// 【为什么 5 个独立列表而不是一个嵌套列表】
    ///   原生 `ItemTemplate` 嵌套（列表套列表）在 UIExtenderEx 插进来的 Prefab 里更容易踩绑定基点问题
    ///   （`{X}` 是相对上一级 DataSource 求值，2026-10-06 踩过一次）；5 个平铺列表各自绑一个
    ///   `MBBindingList` 最笨也最稳，档案总数只有 16 条，控件量可控。
    /// </summary>
    public sealed class HybridForgeModConfigPanelVM : ViewModel
    {
        private const string LogTag = "面板";

        /// <summary>左栏标题下用的分组顺序（与 `HybridForgeModProfileTable.Profile.Group` 一字不差）</summary>
        private static readonly string[] GroupOrder = new string[] { "单手", "双手", "长杆", "特性", "投掷" };


        /// <summary>【B13】「挂载位置」单选列表（不指定 / 左腰 / 右腰 / 背上，与武器类型无关）</summary>
        private readonly MBBindingList<HybridForgeModHolsterOptionVM> _holsterOptions = new MBBindingList<HybridForgeModHolsterOptionVM>();

        /// <summary>锻造数量（投掷武器一次造几根）—— 单选，值即根数</summary>
        private static readonly int[] CraftCountChoices = new int[] { 1, 2, 3, 4, 6, 8 };
        private readonly MBBindingList<HybridForgeModCraftCountOptionVM> _craftCountOptions = new MBBindingList<HybridForgeModCraftCountOptionVM>();

        private readonly MBBindingList<HybridForgeModUsageOptionVM> _oneHanded = new MBBindingList<HybridForgeModUsageOptionVM>();
        private readonly MBBindingList<HybridForgeModUsageOptionVM> _twoHanded = new MBBindingList<HybridForgeModUsageOptionVM>();
        private readonly MBBindingList<HybridForgeModUsageOptionVM> _polearm = new MBBindingList<HybridForgeModUsageOptionVM>();
        private readonly MBBindingList<HybridForgeModUsageOptionVM> _traits = new MBBindingList<HybridForgeModUsageOptionVM>();
        private readonly MBBindingList<HybridForgeModUsageOptionVM> _throwing = new MBBindingList<HybridForgeModUsageOptionVM>();
        private readonly MBBindingList<HybridForgeModChosenVM> _chosen = new MBBindingList<HybridForgeModChosenVM>();
        private readonly MBBindingList<HybridForgeModToggleVM> _toggles = new MBBindingList<HybridForgeModToggleVM>();
        /// <summary>7 个特性拆两列显示（左 4 / 右 3）：卡片高度有限，一列 7 行会顶出卡片</summary>
        private readonly MBBindingList<HybridForgeModToggleVM> _featureLeft = new MBBindingList<HybridForgeModToggleVM>();
        private readonly MBBindingList<HybridForgeModToggleVM> _featureRight = new MBBindingList<HybridForgeModToggleVM>();

        /// <summary>左列占前 4 个特性（索引 0~3），右列接后面 3 个（4~6）</summary>
        private const int FeatureLeftCount = 4;

        /// <summary>key → item VM（同步状态用）</summary>
        private readonly Dictionary<string, HybridForgeModUsageOptionVM> _optionByKey =
            new Dictionary<string, HybridForgeModUsageOptionVM>(StringComparer.Ordinal);

        private bool _isOpen;
        private bool _isHybridSelected;
        private bool _isBuilt;
        private string _summaryText;
        private string _previewText;
        private string _previewFlagsText;

        /// <summary>配方下拉（复用 B6 的下拉 VM）</summary>
        private HybridForgeModDropdownVM _presetDropdown;

        /// <summary>内置的两个 flags 勾选（界面上固定存在）</summary>

        // ══════════════════════ 对外属性 ══════════════════════

        [DataSourceProperty]
        public bool IsOpen
        {
            get { return _isOpen; }
            set
            {
                if (_isOpen != value)
                {
                    _isOpen = value;
                    OnPropertyChanged(nameof(IsOpen));
                }
            }
        }

        /// <summary>当前武器类型是不是「混锻」（决定入口按钮与整块面板显示与否）</summary>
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
                }
            }
        }

        /// <summary>右栏底部一行摘要（"已选 3 条 · 上限 6"」这种）</summary>
        [DataSourceProperty]
        public string SummaryText
        {
            get { return _summaryText; }
            set
            {
                if (_summaryText != value)
                {
                    _summaryText = value;
                    OnPropertyChanged(nameof(SummaryText));
                }
            }
        }

        /// <summary>
        /// 【B9】预览第一行：**这套组合会生成哪几条用法、按什么顺序**（显示名，不是内部 key）。
        /// 形如 `3 条用法：单手（剑） → 双手（斧） → 骑枪冲刺`。
        /// ⚠️ 只读展示，不参与真源 —— 真源永远是 `HybridForgeModUsageMatrix.SelectedProfileKeys`。
        /// </summary>
        [DataSourceProperty]
        public string PreviewText
        {
            get { return _previewText; }
            set
            {
                if (_previewText != value)
                {
                    _previewText = value;
                    OnPropertyChanged(nameof(PreviewText));
                }
            }
        }

        /// <summary>【B9】预览第二行：握法 + 两个额外 flags（宽握 / 骑马时双手闲置）</summary>
        [DataSourceProperty]
        public string PreviewFlagsText
        {
            get { return _previewFlagsText; }
            set
            {
                if (_previewFlagsText != value)
                {
                    _previewFlagsText = value;
                    OnPropertyChanged(nameof(PreviewFlagsText));
                }
            }
        }

        /// <summary>【B13】挂载位置（单选）。XML 用 `DataSource="{HolsterOptions}"` + `Command.Click="ExecuteSelect"`</summary>
        [DataSourceProperty]
        public MBBindingList<HybridForgeModHolsterOptionVM> HolsterOptions { get { return _holsterOptions; } }

        /// <summary>锻造数量（1/2/3/4/6/8）。XML 用 `DataSource="{CraftCountOptions}"` + `Command.Click="ExecuteSelect"`</summary>
        [DataSourceProperty]
        public MBBindingList<HybridForgeModCraftCountOptionVM> CraftCountOptions { get { return _craftCountOptions; } }


        [DataSourceProperty]
        public MBBindingList<HybridForgeModUsageOptionVM> OneHandedOptions { get { return _oneHanded; } }

        [DataSourceProperty]
        public MBBindingList<HybridForgeModUsageOptionVM> TwoHandedOptions { get { return _twoHanded; } }

        [DataSourceProperty]
        public MBBindingList<HybridForgeModUsageOptionVM> PolearmOptions { get { return _polearm; } }

        [DataSourceProperty]
        public MBBindingList<HybridForgeModUsageOptionVM> TraitOptions { get { return _traits; } }

        [DataSourceProperty]
        public MBBindingList<HybridForgeModUsageOptionVM> ThrowingOptions { get { return _throwing; } }

        [DataSourceProperty]
        public MBBindingList<HybridForgeModChosenVM> ChosenOptions { get { return _chosen; } }

        [DataSourceProperty]
        public MBBindingList<HybridForgeModToggleVM> Toggles { get { return _toggles; } }

        /// <summary>特性左列（破盾 / 击倒 / 击落马 / 钩）</summary>
        public MBBindingList<HybridForgeModToggleVM> FeatureTogglesLeft { get { return _featureLeft; } }

        /// <summary>特性右列（破防 / 民用 / 隐蔽）</summary>
        public MBBindingList<HybridForgeModToggleVM> FeatureTogglesRight { get { return _featureRight; } }

        /// <summary>配方下拉：`[不套用] + 已存配方… + [＋保存当前]`，与窄条上那个是**同一个 VM 类型**</summary>
        [DataSourceProperty]
        public HybridForgeModDropdownVM PresetDropdown
        {
            get { return _presetDropdown; }
            set
            {
                if (_presetDropdown != value)
                {
                    _presetDropdown = value;
                    OnPropertyChanged(nameof(PresetDropdown));
                }
            }
        }

        /// <summary>配方是不是可落盘（不可写时界面提示"仅本次有效"）</summary>
        [DataSourceProperty]
        public bool PresetWritable
        {
            get { return HybridForgeModPresetStore.Writable; }
        }

        // ══════════════════════ 命令（XML: Command.Click=…） ══════════════════════

        /// <summary>入口按钮：开 / 关面板（XML 里挂在窄条的「混锻配置」上）</summary>
        public void ExecuteTogglePanel()
        {
            IsOpen = !IsOpen;
            if (IsOpen)
            {
                RefreshFromMatrix();
                // 【B9】判据：这条日志就是"到底点不点得到"的唯一证据（点不到 ⇒ 绝不会出现）
                HybridForgeModDebug.Always(LogTag, "已打开：档案 " + _optionByKey.Count + " 条 / 已选 "
                    + HybridForgeModUsageMatrix.SelectedProfileKeys.Count + " 条");
            }
            else
            {
                HybridForgeModDebug.Always(LogTag, "已关闭");
            }
        }

        public void ExecuteClosePanel()
        {
            if (IsOpen)
            {
                HybridForgeModDebug.Always(LogTag, "已关闭");
            }
            IsOpen = false;
        }

        /// <summary>
        /// 【B9】一键回到**出厂默认**：单手（剑）+ 双手（剑），握法「正常持握」，两个额外 flags 清零。
        /// ⚠️ 刻意不做成"清空列表" —— 空列表会被矩阵兜底成单用法（等于行为退化，
        ///    见 `HybridForgeModUsageMatrix` 默认值那段的实测记录）。
        /// </summary>
        public void ExecuteResetAll()
        {
            try
            {
                HybridForgeModUsageMatrix.ResetToDefault();
                HybridForgeModDebug.Always(LogTag, "已重置为出厂默认：单手（剑）+ 双手（剑）｜握法=正常持握｜额外 flags=无");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "重置失败：" + e.Message);
            }
            RefreshFromMatrix();
        }

        public void ExecuteSavePreset()
        {
            ApplyAndThen(delegate
            {
                HybridForgeModUsageSelectorCallbacks.Invoke(
                    HybridForgeModUsageSelectorCallbacks.SaveCurrentAsPreset, "保存配方");
            });
        }

        public void ExecuteApplyPreset()
        {
            ApplyAndThen(delegate
            {
                HybridForgeModUsageSelectorCallbacks.Invoke(
                    HybridForgeModUsageSelectorCallbacks.ApplySelectedPreset, "套用配方");
            });
        }

        public void ExecuteDeletePreset()
        {
            ApplyAndThen(delegate
            {
                HybridForgeModUsageSelectorCallbacks.Invoke(
                    HybridForgeModUsageSelectorCallbacks.DeleteSelectedPreset, "删除配方");
            });
        }

        /// <summary>
        /// 【B13】选中挂载位置（单选）。**只改矩阵状态**；
        /// 真正落到武器上是在生成时（`LazyPoolPatch.ApplyHolster` 把当前选择记进这把武器的存档记录）。
        /// ⚠️ 与武器类型**完全解耦**：不按 `WeaponClass` 查表，玩家选什么就是什么。
        /// </summary>
        /// <summary>选中一个锻造数量档位</summary>
        internal void SelectCraftCount(int count)
        {
            try
            {
                HybridForgeModUsageMatrix.SetCraftCount(count);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "设置锻造数量失败：" + e.Message);
            }
            RefreshCraftCountSelection();
        }

        internal void RefreshCraftCountSelection()
        {
            int current = HybridForgeModUsageMatrix.CraftCount;
            for (int i = 0; i < _craftCountOptions.Count; i++)
            {
                _craftCountOptions[i].SetSelected(_craftCountOptions[i].Count == current);
            }
        }

        internal void SelectHolster(int mode)
        {
            HybridForgeModUsageMatrix.HolsterMode = mode;
            HybridForgeModDebug.Always(LogTag, "挂载位置 → " + HybridForgeModUsageMatrix.HolsterModeName(mode)
                + "（对之后造的武器生效；已造好的武器不变）");
            RefreshFromMatrix();
        }

        /// <summary>【B11 修3】改名（对配方下拉当前选中的那条；输入框由 Mixin 弹）</summary>
        public void ExecuteRenamePreset()
        {
            ApplyAndThen(delegate
            {
                HybridForgeModUsageSelectorCallbacks.Invoke(
                    HybridForgeModUsageSelectorCallbacks.RenameSelectedPreset, "改名");
            });
        }

        // ══════════════════════ 构建与同步 ══════════════════════

        internal HybridForgeModConfigPanelVM()
        {
            // 这一栏的两个开关都收回了：
            //   · 「骑马时双手闲置」⇒ 改成按用法手数绑定（双手档自带 `TwoHandIdleOnMount`）；
            //   · 「宽握」⇒ 收回（长杆档自带 `WideGrip`，是否长杆不再由玩家开关决定）。
            //   ⇒ `Toggles` 目前为空，prefab 的 `{Toggles}` 列表自动不显示。

            // 7 个特性（前 5 个是 WeaponFlags、后 2 个是 ItemFlags；可任意组合）——分两列铺
            for (int f = 0; f < HybridForgeModUsageMatrix.FeatureKeys.Length; f++)
            {
                HybridForgeModToggleVM toggle = new HybridForgeModToggleVM(
                    this,
                    HybridForgeModUsageMatrix.FeatureKeys[f],
                    HybridForgeModUsageMatrix.FeatureNames[f]);
                if (f < FeatureLeftCount)
                {
                    _featureLeft.Add(toggle);
                }
                else
                {
                    _featureRight.Add(toggle);
                }
            }

            // 锻造数量 6 档（只对投掷武器生效）
            for (int i = 0; i < CraftCountChoices.Length; i++)
            {
                _craftCountOptions.Add(new HybridForgeModCraftCountOptionVM(this, CraftCountChoices[i]));
            }

            // 【B13】挂载位置 4 项（不依赖游戏数据表，构造时直接建）
            for (int m = 0; m < HybridForgeModUsageMatrix.HolsterModeCount; m++)
            {
                _holsterOptions.Add(new HybridForgeModHolsterOptionVM(
                    this, m, HybridForgeModUsageMatrix.HolsterModeName(m)));
            }

            BuildOnce();
        }

        /// <summary>档案表是**启动期一次性**建好的常量表 ⇒ 列表只建一次（不进任何每帧路径）</summary>
        private void BuildOnce()
        {
            if (_isBuilt)
            {
                return;
            }
            _isBuilt = true;

            try
            {
                IReadOnlyList<HybridForgeModProfileTable.Profile> all = HybridForgeModProfileTable.All;
                for (int i = 0; i < all.Count; i++)
                {
                    HybridForgeModProfileTable.Profile profile = all[i];
                    if (profile == null || string.IsNullOrEmpty(profile.Key))
                    {
                        continue;
                    }
                    // 【2026-11-08 合并批次】隐藏档案（旧 key）只做存档/配方兼容，不进面板可选列表
                    if (!profile.PanelVisible)
                    {
                        continue;
                    }
                    // 【2026-10-28】把「宽握」直接标在用法名字后面 —— 取代原来那个"加 flag 不改动作"的勾选。
                    // ⚠️ 原版 `WideGrip` = 长杆判定，只有 polearm 那几条带；这里标的是**描述符级事实**，不是玩家选项。
                    string shownName = profile.IsWideGrip
                        ? profile.DisplayName + "（宽握）"
                        : profile.DisplayName;
                    HybridForgeModUsageOptionVM item =
                        new HybridForgeModUsageOptionVM(this, profile.Key, shownName, profile.Group);
                    _optionByKey[profile.Key] = item;
                    TargetListFor(profile.Group).Add(item);
                }
                HybridForgeModDebug.Always(LogTag, "面板已构建：" + (_oneHanded.Count + _twoHanded.Count + _polearm.Count + _traits.Count + _throwing.Count) + " 档案 → 单手 " + _oneHanded.Count
                    + " / 双手 " + _twoHanded.Count + " / 长杆 " + _polearm.Count
                    + " / 特性 " + _traits.Count + " / 投掷 " + _throwing.Count);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Error(LogTag, "面板构建失败（界面将只有空列表）：" + e);
            }
        }

        private MBBindingList<HybridForgeModUsageOptionVM> TargetListFor(string group)
        {
            if (group == "单手") return _oneHanded;
            if (group == "双手") return _twoHanded;
            if (group == "长杆") return _polearm;
            if (group == "特性") return _traits;
            if (group == "投掷") return _throwing;
            // 未知分组：塞进单手（宁可多一条也不要静默丢掉一条档案）
            HybridForgeModDebug.Warn(LogTag, "档案分组不认识：'" + group + "' ⇒ 归到「单手」一栏");
            return _oneHanded;
        }

        /// <summary>
        /// 把矩阵里的**真源**镜像到界面。每次刷新都调（下拉改动 / 面板改动 / 打开面板）。
        /// ⚠️ 全部走 `SetSilently`，**不回调** ⇒ 不会出现"同步一次就重新应用一次选择"的死循环。
        /// </summary>
        internal void RefreshFromMatrix()
        {
            RefreshCraftCountSelection();
            try
            {
                IList<string> keys = HybridForgeModUsageMatrix.SelectedProfileKeys;
                var set = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < keys.Count; i++)
                {
                    if (!string.IsNullOrEmpty(keys[i])) set.Add(keys[i]);
                }


                // 【B11】特性上限：维护者 2026-10-28 定案「副用法可以是用法也可以是特性，特性最多 2 条」
                int traitSelected = 0;
                for (int i = 0; i < keys.Count; i++)
                {
                    if (HybridForgeModUsageMatrix.IsTraitKey(keys[i]))
                    {
                        traitSelected++;
                    }
                }
                int usageCount = keys.Count - traitSelected;

                foreach (KeyValuePair<string, HybridForgeModUsageOptionVM> pair in _optionByKey)
                {
                    bool sel = set.Contains(pair.Key);
                    // 宽握档会连带挂单手套 ⇒ 「长杆（单手）」那一格不该跟着亮
                    if (pair.Key == "polearm_1h") sel = sel && !set.Contains("polearm");
                    pair.Value.SetSilently(sel);
                    // 【B11 修2】**一律可点**：满 2 条时点击 = 自动替换副用法（`OnOptionToggled` 里做）。
                    //   ⚠️ 曾经按「已满 / 特性满」置灰，结果和"不能删"一起构成死锁。
                    //   ⚠️ 2026-10-28 曾经短暂把「投掷」置灰过（误解了发布口径）—— **投掷用法本身是正常的，不要再置灰**。
                    pair.Value.CanSelect = true;
                }

                // 【B13】挂载位置：镜像矩阵当前选择（4 项构造时就建好）
                int holsterMode = HybridForgeModUsageMatrix.HolsterMode;
                for (int i = 0; i < _holsterOptions.Count; i++)
                {
                    _holsterOptions[i].SetSelected(i == holsterMode);
                }


                RebuildChosen(keys);
                // 【2026-10-28】宽握 / 反持 / 重心握 三个开关已删（见构造函数注释），只镜像剩这一个

            for (int f = 0; f < _featureLeft.Count; f++)
            {
                _featureLeft[f].SetSilently(
                    HybridForgeModUsageMatrix.GetFeature(HybridForgeModUsageMatrix.FeatureKeys[f]));
            }
            for (int f = 0; f < _featureRight.Count; f++)
            {
                _featureRight[f].SetSilently(
                    HybridForgeModUsageMatrix.GetFeature(
                        HybridForgeModUsageMatrix.FeatureKeys[FeatureLeftCount + f]));
            }

                // 【B17】摘要只报数量（挂载名在「挂载位置」那一行本身就能看到）
                SummaryText = "用法 " + usageCount + " · 特性 " + traitSelected;
                PreviewText = BuildPreviewText(keys);
                PreviewFlagsText = BuildPreviewFlagsText();
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "面板同步失败（界面可能陈旧）：" + e.Message);
            }
        }

        /// <summary>【B9】预览第一行：按顺序列出这套组合会生成的用法（显示名，不是内部 key）</summary>
        private static string BuildPreviewText(IList<string> keys)
        {
            var sb = new StringBuilder();
            // 宽握档会连带挂单手套 ⇒ 计数时把那一条减掉（与下面的跳过保持一致）
            int effectiveCount = keys.Count;
            if (keys.Contains("polearm") && keys.Contains("polearm_1h")) effectiveCount--;
            sb.Append(effectiveCount).Append(" 条用法：");
            // 【B16】最多显示 6 条，其余折成「…等 N 条」（16 条全选时不撑爆右栏）
            int shown = 0;
            for (int i = 0; i < keys.Count && shown < 6; i++)
            {
                if (i > 0) sb.Append(" → ");
                HybridForgeModProfileTable.Profile profile;
                if (keys[i] == "polearm_1h" && keys.Contains("polearm")) continue;   // 宽握档带进来的，不重复显示
                string name = keys[i];
                if (HybridForgeModProfileTable.TryGet(keys[i], out profile) && profile != null)
                {
                    name = profile.DisplayName;
                }
                sb.Append(name);
                shown++;
            }
            if (keys.Count > shown) sb.Append(" … 等 ").Append(keys.Count).Append(" 条");
            return sb.ToString();
        }

        /// <summary>
        /// 【B40】预览第二段（三行）：握法+开关 / 勾选的特性 / 挂载位置+数量。
        /// 维护者 2026-11-08：「这个位置作用应该是显示目前的选项给予的效果吧。内容不全」。
        /// ⚠️ 用 \n 分行（TextWidget 支持多行，配合 CoverChildren 高度）。
        /// </summary>
        private static string BuildPreviewFlagsText()
        {
            int grip = HybridForgeModUsageMatrix.GripIndex;
            string gripName = (grip >= 0 && grip < HybridForgeModProfileTable.GripNames.Length)
                ? HybridForgeModProfileTable.GripNames[grip] : "正常持握";

            var sb = new StringBuilder();
            // 第 1 行：握法（宽握 / 闲置两个开关已收回，只剩握法本身）
            sb.Append(gripName);

            // 第 2 行：勾选的特性（短名，一行放得下）
            sb.Append('\n').Append("特性：");
            bool anyFeature = false;
            for (int f = 0; f < HybridForgeModUsageMatrix.FeatureKeys.Length; f++)
            {
                if (!HybridForgeModUsageMatrix.GetFeature(HybridForgeModUsageMatrix.FeatureKeys[f]))
                {
                    continue;
                }
                if (anyFeature) sb.Append(" · ");
                sb.Append(HybridForgeModUsageMatrix.FeatureShortNames[f]);
                anyFeature = true;
            }
            if (!anyFeature) sb.Append("无");

            // 第 3 行：挂载位置 + 锻造数量
            sb.Append('\n').Append("挂载：")
              .Append(HybridForgeModUsageMatrix.HolsterModeName(HybridForgeModUsageMatrix.HolsterMode))
              .Append(" · 数量：").Append(HybridForgeModUsageMatrix.CraftCount).Append(" 根");

            return sb.ToString();
        }

        private void RebuildChosen(IList<string> keys)
        {
            _chosen.Clear();
            for (int i = 0; i < keys.Count; i++)
            {
                HybridForgeModProfileTable.Profile profile;
                string name = keys[i];
                if (HybridForgeModProfileTable.TryGet(keys[i], out profile) && profile != null)
                {
                    name = profile.DisplayName;
                }
                _chosen.Add(new HybridForgeModChosenVM(this, i, name));
            }
        }

        // ══════════════════════ item → 真源 的回调 ══════════════════════

        /// <summary>左栏某条被勾 / 取消</summary>
        internal void OnOptionToggled(HybridForgeModUsageOptionVM item, bool selected)
        {
            if (item == null)
            {
                return;
            }
            List<string> keys = new List<string>(HybridForgeModUsageMatrix.SelectedProfileKeys);
            keys.Remove(item.ProfileKey);
            if (selected)
            {
                // 【B16】放开组合：勾选即追加，不再自动替换、不再按特性置灰。
                //   只有真的到 16 条（全部档案）才拒绝 —— 正常勾选到不了。
                if (keys.Count >= HybridForgeModUsageMatrix.MaxProfileKeys)
                {
                    HybridForgeModDebug.Warn(LogTag, "已选 " + keys.Count + " 条，达到上限 "
                        + HybridForgeModUsageMatrix.MaxProfileKeys + "，忽略勾选：" + item.Name);
                    item.SetSilently(false);
                    return;
                }
                // 【B22】互斥组：纯挥 ↔ 纯刺（同一只手内）只能选一条
                //   选了新的 ⇒ 同组里已选的那条自动摘掉，面板上它会自己弹起来。
                string excl = HybridForgeModProfileTable.GetExclusiveGroup(item.ProfileKey);
                if (!string.IsNullOrEmpty(excl))
                {
                    for (int i = keys.Count - 1; i >= 0; i--)
                    {
                        if (HybridForgeModProfileTable.GetExclusiveGroup(keys[i]) == excl)
                        {
                            HybridForgeModDebug.Always(LogTag, "互斥组「" + excl + "」：选「" + item.Name
                                + "」⇒ 自动取消「" + keys[i] + "」");
                            keys.RemoveAt(i);
                        }
                    }
                }
                keys.Add(item.ProfileKey);
            }

            // ⭐ 长杆两档互斥（面板二选一）：
            //   「长杆（宽握）」勾上 ⇒ 同时挂双手套 + 单手套（引擎按左手有无盾自动挑）；
            //   「长杆（单手）」勾上 ⇒ 只挂单手套。
            if (item.ProfileKey == "polearm")
            {
                if (selected)
                {
                    if (!keys.Contains("polearm_1h")) keys.Add("polearm_1h");   // 宽握档要带上单手套
                }
                else
                {
                    keys.Remove("polearm_1h");                                   // 取消宽握 ⇒ 单手套一并摘掉
                }
            }
            else if (item.ProfileKey == "polearm_1h" && selected)
            {
                keys.Remove("polearm");                                          // 选单手 ⇒ 退掉宽握档
            }

            ApplyKeys(keys);
        }

        internal void OnToggleChanged(HybridForgeModToggleVM toggle, bool value)
        {
            if (toggle == null)
            {
                return;
            }
            try
            {
                {

                    // 7 个特性（含民用/隐蔽）统一走 SetFeature
                    HybridForgeModUsageMatrix.SetFeature(toggle.Key, value);
                }
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "切换『" + toggle.Name + "』失败：" + e.Message);
            }
            RefreshFromMatrix();
        }

        internal void MoveChosen(int index, int delta)
        {
            List<string> keys = new List<string>(HybridForgeModUsageMatrix.SelectedProfileKeys);
            int target = index + delta;
            if (index < 0 || index >= keys.Count || target < 0 || target >= keys.Count)
            {
                return;
            }
            // 【B48】只有**被动用法**不能作主用法；其余特性（旧「长枪」这类）可以。
            //   ⚠️ 判据与 `ApplyProfileKeys` 同源（读用法集 `passive_usage` flag），别再按 `IsTraitKey` 一刀切 ——
            //   两处口径不一致时，面板会挡住真源允许的事（玩家看到按钮"点了没反应"）。
            if (target == 0 && HybridForgeModProfileTable.IsPassiveUsageProfile(keys[index]))
            {
                HybridForgeModDebug.Warn(LogTag, "被动用法不能作主用法 ⇒ 不能排到第 1 位");
                return;
            }
            string tmp = keys[index];
            keys[index] = keys[target];
            keys[target] = tmp;
            ApplyKeys(keys);
        }


        internal void RemoveChosenAt(int index)
        {
            List<string> keys = new List<string>(HybridForgeModUsageMatrix.SelectedProfileKeys);
            if (index < 0 || index >= keys.Count)
            {
                return;
            }
            keys.RemoveAt(index);
            // 【B11 修2】允许删到 1 条 —— 「一主一副」是**目标**不是编辑闸；
            //   原先把下限设成 2 条 ⇒ 删也删不掉、勾也勾不上，直接死锁（真机日志连刷 5 条「不能删」）。
            //   这里只守住两条硬线：至少剩 1 条；剩下的必须还有一条**非被动**用法（被动不能作主用法）。
            if (keys.Count == 0)
            {
                HybridForgeModDebug.Warn(LogTag, "已选列表被清空 ⇒ 至少保留一条用法");
                return;
            }
            // 【B48】删完必须还留得下一条**可作主用法**的（= 非被动用法）。
            //   ⚠️ 判据从 B11 的「非特性」收窄成「非被动」：旧「长枪」这类特性可以单独作主用法。
            bool hasPrimaryCapable = false;
            for (int i = 0; i < keys.Count; i++)
            {
                if (!HybridForgeModProfileTable.IsPassiveUsageProfile(keys[i])) { hasPrimaryCapable = true; break; }
            }
            if (!hasPrimaryCapable)
            {
                HybridForgeModDebug.Warn(LogTag, "只剩被动用法了 ⇒ 至少要保留一条可作主用法的用法");
                return;
            }
            ApplyKeys(keys);
        }


        /// <summary>把新选择交给矩阵（唯一真源），然后镜像回来</summary>
        private void ApplyKeys(List<string> keys)
        {
            // ⚠️ 第一个参数是 B15 之前"玩家选种类"的遗留入参：现在类型由用法推导，传 0 只是占位
            HybridForgeModUsageMatrix.ApplyProfileKeys(0, keys,
                HybridForgeModUsageMatrix.GripIndex);
            RefreshFromMatrix();
        }

        /// <summary>配方按钮要"先落定当前选择再动配方"（否则保存的可能是上一次的配置）</summary>
        private void ApplyAndThen(Action action)
        {
            try
            {
                RefreshFromMatrix();
                action();
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "配方操作失败：" + e.Message);
            }
            RefreshFromMatrix();
        }

        /// <summary>给日志/排查用的一行摘要</summary>
        internal string Describe()
        {
            var sb = new StringBuilder();
            IList<string> keys = HybridForgeModUsageMatrix.SelectedProfileKeys;
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0) sb.Append(" + ");
                sb.Append(keys[i]);
            }
            return sb.ToString();
        }
    }


    /// <summary>
    /// 【B13】「挂载位置」的一项（**单选**）。
    ///
    /// 维护者 2026-10-28：「我们目前的应该是完全解耦，就是说纯自定义位置，不管类型」。
    /// ⇒ 位置**不再由武器类型推**（B11 那版按 `WeaponClass` 查表，已废弃），
    ///   玩家在面板里选：不指定 / 左腰 / 右腰 / 背上。
    ///
    /// ⚠️ 状态存在矩阵的 `HolsterMode`（唯一真源），本类只做镜像；
    ///    **真正落到武器上是在生成时**，并且会跟着那把武器写进存档（`UsageStore` 的 holster map）。
    /// </summary>
    public sealed class HybridForgeModHolsterOptionVM : ViewModel
    {
        private readonly HybridForgeModConfigPanelVM _owner;
        private readonly int _mode;
        private bool _isSelected;

        internal HybridForgeModHolsterOptionVM(HybridForgeModConfigPanelVM owner, int mode, string name)
        {
            _owner = owner;
            _mode = mode;
            Name = name ?? "";
        }

        [DataSourceProperty]
        public string Name { get; private set; }

        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            // ⚠️ 无参 OnPropertyChanged —— 行内 `@IsSelected` 绑定最稳（与其它行 VM 同款）
            set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
        }

        /// <summary>
        /// 【B13 修】**文字勾选符号** —— 不依赖 `IsVisible="@IsSelected"`（行内绑不可靠，
        ///   项目经验：`IsVisible`/`Color` 绑在行模板里经常不刷新；`Text` 绑**总是**刷）。
        /// </summary>
        [DataSourceProperty]
        public string IconText
        {
            get { return _isSelected ? "●" : "○"; }
        }

        internal void SetSelected(bool value)
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged("IsSelected");
                OnPropertyChanged("IconText");
            }
        }

        /// <summary>XML: `Command.Click="ExecuteSelect"`（必须写在本类上：命令在该行的 DataContext 上找）</summary>
        public void ExecuteSelect()
        {
            if (_owner != null)
            {
                _owner.SelectHolster(_mode);
            }
        }
    }
    /// <summary>
    /// 「锻造数量」的一项（**单选**，值 = 一次产出的根数）。
    ///
    /// 只在投掷武器上生效：近战武器一次一把，数量选项对它没有意义
    /// （`HybridForgeModCraftCountPatch` 会按 `ItemType == Thrown` 判断）。
    /// 状态存在矩阵的 `CraftCount`（唯一真源），本类只做镜像。
    /// </summary>
    public sealed class HybridForgeModCraftCountOptionVM : ViewModel
    {
        private readonly HybridForgeModConfigPanelVM _owner;
        private bool _isSelected;

        internal HybridForgeModCraftCountOptionVM(HybridForgeModConfigPanelVM owner, int count)
        {
            _owner = owner;
            Count = count;
            Name = count + " 根";
        }

        /// <summary>这一项代表的根数</summary>
        internal int Count { get; private set; }

        [DataSourceProperty]
        public string Name { get; private set; }

        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
        }

        internal void SetSelected(bool value)
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged("IsSelected");
            }
        }

        /// <summary>XML: `Command.Click="ExecuteSelect"`（命令在本行 DataContext 上找）</summary>
        public void ExecuteSelect()
        {
            if (_owner != null)
            {
                _owner.SelectCraftCount(Count);
            }
        }
    }

    /// <summary>
    /// 【B8】面板按钮 → 窄条选择器逻辑的**单向跳板**。
    ///
    /// 【为什么要它】配方（保存 / 套用 / 删除）的既有实现在 `HybridForgeModUsageSelectorMixin` 里 ——
    ///   那是挂在**原生** `WeaponDesignVM` 上的 Mixin，面板 VM 不该反向依赖它（否则两个 UIExtender 部件
    ///   互相抓着，卸载顺序一变就 NRE）。所以用静态委托解耦：Mixin 每次 `OnRefresh` 把当前实例的动作挂进来。
    /// ⚠️ 委托为 null（面板先于选择器创建）时只 `Warn`，不抛 —— 玩家顶多按一下没反应，不会崩。
    /// </summary>
    internal static class HybridForgeModUsageSelectorCallbacks
    {
        internal static Action SaveCurrentAsPreset;
        internal static Action ApplySelectedPreset;
        internal static Action DeleteSelectedPreset;
        /// <summary>【B11 修3】给下拉当前选中的配方改名（弹输入框在 Mixin 里）</summary>
        internal static Action RenameSelectedPreset;

        internal static bool Invoke(Action action, string what)
        {
            if (action == null)
            {
                HybridForgeModDebug.Warn("面板", what + "：选择器回调还没挂上（先在铁匠铺里切到「混锻」让界面刷新一次）");
                return false;
            }
            try
            {
                action();
                return true;
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn("面板", what + "失败：" + e.Message);
                return false;
            }
        }
    }
}
