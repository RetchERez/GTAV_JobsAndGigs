// Jobs & Gigs: trailer hitching, cargo damage, jackknife/rollover, and tanker leak monitor (design 8.3).
// Calls trailer natives directly via Function.Call(Hash.X) because SHVDN 3.6.0 has no trailer helpers.
using System;
using System.Globalization;
using GTA;
using GTA.Native;
using JobsAndGigs.Core;
using JobsAndGigs.Rules;

namespace JobsAndGigs.World
{
    public sealed class TrailerWatch
    {
        public const int ReHitchTimeoutMs = 180000; // 3 min

        private readonly CargoWeight _weight;
        private readonly bool _isTanker;
        private readonly bool _devLogAngles;

        private double _condition = 100.0;
        private float _lastHealth = -1f;
        private const float RolloverUpright = 0.5f; // about 60 degrees over; steep roads and kerbs stay well above this
        private int _jackknifeMs;
        private bool _jackknifed, _rolled;
        private float _peakAngleLogged;
        private bool _leaking;
        private int _detachedMs;
        private bool _wasHitched;
        private int _lastPollAt;

        public double Condition { get { return _condition; } }
        public bool IsLeaking { get { return _leaking; } }
        public bool IsHitched { get { return _wasHitched; } }
        public int DetachedMs { get { return _detachedMs; } }
        public bool JustJackknifed { get; private set; }
        public bool JustStartedLeak { get; private set; }
        public bool JustDetached { get; private set; }
        public bool JustRehitched { get; private set; }

        public TrailerWatch(CargoWeight weight, bool isTanker, bool devLogAngles)
        {
            _weight = weight;
            _isTanker = isTanker;
            _devLogAngles = devLogAngles;
        }

        /// <summary>True when truck has our exact trailer attached (direct native call).</summary>
        public static bool IsAttachedTo(Vehicle truck, Vehicle trailer)
        {
            if (truck == null || !truck.Exists() || trailer == null || !trailer.Exists()) return false;
            if (!Function.Call<bool>(Hash.IS_VEHICLE_ATTACHED_TO_TRAILER, truck)) return false;
            var outArg = new OutputArgument();
            if (!Function.Call<bool>(Hash.GET_VEHICLE_TRAILER_VEHICLE, truck, outArg)) return false;
            return outArg.GetResult<int>() == trailer.Handle;
        }

        public static bool IsSemiTruck(Vehicle v)
        {
            if (v == null || !v.Exists()) return false;
            int h = v.Model.Hash;
            return h == Game.GenerateHash("phantom")
                || h == Game.GenerateHash("packer")
                || h == Game.GenerateHash("hauler")
                || h == Game.GenerateHash("phantom3")
                || h == Game.GenerateHash("hauler2")
                || h == Game.GenerateHash("phantom4");
        }

        /// <summary>Polls hitch, damage, jackknife, rollover, and tanker leaks at 2-4 Hz.</summary>
        public void Update(Vehicle truck, Vehicle trailer, bool inDeliveryZone, double dtSeconds)
        {
            JustJackknifed = false;
            JustStartedLeak = false;
            JustDetached = false;
            JustRehitched = false;

            if (trailer == null || !trailer.Exists()) return;

            if (_leaking)
                _condition = CargoRules.ApplyTankerLeak(_condition, dtSeconds);

            int now = Game.GameTime;
            if (now - _lastPollAt < 250) return;
            int dtMs = _lastPollAt == 0 ? 250 : Math.Min(1000, now - _lastPollAt);
            _lastPollAt = now;

            bool hitched = IsAttachedTo(truck, trailer);
            if (_wasHitched && !hitched) JustDetached = true;
            if (!_wasHitched && hitched) { JustRehitched = true; _detachedMs = 0; }
            _wasHitched = hitched;

            if (!hitched && !inDeliveryZone)
                _detachedMs += dtMs;
            else
                _detachedMs = 0;

            // Body health jump -> cargo damage.
            float hp = Function.Call<float>(Hash.GET_VEHICLE_BODY_HEALTH, trailer);
            if (_lastHealth >= 0f && _lastHealth - hp >= 10f)
                _condition = CargoRules.ApplyDamageJump(_condition, _lastHealth - hp, _weight);
            _lastHealth = hp;

            // Tanker gunfire check (weaponType 2 = any firearm/projectile).
            if (_isTanker && !_leaking && Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_WEAPON, trailer, 0, 2))
            {
                _leaking = true;
                JustStartedLeak = true;
                Function.Call(Hash.CLEAR_ENTITY_LAST_DAMAGE_ENTITY, trailer);
                Log.Write("Trucking: tanker took gunfire damage, fuel leak started");
            }

            // Rollover: a real one only, while it's being pulled. Charged once, and again only after it has been put back upright.
            float upright = Function.Call<float>(Hash.GET_ENTITY_UPRIGHT_VALUE, trailer);
            bool towing = (hitched || JustDetached) && trailer.Speed > 1.0f;
            if (_rolled) { if (upright > 0.9f) _rolled = false; }
            else if (towing && upright < RolloverUpright)
            {
                _rolled = true;
                _condition = CargoRules.ApplyJackknifeOrRollover(_condition);
                JustJackknifed = true;
                Log.Write("Trucking: trailer rollover (upright=" + upright.ToString("0.00", CultureInfo.InvariantCulture) + ")");
            }

            // Jackknife: charged once per swing-out, and again only after the trailer has straightened up.
            if (hitched && truck != null && truck.Exists())
            {
                float angle = CargoRules.HeadingDiffDeg(truck.Heading, trailer.Heading);
                if (_devLogAngles && truck.Speed >= CargoRules.MinJackknifeSpeedMps && angle > 55f && angle > _peakAngleLogged + 5f)
                {
                    _peakAngleLogged = angle;
                    Log.Write(string.Format(CultureInfo.InvariantCulture,
                        "M6 Jackknife log: angle={0:0.0} deg at {1:0.1} m/s", angle, truck.Speed));
                }
                if (_jackknifed)
                {
                    if (angle < CargoRules.JackknifeClearDeg) _jackknifed = false;
                    _jackknifeMs = 0;
                }
                else if (angle >= CargoRules.DefaultJackknifeAngleDeg && truck.Speed >= CargoRules.MinJackknifeSpeedMps)
                {
                    _jackknifeMs += dtMs;
                    if (_jackknifeMs >= 500)
                    {
                        _jackknifeMs = 0;
                        _jackknifed = true;
                        _condition = CargoRules.ApplyJackknifeOrRollover(_condition);
                        JustJackknifed = true;
                        Log.Write("Trucking: jackknife hit at " + angle.ToString("0.0", CultureInfo.InvariantCulture) + " deg");
                    }
                }
                else
                {
                    _jackknifeMs = 0;
                }
            }
            else
            {
                _jackknifeMs = 0;
            }
        }
    }
}
