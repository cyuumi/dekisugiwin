using System;
using System.Drawing;

namespace dekisugiwin.Common
{
    public static class Theme
    {
        public static readonly Color ColorBg = ColorTranslator.FromHtml("#ECEAE4");
        public static readonly Color ColorPanelBg = ColorTranslator.FromHtml("#FAF8F5");
        public static readonly Color ColorPanelBorder = ColorTranslator.FromHtml("#D8D4C8");
        public static readonly Color ColorPanelDisabled = ColorTranslator.FromHtml("#E2DFD6");
        public static readonly Color ColorText = ColorTranslator.FromHtml("#2D3339");
        public static readonly Color ColorTextDisabled = ColorTranslator.FromHtml("#888E94");
        public static readonly Color ColorBorder = ColorTranslator.FromHtml("#D8D4C8");
        public static readonly Color ColorPrimary = ColorTranslator.FromHtml("#465463");
        public static readonly Color ColorPrimaryHover = ColorTranslator.FromHtml("#3A4755");
        public static readonly Color ColorOutlineHover = ColorTranslator.FromHtml("#E3E0D6");
        public static readonly Color ColorStop = ColorTranslator.FromHtml("#923D4D");
        public static readonly Color ColorStopHover = ColorTranslator.FromHtml("#7D3241");
        public static readonly Color ColorStart = ColorTranslator.FromHtml("#527B5C");
        public static readonly Color ColorStartHover = ColorTranslator.FromHtml("#44694D");
        public static readonly Color ColorRestart = ColorTranslator.FromHtml("#B87B3B");
        public static readonly Color ColorRestartHover = ColorTranslator.FromHtml("#9F682F");
        public static readonly Color ColorToggleOn = ColorTranslator.FromHtml("#923D4D");
        public static readonly Color ColorToggleOff = ColorTranslator.FromHtml("#D2CEC2");
        public static readonly Color ColorSwitchBg = ColorTranslator.FromHtml("#EAE8E2");
        public static readonly Color ColorSwitchBorder = ColorTranslator.FromHtml("#DAD7CE");
        public static readonly Color ColorSwitchTop = ColorTranslator.FromHtml("#8B3647");
        public static readonly Color ColorSwitchBottom = ColorTranslator.FromHtml("#9B4052");
        public static readonly Color ColorSwitchInactiveText = ColorTranslator.FromHtml("#52585E");
        public static readonly Color ColorSwitchInactiveSub = ColorTranslator.FromHtml("#737980");
        public static readonly Color ColorInputBg = ColorTranslator.FromHtml("#FFFFFF");
        public static readonly Color ColorInputBorder = ColorTranslator.FromHtml("#D4CFBF");
        public static readonly Color ColorInputFocusBorder = ColorTranslator.FromHtml("#923D4D");

        public static readonly Font FontMain = new Font("Segoe UI", 9F, FontStyle.Regular);
        public static readonly Font FontBold = new Font("Segoe UI", 9F, FontStyle.Bold);
        public static readonly Font FontHeader = new Font("Segoe UI", 11F, FontStyle.Bold);
        public static readonly Font FontSmall = new Font("Segoe UI", 8F, FontStyle.Regular);
    }
}
