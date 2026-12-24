using System.Text;
using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace HybridForgeMod
{
    /// <summary>
    /// 【B20】「混锻 · 自由配置」面板 —— 2026-11-08 按「区域划分 v3」整体重写（不做增量修补）。
    ///
    /// 分区（面板内绝对坐标，1120×660）：
    ///   A 标题栏   24,16  1072×64   纹章 / 标题 / 副标题 / 关闭
    ///   B 用法选择 24,86   600×400   两列各 280：单手6 长杆1 投掷1 ‖ 双手5 特性3，行高 30
    ///   C 当前配置 648,86  448×400   深棕卡：摘要 + 已选列表（内部滚动）
    ///   B2 打法预览 24,494 600×110   常亮：顺序链 / 握法+开关 / 说明
    ///   D 附加设置 648,494 448×110   深棕卡：其他（1 开关）+ 挂载位置（4 选 1 横排）
    ///   E 底栏     24,610  1072×36   配方（前/名/后 + 保存/套用/删除/改名）+ 金色重置
    ///
    /// 布局纪律（2026-11-08 核对反编译源码后定）：
    ///   普通 Widget 的默认 DefaultLayout 不堆叠子元素 —— 所有子元素拿同一个父矩形，
    ///   只靠 HorizontalAlignment / VerticalAlignment + Margin 定位。
    ///   所以本文件里每个需要垂直排列的块都显式给 MarginTop（绝对 y），不依赖兄弟节点自动下排。
    ///
    /// 绑定基点（2026-10-28 实测修正，别再改回去）：
    ///   外层必须显式 DataSource="{WeaponDesign}"；内层 DataSource="{ConfigPanel}"。
    /// 数据源 / 命令 / VM 属性零改动：五组用法列表、ChosenOptions、Toggles、HolsterOptions、
    ///   PresetDropdown、Execute* 全部沿用。
    /// </summary>
    [PrefabExtension("Crafting", "descendant::CraftingScreenWidget/Children")]
    internal sealed class HybridForgeModConfigPanelPrefab : PrefabExtensionInsertPatch
    {
        private const int PanelWidth = 1120;
        private const int PanelHeight = 820;
        private const int PadX = 24;
        private const int TitleTop = 16;
        private const int TitleHeight = 64;
        private const int BodyTop = 86;
        private const int BodyHeight = 400;
        private const int LowerTop = 494;
        private const int LowerHeight = 270;   // 多出「特性」区（2 列 × 4 行）
        private const int FooterHeight = 36;
        private const int FooterBottom = 16;
        private const int LeftWidth = 600;
        private const int RightWidth = 448;

        private const int OptionColumnWidth = 280;
        private const int GroupTitleHeight = 26;
        private const int RowHeight = 25;   // 用法行高（原 30，维护者要求「勾选距离近一些」后收紧）
        private const int GroupGap = 5;     // 组间距（原 8，同步收缩）

        private const string ColorGold = "#C9A227FF";
        private const string ColorGoldDim = "#8C6D2FFF";
        private const string ColorPaper = "#EAD9B5FF";
        private const string ColorCard = "#2A1A0FFF";
        private const string ColorCardDeep = "#382516FF";
        private const string ColorButton = "#3A2A1AFF";
        private const string ColorInkMarque = "#2E1C12FF";

        private const string BrushTitle = "Hybrid.Ink.Title";
        private const string BrushBody = "Hybrid.Ink.Body";
        private const string BrushSmall = "Hybrid.Ink.Small";
        private const string BrushGold = "Hybrid.Gold.Body";
        private const string BrushPaperCard = "Hybrid.Paper.Card";
        private const string BrushButtonText = "Hybrid.Button.Text";

        public override InsertType Type
        {
            get { return InsertType.Child; }
        }

        public override int Index
        {
            get { return 99; }
        }

        [PrefabExtensionXmlDocument]
        public XmlDocument Content
        {
            get
            {
                XmlDocument document = new XmlDocument();
                document.LoadXml(BuildXml());
                HybridForgeModDebug.Always("面板", "面板已注入（B20 区域重写版）：混锻 · 自由配置");
                return document;
            }
        }

        private static string BuildXml()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" DataSource=\"{WeaponDesign}\" DoNotAcceptEvents=\"true\" IsVisible=\"@IsHybridSelected\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" DataSource=\"{ConfigPanel}\" IsVisible=\"@IsOpen\" DoNotAcceptEvents=\"true\"><Children>");

            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" AlphaFactor=\"0.82\" Color=\"#000000FF\"");
            sb.Append(" Command.Click=\"ExecuteClosePanel\" DoNotPassEventsToChildren=\"false\" />");

            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"").Append(PanelWidth).Append('"');
            sb.Append(" SuggestedHeight=\"").Append(PanelHeight).Append('"');
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" DoNotAcceptEvents=\"true\"><Children>");

            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"#2B1B0FFF\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"10\" MarginRight=\"10\" MarginTop=\"8\" MarginBottom=\"8\" Sprite=\"BlankWhiteSquare_9\" Color=\"#1F130AFF\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"16\" MarginRight=\"16\" MarginTop=\"16\" MarginBottom=\"16\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorPaper).Append("\" />");

            sb.Append(BuildTitleBar());
            sb.Append(BuildUsageColumns());
            sb.Append(BuildChosenCard());
            sb.Append(BuildPreviewBox());
            sb.Append(BuildExtrasCard());
            sb.Append(BuildFooter());

            sb.Append("</Children></Widget>");
            sb.Append("</Children></Widget>");
            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

        private static string BuildTitleBar()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedHeight=\"").Append(TitleHeight).Append('"');
            sb.Append(" MarginTop=\"").Append(TitleTop).Append('"');
            sb.Append(" MarginLeft=\"").Append(PadX).Append('"');
            sb.Append(" MarginRight=\"").Append(PadX).Append('"');
            sb.Append(" VerticalAlignment=\"Top\" DoNotAcceptEvents=\"true\"><Children>");

            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\"");
            sb.Append(" MarginLeft=\"14\" MarginRight=\"14\" VerticalAlignment=\"Bottom\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.55\" />");

            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"26\" SuggestedHeight=\"32\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"20\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGold).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"18\" SuggestedHeight=\"24\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"24\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorInkMarque).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"10\" SuggestedHeight=\"16\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"28\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGold).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"4\" SuggestedHeight=\"8\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"31\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorInkMarque).Append("\" />");

            sb.Append("<TextWidget Text=\"混锻 · 自由配置\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" MarginTop=\"-12\"");
            sb.Append(" Brush=\"").Append(BrushTitle).Append("\" />");
            sb.Append("<TextWidget Text=\"任意搭配 · 顺序即优先级 · 想勾几条勾几条\"");
            sb.Append(" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"18\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Bottom\" MarginBottom=\"4\"");
            sb.Append(" Brush=\"").Append(BrushSmall).Append("\" />");

            sb.Append("<ButtonWidget Id=\"HybridConfigCloseButton\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"56\" SuggestedHeight=\"24\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\"");
            sb.Append(" MarginRight=\"20\" MarginTop=\"20\" Brush=\"Hybrid.Button\" UpdateChildrenStates=\"true\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\" Command.Click=\"ExecuteClosePanel\"><Children>");
            sb.Append("<TextWidget Text=\"关闭\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"").Append(BrushButtonText).Append("\" />");
            sb.Append("</Children></ButtonWidget>");

            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

        private static int CountGroup(string group)
        {
            int n = 0;
            var all = HybridForgeModProfileTable.All;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].Group == group)
                {
                    n++;
                }
            }
            return n;
        }

        private static string BuildUsageColumns()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"").Append(LeftWidth).Append('"');
            sb.Append(" SuggestedHeight=\"").Append(BodyHeight).Append('"');
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\"");
            sb.Append(" MarginLeft=\"").Append(PadX).Append('"');
            sb.Append(" MarginTop=\"").Append(BodyTop).Append('"');
            sb.Append(" DoNotAcceptEvents=\"true\"><Children>");

            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"").Append(OptionColumnWidth).Append('"');
            sb.Append(" SuggestedHeight=\"").Append(BodyHeight).Append('"');
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" DoNotAcceptEvents=\"true\"><Children>");
            int y1 = 0;
            y1 = AppendGroup(sb, "单手", "{OneHandedOptions}", "G1", y1, CountGroup("单手"));
            y1 = AppendGroup(sb, "长杆", "{PolearmOptions}", "G3", y1, CountGroup("长杆"));
            y1 = AppendGroup(sb, "投掷", "{ThrowingOptions}", "G5", y1, CountGroup("投掷"));
            sb.Append("</Children></Widget>");

            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"").Append(OptionColumnWidth).Append('"');
            sb.Append(" SuggestedHeight=\"").Append(BodyHeight).Append('"');
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" DoNotAcceptEvents=\"true\"><Children>");
            int y2 = 0;
            y2 = AppendGroup(sb, "双手", "{TwoHandedOptions}", "G2", y2, CountGroup("双手"));
            y2 = AppendGroup(sb, "特性", "{TraitOptions}", "G4", y2, CountGroup("特性"));
            sb.Append("</Children></Widget>");

            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

        private static int AppendGroup(StringBuilder sb, string title, string dataSource, string prefix, int topY, int rows)
        {
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedHeight=\"").Append(GroupTitleHeight).Append('"');
            sb.Append(" MarginTop=\"").Append(topY).Append('"');
            sb.Append(" DoNotAcceptEvents=\"true\"><Children>");
            sb.Append("<TextWidget Text=\"").Append(title).Append('"');
            sb.Append(" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" Brush=\"").Append(BrushSmall).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\" SuggestedWidth=\"120\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.55\" />");
            sb.Append("</Children></Widget>");

            sb.Append("<ListPanel DataSource=\"").Append(dataSource).Append('"');
            sb.Append(" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" MarginTop=\"").Append(topY + GroupTitleHeight).Append('"');
            sb.Append(" StackLayout.LayoutMethod=\"VerticalTopToBottom\">");
            sb.Append("<ItemTemplate>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedHeight=\"").Append(RowHeight).Append('"');
            sb.Append(" DoNotAcceptEvents=\"true\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"").Append(RowHeight - 4).Append('"');
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGold).Append("\" AlphaFactor=\"0.16\" IsVisible=\"@IsSelected\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"3\" SuggestedHeight=\"").Append(RowHeight - 4).Append('"');
            sb.Append(" HorizontalAlignment=\"Left\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGold).Append("\" IsVisible=\"@IsSelected\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\" VerticalAlignment=\"Bottom\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.32\" />");
            sb.Append("<ButtonWidget Id=\"").Append(prefix).Append("Check\"");
            sb.Append(" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"20\" SuggestedHeight=\"20\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"6\" MarginTop=\"4\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\" Brush=\"BlankWhiteSquare_9\" Color=\"#00000000\"");
            sb.Append(" Command.Click=\"ExecuteToggle\" IsSelected=\"@IsSelected\" IsEnabled=\"@CanSelect\" UpdateChildrenStates=\"true\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"2\" MarginRight=\"2\" MarginTop=\"2\" MarginBottom=\"2\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorPaper).Append("\" />");
            sb.Append("<ImageWidget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"4\" MarginRight=\"4\" MarginTop=\"4\" MarginBottom=\"4\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGold).Append("\" IsVisible=\"@IsSelected\" />");
            sb.Append("</Children></ButtonWidget>");
            sb.Append("<TextWidget Text=\"@Name\" WidthSizePolicy=\"Fixed\" SuggestedWidth=\"").Append(OptionColumnWidth - 82).Append('"');
            sb.Append(" HeightSizePolicy=\"StretchToParent\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\"");
            sb.Append(" MarginLeft=\"32\" Brush=\"").Append(BrushBody).Append("\" IsEnabled=\"@CanSelect\" />");
            sb.Append("<TextWidget Text=\"已选\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" MarginRight=\"6\"");
            sb.Append(" Brush=\"").Append(BrushGold).Append("\" IsVisible=\"@IsSelected\" />");
            sb.Append("</Children></Widget>");
            sb.Append("</ItemTemplate></ListPanel>");

            return topY + GroupTitleHeight + rows * RowHeight + GroupGap;
        }

        private static string BuildChosenCard()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"").Append(RightWidth).Append('"');
            sb.Append(" SuggestedHeight=\"").Append(BodyHeight).Append('"');
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\"");
            sb.Append(" MarginRight=\"").Append(PadX).Append('"');
            sb.Append(" MarginTop=\"").Append(BodyTop).Append('"');
            sb.Append(" DoNotAcceptEvents=\"true\"><Children>");

            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorCard).Append("\" />");
            sb.Append(CardFrame());

            sb.Append("<TextWidget Text=\"当前配置\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"24\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"14\" MarginTop=\"8\"");
            sb.Append(" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("<TextWidget Text=\"@SummaryText\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"24\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" MarginRight=\"14\" MarginTop=\"8\"");
            sb.Append(" Brush=\"").Append(BrushGold).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\"");
            sb.Append(" MarginLeft=\"12\" MarginRight=\"12\" VerticalAlignment=\"Top\" MarginTop=\"34\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.6\" />");

            sb.Append("<ScrollablePanel WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"310\"");
            sb.Append(" MarginLeft=\"12\" MarginRight=\"10\" MarginTop=\"40\"");
            sb.Append(" ClipRect=\"HybridRightClipRect\" AutoHideScrollBars=\"true\"");
            sb.Append(" InnerPanel=\"HybridRightClipRect\\HybridRightInner\" VerticalScrollbar=\"..\\HybridRightScrollbar\"><Children>");
            sb.Append("<Widget Id=\"HybridRightClipRect\" ClipContents=\"true\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginRight=\"8\"><Children>");
            sb.Append("<ListPanel Id=\"HybridRightInner\" DataSource=\"{ChosenOptions}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\" StackLayout.LayoutMethod=\"VerticalTopToBottom\"><ItemTemplate>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"30\" MarginTop=\"2\" DoNotAcceptEvents=\"true\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorCardDeep).Append("\" AlphaFactor=\"0.9\" />");
            sb.Append("<TextWidget Text=\"@OrderText\" WidthSizePolicy=\"Fixed\" SuggestedWidth=\"24\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"8\" Brush=\"").Append(BrushGold).Append("\" />");
            sb.Append("<TextWidget Text=\"@Name\" WidthSizePolicy=\"Fixed\" SuggestedWidth=\"198\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"34\" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append(SmallButton("ChosenUp", "上", "ExecuteMoveUp", true, 84, 34));
            sb.Append(SmallButton("ChosenDown", "下", "ExecuteMoveDown", true, 46, 34));
            sb.Append(SmallButton("ChosenRemove", "删", "ExecuteRemove", true, 8, 34));
            sb.Append("</Children></Widget>");
            sb.Append("</ItemTemplate></ListPanel>");
            sb.Append("</Children></Widget>");
            sb.Append("</Children></ScrollablePanel>");
            sb.Append(BuildScrollbar("HybridRightScrollbar"));

            sb.Append("<TextWidget Text=\"勾选左侧用法加入这里 · 顺序即优先级\"");
            sb.Append(" WidthSizePolicy=\"Fixed\" SuggestedWidth=\"").Append(RightWidth - 28).Append('"');
            sb.Append(" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"20\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Bottom\"");
            sb.Append(" MarginLeft=\"14\" MarginBottom=\"8\" Brush=\"").Append(BrushGold).Append("\" />");

            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

        private static string CardFrame()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\" VerticalAlignment=\"Top\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.85\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\" VerticalAlignment=\"Bottom\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.85\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"StretchToParent\" SuggestedWidth=\"1\" HorizontalAlignment=\"Left\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.85\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"StretchToParent\" SuggestedWidth=\"1\" HorizontalAlignment=\"Right\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.85\" />");
            return sb.ToString();
        }

        private static string SmallButton(string id, string text, string command, bool alignRight, int margin, int width)
        {
            var sb = new StringBuilder();
            sb.Append("<ButtonWidget Id=\"").Append(id).Append('"');
            sb.Append(" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"").Append(width).Append('"');
            sb.Append(" SuggestedHeight=\"22\" VerticalAlignment=\"Center\"");
            if (alignRight)
            {
                sb.Append(" HorizontalAlignment=\"Right\" MarginRight=\"").Append(margin).Append('"');
            }
            else
            {
                sb.Append(" HorizontalAlignment=\"Left\" MarginLeft=\"").Append(margin).Append('"');
            }
            sb.Append(" Brush=\"Hybrid.Button\" UpdateChildrenStates=\"true\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\"");
            sb.Append(" Command.Click=\"").Append(command).Append("\"><Children>");
            sb.Append("<TextWidget Text=\"").Append(text).Append('"');
            sb.Append(" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"").Append(BrushButtonText).Append("\" />");
            sb.Append("</Children></ButtonWidget>");
            return sb.ToString();
        }

        private static string BuildScrollbar(string id)
        {
            var sb = new StringBuilder();
            sb.Append("<ScrollbarWidget Id=\"").Append(id).Append('"');
            sb.Append(" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"6\" SuggestedHeight=\"300\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" MarginRight=\"4\" MarginTop=\"42\"");
            sb.Append(" AlignmentAxis=\"Vertical\" Handle=\"").Append(id).Append("Handle\" MaxValue=\"100\" MinValue=\"0\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"StretchToParent\" SuggestedWidth=\"3\"");
            sb.Append(" HorizontalAlignment=\"Center\" Sprite=\"BlankWhiteSquare_9\" AlphaFactor=\"0.2\" Color=\"#5A4033FF\" />");
            sb.Append("<ImageWidget Id=\"").Append(id).Append("Handle\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"6\" SuggestedHeight=\"10\" HorizontalAlignment=\"Center\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGold).Append("\" />");
            sb.Append("</Children></ScrollbarWidget>");
            return sb.ToString();
        }

        private static string BuildPreviewBox()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"").Append(LeftWidth).Append('"');
            sb.Append(" SuggestedHeight=\"").Append(LowerHeight).Append('"');
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\"");
            sb.Append(" MarginLeft=\"").Append(PadX).Append('"');
            sb.Append(" MarginTop=\"").Append(LowerTop).Append('"');
            sb.Append(" DoNotAcceptEvents=\"true\"><Children>");

            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorPaper).Append("\" />");
            sb.Append(CardFrame());

            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"3\" SuggestedHeight=\"").Append(LowerHeight - 24).Append('"');
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"10\" MarginTop=\"12\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGold).Append("\" AlphaFactor=\"0.75\" />");

            sb.Append("<TextWidget Text=\"@PreviewText\" WidthSizePolicy=\"Fixed\" SuggestedWidth=\"").Append(LeftWidth - 40).Append('"');
            sb.Append(" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"24\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\"");
            sb.Append(" MarginLeft=\"22\" MarginTop=\"10\" Brush=\"").Append(BrushBody).Append("\" />");
            sb.Append("<TextWidget Text=\"@PreviewFlagsText\" WidthSizePolicy=\"Fixed\" SuggestedWidth=\"").Append(LeftWidth - 40).Append('"');
            sb.Append(" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"72\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\"");
            sb.Append(" MarginLeft=\"22\" MarginTop=\"38\" Brush=\"").Append(BrushSmall).Append("\" />");
            sb.Append("<TextWidget Text=\"常亮显示：顺序链 · 握法/开关 · 特性 · 挂载/数量\"");
            sb.Append(" WidthSizePolicy=\"Fixed\" SuggestedWidth=\"").Append(LeftWidth - 40).Append('"');
            sb.Append(" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"18\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Bottom\"");
            sb.Append(" MarginLeft=\"22\" MarginBottom=\"6\" Brush=\"").Append(BrushSmall).Append("\" />");

            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

        private static string BuildExtrasCard()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"").Append(RightWidth).Append('"');
            sb.Append(" SuggestedHeight=\"").Append(LowerHeight).Append('"');
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\"");
            sb.Append(" MarginRight=\"").Append(PadX).Append('"');
            sb.Append(" MarginTop=\"").Append(LowerTop).Append('"');
            sb.Append(" DoNotAcceptEvents=\"true\"><Children>");

            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorCard).Append("\" />");
            sb.Append(CardFrame());

            sb.Append("<TextWidget Text=\"其他\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"18\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"12\" MarginTop=\"4\"");
            sb.Append(" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"140\" SuggestedHeight=\"1\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" MarginRight=\"12\" MarginTop=\"12\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.6\" />");

            sb.Append("<ListPanel DataSource=\"{Toggles}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" MarginLeft=\"12\" MarginRight=\"12\" MarginTop=\"24\" StackLayout.LayoutMethod=\"VerticalTopToBottom\">");
            sb.Append("<ItemTemplate>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"26\" DoNotAcceptEvents=\"true\"><Children>");
            sb.Append("<ButtonWidget Id=\"ToggleCheck\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"20\" SuggestedHeight=\"20\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"2\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\" Brush=\"BlankWhiteSquare_9\" Color=\"#00000000\"");
            sb.Append(" Command.Click=\"ExecuteToggle\" IsSelected=\"@IsChecked\" UpdateChildrenStates=\"true\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"2\" MarginRight=\"2\" MarginTop=\"2\" MarginBottom=\"2\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorCard).Append("\" />");
            sb.Append("<ImageWidget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"4\" MarginRight=\"4\" MarginTop=\"4\" MarginBottom=\"4\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGold).Append("\" IsVisible=\"@IsChecked\" />");
            sb.Append("</Children></ButtonWidget>");
            sb.Append("<TextWidget Text=\"@Name\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"30\" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("</Children></Widget>");
            sb.Append("</ItemTemplate></ListPanel>");

            sb.Append("<TextWidget Text=\"挂载位置\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"18\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"12\" MarginTop=\"56\"");
            sb.Append(" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"140\" SuggestedHeight=\"1\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" MarginRight=\"12\" MarginTop=\"64\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.6\" />");

            int cell = (RightWidth - 24 - 3 * 8) / 4;
            sb.Append("<ListPanel DataSource=\"{HolsterOptions}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" MarginLeft=\"12\" MarginRight=\"12\" MarginTop=\"76\" StackLayout.LayoutMethod=\"HorizontalLeftToRight\">");
            sb.Append("<ItemTemplate>");
            sb.Append("<ButtonWidget Id=\"HolsterCheck\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"").Append(cell).Append('"');
            sb.Append(" SuggestedHeight=\"24\" MarginRight=\"8\" Brush=\"Hybrid.Button.Cell\" UpdateChildrenStates=\"true\"");
            sb.Append(" IsSelected=\"@IsSelected\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\" Command.Click=\"ExecuteSelect\"><Children>");
            sb.Append("<TextWidget Text=\"@Name\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("</Children></ButtonWidget>");
            sb.Append("</ItemTemplate></ListPanel>");

            // ---- 锻造数量（投掷武器一次造几根；近战武器不生效）----
            sb.Append("<TextWidget Text=\"锻造数量\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"18\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"12\" MarginTop=\"108\"");
            sb.Append(" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"140\" SuggestedHeight=\"1\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" MarginRight=\"12\" MarginTop=\"116\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.6\" />");

            int countCell = (RightWidth - 24 - 5 * 6) / 6;
            sb.Append("<ListPanel DataSource=\"{CraftCountOptions}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" MarginLeft=\"12\" MarginRight=\"12\" MarginTop=\"128\" StackLayout.LayoutMethod=\"HorizontalLeftToRight\">");
            sb.Append("<ItemTemplate>");
            sb.Append("<ButtonWidget Id=\"CraftCountCheck\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"").Append(countCell).Append('"');
            sb.Append(" SuggestedHeight=\"24\" MarginRight=\"6\" Brush=\"Hybrid.Button.Cell\" UpdateChildrenStates=\"true\"");
            sb.Append(" IsSelected=\"@IsSelected\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\" Command.Click=\"ExecuteSelect\"><Children>");
            sb.Append("<TextWidget Text=\"@Name\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("</Children></ButtonWidget>");
            sb.Append("</ItemTemplate></ListPanel>");

            // ---- 特性（7 个：破盾 / 击倒 / 击落马 / 钩 / 破防 / 民用 / 隐蔽；可任意组合，只能加不能减）----
            sb.Append("<TextWidget Text=\"特性\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"18\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"12\" MarginTop=\"160\"");
            sb.Append(" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"140\" SuggestedHeight=\"1\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\" MarginRight=\"12\" MarginTop=\"168\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.6\" />");

            int featCol = (RightWidth - 24 - 8) / 2;
            AppendFeatureColumn(sb, "FeatureTogglesLeft", 12, featCol);
            AppendFeatureColumn(sb, "FeatureTogglesRight", 12 + featCol + 8, featCol);

            sb.Append("</Children></Widget>");
            return sb.ToString();
        }


        /// <summary>
        /// 特性区的一列（toggle 行）。左列 4 个、右列 3 个，并排铺在「其他」卡片底部。
        /// 之所以拆两列而不是一个纵向列表：卡片高度只有 270，7 行会顶出去（之前就是这样漏到面板外的）。
        /// </summary>
        private static void AppendFeatureColumn(StringBuilder sb, string dataSource, int marginLeft, int width)
        {
            sb.Append("<ListPanel DataSource=\"{").Append(dataSource).Append("}\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" SuggestedWidth=\"").Append(width).Append('"');
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\"");
            sb.Append(" MarginLeft=\"").Append(marginLeft).Append('"');
            sb.Append(" MarginTop=\"182\" StackLayout.LayoutMethod=\"VerticalTopToBottom\">");
            sb.Append("<ItemTemplate>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"24\" DoNotAcceptEvents=\"true\"><Children>");
            sb.Append("<ButtonWidget Id=\"FeatureCheck\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"18\" SuggestedHeight=\"18\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"2\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\" Brush=\"BlankWhiteSquare_9\" Color=\"#00000000\"");
            sb.Append(" Command.Click=\"ExecuteToggle\" IsSelected=\"@IsChecked\" UpdateChildrenStates=\"true\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"2\" MarginRight=\"2\" MarginTop=\"2\" MarginBottom=\"2\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorCard).Append("\" />");
            sb.Append("<ImageWidget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"4\" MarginRight=\"4\" MarginTop=\"4\" MarginBottom=\"4\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGold).Append("\" IsVisible=\"@IsChecked\" />");
            sb.Append("</Children></ButtonWidget>");
            sb.Append("<TextWidget Text=\"@Name\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"26\" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("</Children></Widget>");
            sb.Append("</ItemTemplate></ListPanel>");
        }
        private static string BuildFooter()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedHeight=\"").Append(FooterHeight).Append('"');
            sb.Append(" MarginLeft=\"").Append(PadX).Append('"');
            sb.Append(" MarginRight=\"").Append(PadX).Append('"');
            sb.Append(" MarginBottom=\"").Append(FooterBottom).Append('"');
            sb.Append(" VerticalAlignment=\"Bottom\" DoNotAcceptEvents=\"true\"><Children>");

            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\" VerticalAlignment=\"Top\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.55\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\" VerticalAlignment=\"Bottom\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.55\" />");

            sb.Append("<TextWidget Text=\"配方：\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"10\" Brush=\"").Append(BrushBody).Append("\" />");

            // 配方改成**下拉框**（点开列表选，不再用「前 / 后」翻页）。
            // XML 结构照抄本项目已真机跑通的 AnimatedDropdownWidget（窄条那两个下拉同款），
            // 内部控件 Id 统一加 Prefix 区分，避免与其它 prefab 撞名。
            int ddX = 62;
            sb.Append(HybridForgeModUsageSelectorPrefab.BuildDropdown(
                "PresetDropdownWidget", "{PresetDropdown}", "Preset", ddX));

            int bx = ddX + HybridForgeModUsageSelectorPrefab.DropdownWidth + 14;
            sb.Append(SmallButton("PresetSaveButton", "保存配方", "ExecuteSavePreset", false, bx, 88));
            bx += 96;
            sb.Append(SmallButton("PresetApplyButton", "套用配方", "ExecuteApplyPreset", false, bx, 88));
            bx += 96;
            sb.Append(SmallButton("PresetDeleteButton", "删除配方", "ExecuteDeletePreset", false, bx, 88));
            bx += 96;
            sb.Append(SmallButton("PresetRenameButton", "改名", "ExecuteRenamePreset", false, bx, 72));

            sb.Append("<ButtonWidget Id=\"ConfigResetButton\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\" SuggestedWidth=\"82\" SuggestedHeight=\"26\"");
            sb.Append(" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" MarginRight=\"2\"");
            sb.Append(" Brush=\"Hybrid.Button.Gold\" UpdateChildrenStates=\"true\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\"");
            sb.Append(" Command.Click=\"ExecuteResetAll\"><Children>");
            sb.Append("<TextWidget Text=\"重置\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"Hybrid.Button.Ink\" />");
            sb.Append("</Children></ButtonWidget>");

            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

    }
}
