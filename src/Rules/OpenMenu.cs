// Jobs & Gigs: one mod menu at a time. Jobs & Gigs and Fronts & Rivals share one named value in the script domain that says
// whose menu opened last; the other one closes. Neither mod needs the other. Pure, unit-tested.
using System;

namespace JobsAndGigs.Rules
{
    public sealed class OpenMenu
    {
        private const string Key = "GTAV.OpenMenu";
        private readonly string _me;
        private bool _wasOpen;

        public OpenMenu(string me) { _me = me; }

        /// <summary>Call every tick. True when another mod's menu opened after ours, so ours must close.</summary>
        public bool MustClose(bool open)
        {
            if (!open) { Release(); return false; }
            if (!_wasOpen)
            {
                _wasOpen = true;
                AppDomain.CurrentDomain.SetData(Key, _me);
                return false;
            }
            string last = AppDomain.CurrentDomain.GetData(Key) as string;
            return last != null && last != _me;
        }

        public void Release()
        {
            if (!_wasOpen) return;
            _wasOpen = false;
            if (AppDomain.CurrentDomain.GetData(Key) as string == _me) AppDomain.CurrentDomain.SetData(Key, null);
        }
    }
}
