using System;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace HybridForgeMod
{
    /// <summary>
    /// 「远程混锻 · 配置」面板的 VM（v1.2.0）。
    ///
    /// 维护者定：远程混锻面板要简单 —— 只选「弓 / 弩」+「弹药数 30~50」。
    /// 状态真源 = HybridForgeModRangedState（本类只做镜像，不另存一份选择）。
    /// 模板应用（哪个描述符的可用件清单填满）在 HybridForgeModRangedState.SelectKind 里做完。
    /// </summary>
    public sealed class HybridForgeModRangedPanelVM : ViewModel
    {
        private const string LogTag = "远程面板";

        private bool _isOpen;
        private string _summaryText;
        private string _previewText;

        private readonly MBBindingList<HybridForgeModRangedKindOptionVM> _kindOptions =
            new MBBindingList<HybridForgeModRangedKindOptionVM>();
        private readonly MBBindingList<HybridForgeModRangedAmmoOptionVM> _ammoOptions =
            new MBBindingList<HybridForgeModRangedAmmoOptionVM>();

        public HybridForgeModRangedPanelVM()
        {
            _kindOptions.Add(new HybridForgeModRangedKindOptionVM(this, WeaponClass.Arrow, "弓（箭矢）"));
            _kindOptions.Add(new HybridForgeModRangedKindOptionVM(this, WeaponClass.Bolt, "弩（弩矢）"));
            for (int i = 0; i < HybridForgeModRangedState.AmmoCountChoices.Length; i++)
            {
                _ammoOptions.Add(new HybridForgeModRangedAmmoOptionVM(this, HybridForgeModRangedState.AmmoCountChoices[i]));
            }
            RefreshFromState();
        }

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

        [DataSourceProperty]
        public MBBindingList<HybridForgeModRangedKindOptionVM> KindOptions { get { return _kindOptions; } }

        [DataSourceProperty]
        public MBBindingList<HybridForgeModRangedAmmoOptionVM> AmmoOptions { get { return _ammoOptions; } }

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

        /// <summary>入口按钮：开 / 关面板</summary>
        public void ExecuteTogglePanel()
        {
            IsOpen = !IsOpen;
            if (IsOpen)
            {
                RefreshFromState();
                // 判据：点得到才会出现这一行（同近战面板的做法）
                HybridForgeModDebug.Always(LogTag, "已打开：类型=" + HybridForgeModRangedState.KindDisplayName
                    + "｜弹药数=" + HybridForgeModRangedState.AmmoCount + " 支");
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

        internal void SelectKind(WeaponClass kind)
        {
            try
            {
                HybridForgeModRangedState.SelectKind(kind);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "选择弹药类型失败：" + e.Message);
            }
            RefreshFromState();
        }

        internal void SelectAmmo(int count)
        {
            try
            {
                HybridForgeModRangedState.SetAmmoCount(count);
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "设置弹药数失败：" + e.Message);
            }
            RefreshFromState();
        }

        internal void RefreshFromState()
        {
            try
            {
                for (int i = 0; i < _kindOptions.Count; i++)
                {
                    _kindOptions[i].SetSelected(_kindOptions[i].Kind == HybridForgeModRangedState.Kind);
                }
                for (int i = 0; i < _ammoOptions.Count; i++)
                {
                    _ammoOptions[i].SetSelected(_ammoOptions[i].Count == HybridForgeModRangedState.AmmoCount);
                }
                string kind = HybridForgeModRangedState.KindDisplayName;
                int ammo = HybridForgeModRangedState.AmmoCount;
                SummaryText = "远程混锻 · " + kind + " · 弹药 " + ammo + " 支";
                PreviewText = "四部位照常锻造；成品为一摞 " + ammo + " 支" + (HybridForgeModRangedState.IsArrow ? "箭矢（弓用）" : "弩矢（弩用）");
            }
            catch (Exception e)
            {
                HybridForgeModDebug.Warn(LogTag, "刷新面板状态失败：" + e.Message);
            }
        }
    }

    /// <summary>「弓（箭矢）/ 弩（弩矢）」单选一项</summary>
    public sealed class HybridForgeModRangedKindOptionVM : ViewModel
    {
        private readonly HybridForgeModRangedPanelVM _owner;
        private bool _isSelected;

        internal HybridForgeModRangedKindOptionVM(HybridForgeModRangedPanelVM owner, WeaponClass kind, string name)
        {
            _owner = owner;
            Kind = kind;
            Name = name ?? "";
        }

        internal WeaponClass Kind { get; private set; }

        [DataSourceProperty]
        public string Name { get; private set; }

        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        internal void SetSelected(bool value)
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged("IsSelected");
            }
        }

        /// <summary>XML: Command.Click="ExecuteSelect"</summary>
        public void ExecuteSelect()
        {
            if (_owner != null)
            {
                _owner.SelectKind(Kind);
            }
        }
    }

    /// <summary>弹药数单选一项（30 / 35 / 40 / 45 / 50）</summary>
    public sealed class HybridForgeModRangedAmmoOptionVM : ViewModel
    {
        private readonly HybridForgeModRangedPanelVM _owner;
        private bool _isSelected;

        internal HybridForgeModRangedAmmoOptionVM(HybridForgeModRangedPanelVM owner, int count)
        {
            _owner = owner;
            Count = count;
            Name = count + " 支";
        }

        internal int Count { get; private set; }

        [DataSourceProperty]
        public string Name { get; private set; }

        [DataSourceProperty]
        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        internal void SetSelected(bool value)
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged("IsSelected");
            }
        }

        /// <summary>XML: Command.Click="ExecuteSelect"</summary>
        public void ExecuteSelect()
        {
            if (_owner != null)
            {
                _owner.SelectAmmo(Count);
            }
        }
    }
}
