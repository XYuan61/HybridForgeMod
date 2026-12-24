using System.Text;
using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace HybridForgeMod
{
    /// <summary>
    /// 把「种类 / 用法」两个下拉框插进铁匠铺的**「种类选择按钮」左右两侧**。
    ///
    /// ⚠️⚠️ 这里是**试错之后回退到的位置**（2026-10-06），别再往 `RightPanel` 挪：
    ///   · 在 `RightPanel` 里无论怎么挂（有/无外层容器、`PositionXOffset` / `Margin` /
    ///     `DataSource` 直写），那两个下拉都是"看得见、点不到"；而同结构、无外层容器的
    ///     对照探针放在那里**是能点的** ⇒ 到底是 `RightPanel` 里哪一层在吃事件，没能查清。
    ///   · 维护者拍板：**不折腾原生逻辑了，用已经证明可用的那套** —— 也就是本文件现在这套：
    ///     挂 `CraftingCategory`（左侧那块）、用外层容器提供 `DataSource="{WeaponDesign}"` 基点、
    ///     `IsVisible` 也挂在同一个容器上。这套在 2026-10-06 早些时候**是能点的**。
    ///
    /// 位置：`CraftingCategory` → `Widget[@Id='CurrentCraftingDetails']` 的 Children。
    ///   那里面装的就是**「种类选择按钮」**（`FreeModeClassSelectionButton`：显示当前武器类型、
    ///   点开是"选择要锻造什么"的弹窗）+ 订单模式下的同类按钮（`IsVisible="@IsInOrderMode"`）。
    ///   我们插进去的容器用 `StretchToParent` 铺满它，两个下拉分别贴**左端 / 右端**
    ///   ⇒ 视觉上正好落在那两个按钮的**左右两边**。
    ///   ⚠️ `CurrentCraftingDetails` 是 `HeightSizePolicy="Fixed" SuggestedHeight="32"`；
    ///     我们的容器用 `CoverChildren` + `VerticalAlignment="Center"`，不会把它撑变形。
    ///
    /// 控件**照抄**面板里已有的同款：`AnimatedDropdownWidget`
    ///   （SmithMod 的 `CraftingHeroSortDropdownPatch` 已用它插过一个下拉）。
    /// </summary>
    [PrefabExtension("CraftingCategory", "descendant::Widget[@Id='CurrentCraftingDetails']/Children")]
    internal sealed class HybridForgeModUsageSelectorPrefab : PrefabExtensionInsertPatch
    {
        /// <summary>下拉宽度（B3：三个横排，各 140 ⇒ 6 + 140 + 6 + 140 + 6 + 140 ≈ 438，落在面板宽度内）</summary>
        internal const int DropdownWidth = 140;


        /// <summary>插到 `CurrentCraftingDetails` 的 Children 末尾（原本只有种类按钮 / 订单按钮）</summary>
        public override InsertType Type
        {
            get { return InsertType.Child; }
        }

        public override int Index
        {
            get { return 10; }
        }

        [PrefabExtensionXmlDocument]
        public XmlDocument Content
        {
            get
            {
                XmlDocument document = new XmlDocument();
                document.LoadXml(BuildXml());
                HybridForgeModDebug.Always("UsageSelector", "PrefabExtension 已注入：「混锻配置」入口按钮（右对齐）｜旧下拉已于 B10 下线");
                return document;
            }
        }

        private static string BuildXml()
        {
            // ⚠️⚠️ 必须**包一层根元素**：`XmlDocument.LoadXml` 不接受"多个根元素"，
            //    把两个控件直接拼起来会抛 `There are multiple root elements.`
            //    （2026-10-06 实测，崩在 `GauntletCraftingScreen::HandleInitialize`）。
            //
            // ⚠️⚠️ **不要**在这里写 `DataSource="{WeaponDesign}"`（2026-10-06 踩过，一次错出三个症状）：
            //    `{X}` 是**相对上一级 DataSource** 求值的，而本容器已经在 `CraftingCategory` 里面 ——
            //    它的祖先 `ListPanel` 本身就是 `DataSource="{WeaponDesign}"`（= WeaponDesignVM），
            //    再写一遍就变成"在 WeaponDesignVM 上找 WeaponDesign" ⇒ **求值失败** ⇒
            //      ① 两个下拉的 `{UsageClassDropdown}` 拿不到 VM ⇒ **列表空白**；
            //      ② `IsVisible="@IsHybridSelected"` 失效 ⇒ **该隐藏时不隐藏**。
            //    ⇒ 正解是**不写 `DataSource`**，让 `{}` / `@` 沿控件树向上找到那个 ListPanel。
            // ⚠️ `DoNotAcceptEvents="true"`：本容器 `StretchToParent` 铺满整个 `CurrentCraftingDetails`，
            //    不吃事件才**不会挡住中间那个「种类选择按钮」**。
            //    （子元素照常收事件 —— 原生 `RightPanel` 就是 `DoNotAcceptEvents="true"` 而里面的按钮能点。）
            StringBuilder sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" VerticalAlignment=\"Center\" DoNotAcceptEvents=\"true\">");
            sb.Append("<Children>");
            // 近战「混锻配置」入口（只看 @IsHybridSelected）
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" VerticalAlignment=\"Center\" DoNotAcceptEvents=\"true\" IsVisible=\"@IsHybridSelected\"><Children>");
            // ══════════ 【B10 · 2026-10-28 维护者定案】旧下拉**全部下线** ══════════
            //   维护者原话：「可以把之前的下拉框去掉了，保留界面按钮以及这个新界面就好」。
            //   原先这里有三行共 6 个下拉（种类 / 主 / 副 ｜ 特性 / 握法 ｜ 配方），现在全部删掉：
            //     · 主 / 副 → 面板左栏勾选（1~N 条，比"一主一副"更自由）
            //     · 特性 / 握法 → 面板右栏「特性与握法」四个勾选
            //     · 配方 → 面板底栏（下拉 + 保存 / 套用 / 删除）
            //     · 种类 → 【B15】不再需要玩家选：类型由主用法推导（面板只剩「可用用法」）
            //   本 prefab 现在**只剩一个「混锻配置」入口按钮**。
            //   ⚠️ `BuildDropdown` 与 `HybridForgeModDropdownVM` **必须保留**：面板底栏的配方下拉还在用它。

            // 【B8】入口按钮「混锻配置」：挂到面板 VM 上（`DataSource="{ConfigPanel}"`），
            //   否则 `Command.Click` 会在 `WeaponDesignVM`（Mixin）上找不到方法。
            //   位置：**靠宿主右边缘**（`HorizontalAlignment="Right"`）。
            //   ⚠️ 2026-10-28 改：原先写死 `MarginLeft="600"`，而宿主 `CurrentCraftingDetails` 宽度随铁匠铺界面变
            //      ⇒ 窄屏 / 大缩放下按钮会跑出画面。右对齐只依赖 `MarginRight`，宿主换宽度也不会丢。
            //      若实测压到原生居中的「类型选择」按钮，只把 `MarginRight` 从 6 往上加，不动逻辑。
            sb.Append("<ButtonWidget Id=\"HybridConfigOpenButton\" DataSource=\"{ConfigPanel}\"");
            sb.Append(" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"120\" SuggestedHeight=\"28\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" MarginRight=\"6\"");
            sb.Append(" Brush=\"Quest.Sorting.Dropdown.Center.Small\" DoNotPassEventsToChildren=\"true\"");
            sb.Append(" Command.Click=\"ExecuteTogglePanel\">");
            sb.Append("<Children>");
            sb.Append("<TextWidget Text=\"混锻配置\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"SPOptions.Dropdown.Center.Text\" />");
            sb.Append("</Children>");
            sb.Append("</ButtonWidget>");
            sb.Append("</Children></Widget>");

            // 【v1.2.0】入口按钮「远程混锻配置」：只在远程混锻模板下显示；DataSource 指向它自己的简化面板
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" VerticalAlignment=\"Center\" DoNotAcceptEvents=\"true\" IsVisible=\"@IsRangedHybridSelected\"><Children>");
            sb.Append("<ButtonWidget Id=\"HybridRangedConfigOpenButton\" DataSource=\"{RangedPanel}\"");
            sb.Append(" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"130\" SuggestedHeight=\"28\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" MarginRight=\"6\"");
            sb.Append(" Brush=\"Quest.Sorting.Dropdown.Center.Small\" DoNotPassEventsToChildren=\"true\"");
            sb.Append(" Command.Click=\"ExecuteTogglePanel\">");
            sb.Append("<Children>");
            sb.Append("<TextWidget Text=\"远程混锻配置\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"SPOptions.Dropdown.Center.Text\" />");
            sb.Append("</Children>");
            sb.Append("</ButtonWidget>");
            sb.Append("</Children></Widget>");

            sb.Append("</Children>");
            sb.Append("</Widget>");
            return sb.ToString();
        }


        /// <summary>
        /// 单个下拉的 XML（照抄 SmithMod / ProwessMod 的 AnimatedDropdownWidget 结构）。
        /// ⚠️ 两个下拉的**内部控件 Id 必须加前缀区分**，否则同一 prefab 里重复。
        /// ⚠️ 定位只用 **HorizontalAlignment + Margin**，不用 `PositionXOffset`
        ///    （绝对偏移在别人的容器里容易"画在哪"与"命中判定在哪"不一致）。
        /// </summary>
        internal static string BuildDropdown(string widgetId, string dataSource, string prefix, int marginLeft)
        {
            string width = DropdownWidth.ToString();
            string margin = marginLeft.ToString();

            StringBuilder sb = new StringBuilder();
            sb.Append("<AnimatedDropdownWidget");
            sb.Append(" DataSource=\"").Append(dataSource).Append('"');
            sb.Append(" Id=\"").Append(widgetId).Append('"');
            sb.Append(" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" SuggestedWidth=\"").Append(width).Append('"');
            sb.Append(" HorizontalAlignment=\"Left\"");
            sb.Append(" VerticalAlignment=\"Center\"");
            sb.Append(" MarginLeft=\"").Append(margin).Append('"');
            sb.Append(" MarginRight=\"0\"");
            sb.Append(" DropdownContainerWidget=\"").Append(prefix).Append("DropdownClipWidget\\").Append(prefix).Append("DropdownContainerWidget\"");
            sb.Append(" ListPanel=\"").Append(prefix).Append("DropdownClipWidget\\").Append(prefix).Append("DropdownContainerWidget\\ScrollablePanel\\ClipRect\\PrimaryUsageSelectorList\"");
            sb.Append(" Button=\"").Append(prefix).Append("DropdownButtonContainer\\").Append(prefix).Append("DropdownButton\"");
            sb.Append(" CurrentSelectedIndex=\"@SelectedIndex\"");
            sb.Append(" TextWidget=\"").Append(prefix).Append("DropdownButtonContainer\\").Append(prefix).Append("DropdownButton\\SelectedTextWidget\"");
            sb.Append(" DropdownClipWidget=\"").Append(prefix).Append("DropdownClipWidget\"");
            sb.Append(" ScrollbarWidget=\"").Append(prefix).Append("DropdownClipWidget\\").Append(prefix).Append("DropdownContainerWidget\\VerticalScrollbar\">");
            sb.Append("<Children>");

            // 触发按钮
            sb.Append("<Widget Id=\"").Append(prefix).Append("DropdownButtonContainer\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"30\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\">");
            sb.Append("<Children>");
            sb.Append("<ButtonWidget Id=\"").Append(prefix).Append("DropdownButton\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" DoNotPassEventsToChildren=\"true\" Brush=\"Quest.Sorting.Dropdown.Center.Small\">");
            sb.Append("<Children>");
            sb.Append("<ScrollingRichTextWidget Id=\"SelectedTextWidget\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" MarginLeft=\"7\" MarginRight=\"7\" PositionYOffset=\"1\" Brush=\"SPOptions.Dropdown.Center.Text\" IsAutoScrolling=\"false\" ScrollOnHoverWidget=\"..\\..\\").Append(prefix).Append("DropdownButton\"/>");
            sb.Append("</Children>");
            sb.Append("</ButtonWidget>");
            sb.Append("</Children>");
            sb.Append("</Widget>");

            // 下拉面板
            sb.Append("<Widget Id=\"").Append(prefix).Append("DropdownClipWidget\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" ClipContents=\"true\" WidgetToCopyHeightFrom=\"").Append(prefix).Append("DropdownContainerWidget\\ScrollablePanel\">");
            sb.Append("<Children>");
            sb.Append("<BrushWidget Id=\"").Append(prefix).Append("DropdownContainerWidget\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" VerticalAlignment=\"Bottom\" SuggestedWidth=\"").Append(width).Append("\" SuggestedHeight=\"120\" HorizontalAlignment=\"Center\" Brush=\"SPOptions.Dropdown.Extension\">");
            sb.Append("<Children>");
            sb.Append("<ScrollablePanel Id=\"ScrollablePanel\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\" AutoHideScrollBars=\"true\" ClipRect=\"ClipRect\" MarginBottom=\"20\" VerticalAlignment=\"Bottom\" InnerPanel=\"ClipRect\\PrimaryUsageSelectorList\" MaxHeight=\"100\" VerticalScrollbar=\"..\\VerticalScrollbar\">");
            sb.Append("<Children>");
            sb.Append("<Widget Id=\"ClipRect\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\" ClipContents=\"true\" MaxHeight=\"100\">");
            sb.Append("<Children>");
            sb.Append("<ListPanel Id=\"PrimaryUsageSelectorList\" DataSource=\"{ItemList}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\" HorizontalAlignment=\"Center\" StackLayout.LayoutMethod=\"VerticalTopToBottom\">");
            sb.Append("<ItemTemplate>");
            sb.Append("<ButtonWidget Id=\"DropdownItemButton\" DoNotUseCustomScale=\"true\" DoNotPassEventsToChildren=\"true\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"29\" MarginLeft=\"10\" MarginRight=\"10\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Bottom\" ButtonType=\"Radio\" UpdateChildrenStates=\"true\" IsEnabled=\"@CanBeSelected\" Brush=\"Standard.DropdownItem.SoundBrush\">");
            sb.Append("<Children>");
            sb.Append("<ImageWidget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"5\" MarginRight=\"5\" Brush=\"Standard.DropdownItem\" />");
            sb.Append("<ScrollingRichTextWidget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" HorizontalAlignment=\"Center\" MarginLeft=\"7\" MarginRight=\"7\" VerticalAlignment=\"Center\" Brush=\"SPOptions.Dropdown.Item.Text\" Text=\"@StringItem\" IsAutoScrolling=\"false\" ScrollOnHoverWidget=\"..\\..\\DropdownItemButton\" />");
            sb.Append("</Children>");
            sb.Append("</ButtonWidget>");
            sb.Append("</ItemTemplate>");
            sb.Append("</ListPanel>");
            sb.Append("</Children>");
            sb.Append("</Widget>");
            sb.Append("</Children>");
            sb.Append("</ScrollablePanel>");

            sb.Append("<ScrollbarWidget Id=\"VerticalScrollbar\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"StretchToParent\" SuggestedWidth=\"8\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" MarginTop=\"15\" MarginBottom=\"15\" AlignmentAxis=\"Vertical\" Handle=\"VerticalScrollbarHandle\" IsVisible=\"false\" MaxValue=\"100\" MinValue=\"0\">");
            sb.Append("<Children>");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"StretchToParent\" SuggestedWidth=\"4\" HorizontalAlignment=\"Center\" Sprite=\"BlankWhiteSquare_9\" AlphaFactor=\"0.2\" Color=\"#5A4033FF\" />");
            sb.Append("<ImageWidget Id=\"VerticalScrollbarHandle\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"8\" SuggestedHeight=\"10\" HorizontalAlignment=\"Center\" Brush=\"FaceGen.Scrollbar.Handle\" />");
            sb.Append("</Children>");
            sb.Append("</ScrollbarWidget>");

            sb.Append("</Children>");
            sb.Append("</BrushWidget>");
            sb.Append("</Children>");
            sb.Append("</Widget>");

            sb.Append("</Children>");
            sb.Append("</AnimatedDropdownWidget>");
            return sb.ToString();
        }
    }
}
