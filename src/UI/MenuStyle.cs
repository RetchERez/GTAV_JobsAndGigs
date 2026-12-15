// Jobs & Gigs: one native GTA Interaction Menu look for every LemonUI menu.
using System;
using System.Drawing;
using GTA;
using LemonUI.Elements;
using LemonUI.Menus;
using LemonUI.Scaleform;
using JobsAndGigs.Core;

namespace JobsAndGigs.UI
{
    public static class MenuStyle
    {
        public const float BannerHeight = 107f;
        public const float DefaultWidth = 500f;
        public const int DefaultMaxItems = 12;

        public static void Banner(NativeMenu m, float width)
        {
            m.Banner = new ScaledTexture(PointF.Empty, new SizeF(width, BannerHeight), "commonmenu", "interaction_bgd");
            m.BannerText.Font = GTA.UI.Font.ChaletLondon;
            m.Alignment = GTA.UI.Alignment.Left;
            m.SafeZoneAware = true;
            FitTitle(m);
            m.RotateCamera = false;
            m.MouseBehavior = MenuMouseBehavior.Disabled;
        }

        public static void FitTitle(NativeMenu m)
        {
            try
            {
                m.BannerText.Scale = 0.85f;
                float room = m.Width * 0.88f;
                float w = m.BannerText.Width;
                if (w > room && w > 0f) m.BannerText.Scale = Math.Max(0.45f, 0.85f * room / w);
            }
            catch { m.BannerText.Scale = 0.75f; }
        }

        public static void Apply(NativeMenu m, bool hasLists)
        {
            m.Width = DefaultWidth;
            m.MaxItems = DefaultMaxItems;
            Banner(m, m.Width);
            m.Buttons.Clear();
            m.Buttons.Add(new InstructionalButton(Lang.T("ui.menu.select"), Control.FrontendAccept));
            m.Buttons.Add(new InstructionalButton(Lang.T("ui.menu.back"), Control.FrontendCancel));
            if (hasLists) m.Buttons.Add(new InstructionalButton(Lang.T("ui.menu.change"), Control.FrontendRight));
        }
    }
}
