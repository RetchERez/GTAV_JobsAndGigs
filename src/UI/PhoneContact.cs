// Jobs & Gigs: "Jobs" contact on the phone (iFruitAddon2). Calling it opens the Jobs menu.
// Main only touches this class through PhoneHost, so a missing iFruitAddon2.dll can never break the mod.
using System;
using System.Runtime.CompilerServices;
using GTA;
using iFruitAddon2;
using JobsAndGigs.Core;

namespace JobsAndGigs.UI
{
    public sealed class PhoneContact
    {
        private readonly CustomiFruit _phone = new CustomiFruit();
        private readonly iFruitContact _jobs;
        private const int LibraryDefaultSlot = 40;

        public PhoneContact(Action open)
        {
            var jobs = _jobs = new iFruitContact(Lang.T("ui.phone.jobs"))
            {
                DialTimeout = 1500,
                Active = true,
                Icon = ContactIcon.Blank
            };
            jobs.Answered += contact =>
            {
                _phone.Close(500); // close the phone first so it doesn't capture menu controls
                open();
            };
            TakeOwnSlot(jobs);
            _phone.Contacts.Add(jobs);
        }

        /// <summary>Puts Jobs one slot above every other mod's contact.
        /// iFruitAddon2 hands out slots from a counter that starts at 40 and that its own script resets to StartIndex
        /// when it loads. A mod loaded before it (Fronts & Rivals, alphabetically) already took slot 40, so the next
        /// contact got 40 again: one entry in the phone, and both menus opened. The slot below both can't clash.</summary>
        private static void TakeOwnSlot(iFruitContact contact)
        {
            int given = contact.Index;
            try
            {
                int start = ScriptSettings.Load("scripts\\iFruitAddon2\\config.ini").GetValue("General", "StartIndex", LibraryDefaultSlot);
                int slot = Math.Max(0, Math.Min(start, LibraryDefaultSlot) - 1);
                // Index has a private setter in 3.1.1; if a later version drops it, we keep the slot we were given.
                var index = typeof(iFruitContact).GetProperty("Index");
                var setter = index != null ? index.GetSetMethod(true) : null;
                if (setter != null) setter.Invoke(contact, new object[] { slot });
            }
            catch (Exception ex) { Log.Error("PhoneContact.TakeOwnSlot", ex); }
            Log.Write("Phone contact slot: " + contact.Index + " (iFruitAddon2 gave " + given + ")");
        }

        public void Rename() { _jobs.Name = Lang.T("ui.phone.jobs"); }

        public void Update() { _phone.Update(); }
    }

    /// <summary>Isolates iFruitAddon2 types behind NoInlining methods so a missing DLL is caught cleanly.</summary>
    public static class PhoneHost
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static object TryCreate(Action open)
        {
            return new PhoneContact(open);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Rename(object contact)
        {
            ((PhoneContact)contact).Rename();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Update(object contact)
        {
            ((PhoneContact)contact).Update();
        }
    }
}
