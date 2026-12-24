using System;
using TaleWorlds.Library;

namespace HybridForgeMod
{
    /// <summary>
    /// 下拉框里的一个选项（照 SmithMod 的 CraftingHeroSortItemVM 同款结构）。
    /// ⚠️ `CanBeSelected` **必须有**：XML 的 item 模板里写了 `IsEnabled="@CanBeSelected"`，
    ///    缺这个属性 ⇒ 绑定解析不到 ⇒ 选项点不动（1:1 对齐范本，别省）。
    /// </summary>
    public class HybridForgeModSelectorItemVM : ViewModel
    {
        private string _stringItem;
        private bool _canBeSelected;

        [DataSourceProperty]
        public string StringItem
        {
            get { return _stringItem; }
            set
            {
                if (_stringItem != value)
                {
                    _stringItem = value;
                    OnPropertyChanged(nameof(StringItem));
                }
            }
        }

        [DataSourceProperty]
        public bool CanBeSelected
        {
            get { return _canBeSelected; }
            set
            {
                if (_canBeSelected != value)
                {
                    _canBeSelected = value;
                    OnPropertyChanged(nameof(CanBeSelected));
                }
            }
        }

        public HybridForgeModSelectorItemVM(string text)
        {
            _stringItem = text;
            _canBeSelected = true;
        }
    }

    /// <summary>
    /// 一个铁匠铺用的下拉选择器 VM（照 SmithMod 的 CraftingHeroSortDropdownVM 同款结构）。
    ///
    /// ⚠️ 绑定点：XML 里写 `DataSource="{UsageClassDropdown}"` 这类语法时，
    ///    解析是**沿控件树向上找最近的 DataSource** —— 所以插进去的那个控件，
    ///    它的宿主必须是 `WeaponDesignVM`（见 Prefab 文件里选的插入锚点）。
    /// </summary>
    public class HybridForgeModDropdownVM : ViewModel
    {
        private MBBindingList<HybridForgeModSelectorItemVM> _itemList;
        private int _selectedIndex;
        private bool _isHybridSelected;

        /// <summary>
        /// 当前武器类型是不是「混锻」。
        /// ⚠️ **这个属性必须放在下拉自己的 VM 上**：改成"直接挂在 `RightPanel/Children` 下"之后，
        ///    下拉的 `IsVisible="@IsHybridSelected"` 的绑定基点就是它自己的 `DataSource`（本 VM），
        ///    不再有外层容器替它提供 `WeaponDesignVM`。由 Mixin 在刷新时同步进来。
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
                }
            }
        }

        /// <summary>选中项变更回调，参数是新的索引</summary>
        public Action<int> OnSelected;

        /// <summary>初始化期间置 true ⇒ 抑制回调（避免构造时反复应用选择）</summary>
        public bool SuppressCallback;

        [DataSourceProperty]
        public MBBindingList<HybridForgeModSelectorItemVM> ItemList
        {
            get { return _itemList; }
            set
            {
                if (_itemList != value)
                {
                    _itemList = value;
                    OnPropertyChanged(nameof(ItemList));
                }
            }
        }

        [DataSourceProperty]
        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (_selectedIndex != value)
                {
                    _selectedIndex = value;
                    OnPropertyChanged(nameof(SelectedIndex));
                    OnPropertyChanged(nameof(SelectedText));
                    if (!SuppressCallback && OnSelected != null)
                    {
                        OnSelected(value);
                    }
                }
            }
        }

        /// <summary>【B19】当前选中项的文字（自绘下拉用）。</summary>
        [DataSourceProperty]
        public string SelectedText
        {
            get
            {
                if (_itemList == null || _itemList.Count == 0 || _selectedIndex < 0 || _selectedIndex >= _itemList.Count)
                {
                    return "";
                }
                return _itemList[_selectedIndex].StringItem;
            }
        }

        /// <summary>【B19】自绘下拉：上一个配方。</summary>
        public void ExecutePrev()
        {
            if (_itemList == null || _itemList.Count == 0)
            {
                return;
            }
            int n = _itemList.Count;
            SelectedIndex = (_selectedIndex - 1 + n) % n;
        }

        /// <summary>【B19】自绘下拉：下一个配方。</summary>
        public void ExecuteNext()
        {
            if (_itemList == null || _itemList.Count == 0)
            {
                return;
            }
            SelectedIndex = (_selectedIndex + 1) % _itemList.Count;
        }

        public HybridForgeModDropdownVM()
        {
            _itemList = new MBBindingList<HybridForgeModSelectorItemVM>();
            _selectedIndex = 0;
        }

        /// <summary>重建选项列表（种类列表是运行期读出来的，所以每次刷新都重建）</summary>
        public void SetItems(string[] texts, int defaultIndex)
        {
            SuppressCallback = true;
            try
            {
                MBBindingList<HybridForgeModSelectorItemVM> list =
                    new MBBindingList<HybridForgeModSelectorItemVM>();
                if (texts != null)
                {
                    for (int i = 0; i < texts.Length; i++)
                    {
                        list.Add(new HybridForgeModSelectorItemVM(texts[i]));
                    }
                }
                ItemList = list;

                if (defaultIndex < 0 || (texts != null && defaultIndex >= texts.Length))
                {
                    defaultIndex = 0;
                }
                _selectedIndex = defaultIndex;
                OnPropertyChanged(nameof(SelectedIndex));
            }
            finally
            {
                SuppressCallback = false;
            }
        }
    }
}
