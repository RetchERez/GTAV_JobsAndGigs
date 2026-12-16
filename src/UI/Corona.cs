// Jobs & Gigs: Rockstar's ground corona, the low see-through cylinder marking where to stop or stand.
// Yellow (HUD_COLOUR_YELLOW) for a destination, blue (HUD_COLOUR_BLUE) for picking someone up. Drawn every frame a job wants it.
using System;
using System.Drawing;
using GTA;
using GTA.Math;
using GTA.Native;

namespace JobsAndGigs.UI
{
    public enum CoronaKind { Destination, Pickup }

    public static class Corona
    {
        public const float DrawRange = 120f;

        /// <summary>Set while JobRunner hides the destination (out of the vehicle, wanted): no coronas then either.</summary>
        public static bool Hidden;
        private const float Height = 1.0f;

        private static readonly Color Yellow = Color.FromArgb(150, 240, 200, 80);  // HUD_COLOUR_YELLOW
        private static readonly Color Blue = Color.FromArgb(150, 93, 182, 229);    // HUD_COLOUR_BLUE

        // The ground under the last few places asked for, so a position given at waist height still sits on the ground.
        // A few slots, so a job drawing two coronas doesn't look the ground up again every frame.
        private const int Slots = 4;
        private static readonly Vector3[] _probeFor = new Vector3[Slots];
        private static readonly float[] _groundZ = new float[Slots];
        private static readonly bool[] _found = new bool[Slots];
        private static readonly int[] _probedAt = new int[Slots];
        private static readonly bool[] _used = new bool[Slots];
        private static int _nextSlot;
        private static readonly OutputArgument _outZ = new OutputArgument();

        /// <summary>Call every tick while the place matters. Draws nothing beyond drawRange (120 m by default, more for a landing
        /// spot seen from the air), in the pause menu, in a cutscene or with the HUD hidden.</summary>
        public static void Draw(Vector3 groundPos, CoronaKind kind, float radius = 1.5f, float drawRange = DrawRange)
        {
            if (Hidden || groundPos == Vector3.Zero || radius <= 0f) return;
            Ped me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            Vector3 p = me.Position;
            float dx = p.X - groundPos.X, dy = p.Y - groundPos.Y;
            if (dx * dx + dy * dy > drawRange * drawRange) return;
            if (Function.Call<bool>(Hash.IS_PAUSE_MENU_ACTIVE) || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING)
                || Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) || Function.Call<bool>(Hash.IS_HUD_HIDDEN)) return;

            float z = Ground(groundPos);
            float d = radius * 2f;
            GTA.World.DrawMarker(MarkerType.VerticalCylinder, new Vector3(groundPos.X, groundPos.Y, z - 0.05f), Vector3.Zero, Vector3.Zero,
                new Vector3(d, d, Height), kind == CoronaKind.Pickup ? Blue : Yellow);
        }

        /// <summary>The ground a little under the given point, looked up once per place (not every frame).</summary>
        private static float Ground(Vector3 pos)
        {
            int now = Game.GameTime;
            int slot = -1;
            for (int i = 0; i < Slots; i++)
                if (_used[i] && Math.Abs(pos.X - _probeFor[i].X) < 0.5f && Math.Abs(pos.Y - _probeFor[i].Y) < 0.5f && Math.Abs(pos.Z - _probeFor[i].Z) < 0.5f) { slot = i; break; }
            if (slot >= 0 && (_found[slot] || now - _probedAt[slot] < 1000)) return _groundZ[slot]; // not loaded yet: look again each second
            if (slot < 0) { slot = _nextSlot; _nextSlot = (_nextSlot + 1) % Slots; }
            _used[slot] = true;
            _probeFor[slot] = pos;
            _probedAt[slot] = now;
            _found[slot] = false;
            _groundZ[slot] = pos.Z;
            if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, pos.X, pos.Y, pos.Z + 1.0f, _outZ, false, false))
            {
                float g = _outZ.GetResult<float>();
                // Only the floor right under it, never a lower street or the sea bed.
                if (g <= pos.Z + 1.0f && pos.Z - g <= 3.0f) { _groundZ[slot] = g; _found[slot] = true; }
            }
            return _groundZ[slot];
        }
    }
}
