using System.Text;
using System.Xml;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;

namespace HybridForgeMod
{
    /// <summary>
    /// 【v1.2.0】「远程混锻 · 配置」浮层 —— 只选「弓 / 弩」+「弹药数 30~50」。
    ///
    /// 绑定基点照抄近战面板（历史教训，别再改回去）：
    ///   外层（挂 WeaponDesignVM）必须显式 DataSource="{WeaponDesign}"，内层 DataSource="{RangedPanel}"；
    ///   否则 {@IsRangedHybridSelected} / {@IsOpen} 绑不上。
    /// 挂点与近战面板同为 CraftingScreenWidget/Children（全屏根，居中才是屏幕正中）。
    /// </summary>
    [PrefabExtension("Crafting", "descendant::CraftingScreenWidget/Children")]
    internal sealed class HybridForgeModRangedPanelPrefab : PrefabExtensionInsertPatch
    {
        private const int PanelWidth = 720;
        private const int PanelHeight = 440;
        private const int PadX = 24;

        private const string ColorGold = "#C9A227FF";
        private const string ColorGoldDim = "#8C6D2FFF";
        private const string ColorPaper = "#EAD9B5FF";
        private const string ColorCard = "#2A1A0FFF";
        private const string ColorButtonText = "#EAD9B5FF";

        private const string BrushTitle = "Hybrid.Ink.Title";
        private const string BrushBody = "Hybrid.Ink.Body";
        private const string BrushSmall = "Hybrid.Ink.Small";
        private const string BrushPaperCard = "Hybrid.Paper.Card";
        private const string BrushButtonText = "Hybrid.Button.Text";

        public override InsertType Type
        {
            get { return InsertType.Child; }
        }

        public override int Index
        {
            get { return 98; }
        }

        [PrefabExtensionXmlDocument]
        public XmlDocument Content
        {
            get
            {
                XmlDocument document = new XmlDocument();
                document.LoadXml(BuildXml());
                HybridForgeModDebug.Always("远程面板", "远程混锻配置面板已注入（v1.2.0）");
                return document;
            }
        }

        private static string BuildXml()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" DataSource=\"{WeaponDesign}\" DoNotAcceptEvents=\"true\" IsVisible=\"@IsRangedHybridSelected\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" DataSource=\"{RangedPanel}\" IsVisible=\"@IsOpen\" DoNotAcceptEvents=\"true\"><Children>");

            // 遮罩：点一下关闭
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" AlphaFactor=\"0.82\" Color=\"#000000FF\"");
            sb.Append(" Command.Click=\"ExecuteClosePanel\" DoNotPassEventsToChildren=\"false\" />");

            // 卡片
            sb.Append("<Widget WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"").Append(PanelWidth).Append('"');
            sb.Append(" SuggestedHeight=\"").Append(PanelHeight).Append('"');
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" DoNotAcceptEvents=\"true\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"#2B1B0FFF\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"10\" MarginRight=\"10\" MarginTop=\"8\" MarginBottom=\"8\" Sprite=\"BlankWhiteSquare_9\" Color=\"#1F130AFF\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" MarginLeft=\"16\" MarginRight=\"16\" MarginTop=\"16\" MarginBottom=\"16\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorPaper).Append("\" />");

            sb.Append(BuildTitleBar());
            sb.Append(BuildSections());
            sb.Append(BuildSummaryCard());
            sb.Append(BuildFooter());

            sb.Append("</Children></Widget>");
            sb.Append("</Children></Widget>");
            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

        private static string BuildTitleBar()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"60\"");
            sb.Append(" MarginTop=\"14\" MarginLeft=\"").Append(PadX).Append("\" MarginRight=\"").Append(PadX).Append("\"");
            sb.Append(" VerticalAlignment=\"Top\" DoNotAcceptEvents=\"true\"><Children>");
            sb.Append("<TextWidget Text=\"远程混锻 · 配置\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Top\" MarginTop=\"2\"");
            sb.Append(" Brush=\"").Append(BrushTitle).Append("\" />");
            sb.Append("<TextWidget Text=\"只选弹药类型与弹药数 · 四部位照常锻造\"");
            sb.Append(" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"18\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Bottom\"");
            sb.Append(" Brush=\"").Append(BrushSmall).Append("\" />");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\"");
            sb.Append(" VerticalAlignment=\"Bottom\" MarginLeft=\"14\" MarginRight=\"14\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.55\" />");
            sb.Append("<ButtonWidget Id=\"HybridRangedConfigCloseButton\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"56\" SuggestedHeight=\"24\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\"");
            sb.Append(" MarginRight=\"2\" MarginTop=\"4\" Brush=\"Hybrid.Button\" UpdateChildrenStates=\"true\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\" Command.Click=\"ExecuteClosePanel\"><Children>");
            sb.Append("<TextWidget Text=\"关闭\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"").Append(BrushButtonText).Append("\" />");
            sb.Append("</Children></ButtonWidget>");
            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

        private static string BuildSections()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"170\"");
            sb.Append(" MarginLeft=\"").Append(PadX + 4).Append("\" MarginRight=\"").Append(PadX + 4).Append("\"");
            sb.Append(" MarginTop=\"84\" VerticalAlignment=\"Top\" DoNotAcceptEvents=\"true\"><Children>");

            // ---- 弹药类型 ----
            sb.Append("<TextWidget Text=\"弹药类型\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"20\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginTop=\"0\"");
            sb.Append(" Brush=\"").Append(BrushBody).Append("\" />");
            sb.Append("<ListPanel DataSource=\"{KindOptions}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" MarginTop=\"28\" StackLayout.LayoutMethod=\"HorizontalLeftToRight\">");
            sb.Append("<ItemTemplate>");
            sb.Append("<ButtonWidget Id=\"RangedKindCheck\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"220\" SuggestedHeight=\"30\" MarginRight=\"10\"");
            sb.Append(" Brush=\"Hybrid.Button.Cell\" UpdateChildrenStates=\"true\" IsSelected=\"@IsSelected\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\" Command.Click=\"ExecuteSelect\"><Children>");
            sb.Append("<TextWidget Text=\"@Name\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("</Children></ButtonWidget>");
            sb.Append("</ItemTemplate></ListPanel>");

            // ---- 弹药数 ----
            sb.Append("<TextWidget Text=\"弹药数（一摞几支）\" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"20\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginTop=\"76\"");
            sb.Append(" Brush=\"").Append(BrushBody).Append("\" />");
            sb.Append("<ListPanel DataSource=\"{AmmoOptions}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"CoverChildren\"");
            sb.Append(" MarginTop=\"104\" StackLayout.LayoutMethod=\"HorizontalLeftToRight\">");
            sb.Append("<ItemTemplate>");
            sb.Append("<ButtonWidget Id=\"RangedAmmoCheck\" WidthSizePolicy=\"Fixed\" HeightSizePolicy=\"Fixed\"");
            sb.Append(" SuggestedWidth=\"118\" SuggestedHeight=\"30\" MarginRight=\"10\"");
            sb.Append(" Brush=\"Hybrid.Button.Cell\" UpdateChildrenStates=\"true\" IsSelected=\"@IsSelected\"");
            sb.Append(" DoNotPassEventsToChildren=\"true\" Command.Click=\"ExecuteSelect\"><Children>");
            sb.Append("<TextWidget Text=\"@Name\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("</Children></ButtonWidget>");
            sb.Append("</ItemTemplate></ListPanel>");

            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

        private static string BuildSummaryCard()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"64\"");
            sb.Append(" MarginLeft=\"").Append(PadX + 4).Append("\" MarginRight=\"").Append(PadX + 4).Append("\"");
            sb.Append(" MarginTop=\"264\" VerticalAlignment=\"Top\" DoNotAcceptEvents=\"true\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"StretchToParent\" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorCard).Append("\" />");
            sb.Append("<TextWidget Text=\"{SummaryText}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"26\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"14\" MarginRight=\"14\" MarginTop=\"8\"");
            sb.Append(" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("<TextWidget Text=\"{PreviewText}\" WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"24\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\" MarginLeft=\"14\" MarginRight=\"14\" MarginTop=\"34\"");
            sb.Append(" Brush=\"").Append(BrushPaperCard).Append("\" />");
            sb.Append("</Children></Widget>");
            return sb.ToString();
        }

        private static string BuildFooter()
        {
            var sb = new StringBuilder();
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"30\"");
            sb.Append(" MarginLeft=\"").Append(PadX + 4).Append("\" MarginRight=\"").Append(PadX + 4).Append("\"");
            sb.Append(" MarginBottom=\"18\" VerticalAlignment=\"Bottom\" DoNotAcceptEvents=\"true\"><Children>");
            sb.Append("<Widget WidthSizePolicy=\"StretchToParent\" HeightSizePolicy=\"Fixed\" SuggestedHeight=\"1\" VerticalAlignment=\"Top\"");
            sb.Append(" Sprite=\"BlankWhiteSquare_9\" Color=\"").Append(ColorGoldDim).Append("\" AlphaFactor=\"0.55\" />");
            sb.Append("<TextWidget Text=\"选「弓」造箭矢（弓可装填）；选「弩」造弩矢（弩可装填）\"");
            sb.Append(" WidthSizePolicy=\"CoverChildren\" HeightSizePolicy=\"StretchToParent\"");
            sb.Append(" HorizontalAlignment=\"Left\" VerticalAlignment=\"Center\" MarginLeft=\"8\"");
            sb.Append(" Brush=\"").Append(BrushSmall).Append("\" />");
            sb.Append("</Children></Widget>");
            return sb.ToString();
        }
    }
}
