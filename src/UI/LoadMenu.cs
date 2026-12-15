// Jobs & Gigs: Port of Los Santos trucking load menu (design 8.3, UI_AND_MENUS.md section 2).
using System;
using System.Collections.Generic;
using System.Globalization;
using GTA;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;
using JobsAndGigs.Core;
using JobsAndGigs.Rules;
using JobsAndGigs.World;

namespace JobsAndGigs.UI
{
    public sealed class LoadMenu
    {
        private readonly NativeMenu _menu;
        private readonly Action<TruckLoadOffer> _onSelect;

        public NativeMenu Menu { get { return _menu; } }
        public bool Visible { get { return _menu.Visible; } set { _menu.Visible = value; } }

        public LoadMenu(ObjectPool pool, Action<TruckLoadOffer> onSelect)
        {
            _onSelect = onSelect;
            _menu = new NativeMenu(Lang.T("trucking.menu.title"), Lang.T("trucking.menu.subtitle"));
            MenuStyle.Apply(_menu, false);
            pool.Add(_menu);
        }

        public void RefreshLanguage()
        {
            _menu.BannerText.Text = Lang.T("trucking.menu.title");
            _menu.Name = Lang.T("trucking.menu.subtitle");
            MenuStyle.Apply(_menu, false);
        }

        public void OpenWithLoads(List<TruckLoadOffer> loads)
        {
            _menu.Clear();
            if (loads == null || loads.Count == 0)
            {
                var empty = new NativeItem(Lang.T("trucking.menu.empty"), Lang.T("trucking.menu.empty.desc"));
                empty.Enabled = false;
                _menu.Add(empty);
            }
            else
            {
                for (int i = 0; i < loads.Count; i++)
                {
                    TruckLoadOffer offer = loads[i];
                    string title = LoadTitle(offer);
                    string right = Lang.T("menu.stats.miles", "miles", offer.EstMiles.ToString("0.0", CultureInfo.InvariantCulture))
                        + "  $" + offer.EstPay.ToString("N0", CultureInfo.InvariantCulture);
                    string desc = Lang.C("trucking.menu.itemDesc",
                        "dest", Places.Label(offer.Destination),
                        "trailer", TrailerName(offer.TrailerModel),
                        "weight", WeightLabel(offer.Weight));
                    var item = new NativeItem(title, desc, right);
                    item.Activated += (s, e) =>
                    {
                        _menu.Visible = false;
                        if (_onSelect != null) _onSelect(offer);
                    };
                    _menu.Add(item);
                }
            }
            _menu.Visible = true;
        }

        public static string LoadTitle(TruckLoadOffer offer)
        {
            string kindKey;
            switch (offer.Kind)
            {
                case TruckCargoKind.Fuel: kindKey = "trucking.load.fuel"; break;
                case TruckCargoKind.Container: kindKey = "trucking.load.container"; break;
                case TruckCargoKind.Logs: kindKey = "trucking.load.logs"; break;
                case TruckCargoKind.Flatbed: kindKey = "trucking.load.flatbed"; break;
                default: kindKey = "trucking.load.boxed"; break;
            }
            string destLabel = Places.Name(offer.Destination);
            if (!string.IsNullOrEmpty(destLabel) && destLabel.Length > 20)
                destLabel = Places.Area(offer.Destination);
            string title = Lang.T(kindKey, "dest", destLabel);
            if (title.Length > 34) title = title.Substring(0, 31).TrimEnd() + "...";
            return title;
        }

        /// <summary>The game's own, translated name for the trailer.</summary>
        private static string TrailerName(string model)
        {
            string label = Function.Call<string>(Hash.GET_DISPLAY_NAME_FROM_VEHICLE_MODEL, Game.GenerateHash(model));
            string name = string.IsNullOrEmpty(label) ? "" : Game.GetLocalizedString(label);
            return string.IsNullOrEmpty(name) || name == "NULL" ? Lang.T("trucking.blip.trailer") : name;
        }

        private static string WeightLabel(CargoWeight w)
        {
            switch (w)
            {
                case CargoWeight.Heavy: return Lang.T("trucking.weight.heavy");
                case CargoWeight.Light: return Lang.T("trucking.weight.light");
                default: return Lang.T("trucking.weight.medium");
            }
        }
    }
}
