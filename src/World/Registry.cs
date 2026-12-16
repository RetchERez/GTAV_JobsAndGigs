// Jobs & Gigs: owns every entity the mod creates, enforces the design 5 entity budget
// (4 peds, 3 vehicles, 1 trailer, 6 props), and sweeps JG_ / JG orphans on load/reload.
using System;
using System.Collections.Generic;
using GTA;
using JobsAndGigs.Core;

namespace JobsAndGigs.World
{
    public sealed class Registry
    {
        public const int MaxPeds = 4;
        public const int MaxVehicles = 3;
        public const int MaxTrailers = 1;
        public const int MaxProps = 6;

        private readonly List<Ped> _peds = new List<Ped>();
        private readonly List<Vehicle> _vehicles = new List<Vehicle>();
        private readonly List<Vehicle> _trailers = new List<Vehicle>();
        private readonly List<Prop> _props = new List<Prop>();

        private RelationshipGroup _customersGroup;
        private RelationshipGroup _passengersGroup;
        private RelationshipGroup _devGroup;
        private RelationshipGroup _hostileGroup;
        private bool _groupsReady;

        public int PedCount { get { return _peds.Count; } }
        public int VehicleCount { get { return _vehicles.Count; } }
        public int TrailerCount { get { return _trailers.Count; } }
        public int PropCount { get { return _props.Count; } }

        // Fires started for the firefighter job. Always removed with everything else.
        private readonly List<int> _fires = new List<int>();

        public bool StartFire(GTA.Math.Vector3 pos) { return StartFireId(pos) != -1; }

        /// <summary>Starts one tracked fire; returns its handle, or -1.</summary>
        public int StartFireId(GTA.Math.Vector3 pos)
        {
            int f = GTA.Native.Function.Call<int>(GTA.Native.Hash.START_SCRIPT_FIRE, pos.X, pos.Y, pos.Z, 1, false);
            if (f != -1) _fires.Add(f);
            return f;
        }

        /// <summary>Removes one tracked fire.</summary>
        public void RemoveFire(int f)
        {
            if (f == -1 || !_fires.Remove(f)) return;
            try { GTA.Native.Function.Call(GTA.Native.Hash.REMOVE_SCRIPT_FIRE, f); }
            catch (Exception ex) { Log.Error("RemoveFire", ex); }
        }

        public void RemoveFires()
        {
            for (int i = 0; i < _fires.Count; i++)
            {
                try { GTA.Native.Function.Call(GTA.Native.Hash.REMOVE_SCRIPT_FIRE, _fires[i]); }
                catch (Exception ex) { Log.Error("RemoveFires", ex); }
            }
            _fires.Clear();
        }

        public bool CanSpawnPed { get { return _peds.Count < MaxPeds; } }
        public bool CanSpawnVehicle { get { return _vehicles.Count < MaxVehicles; } }
        public bool CanSpawnTrailer { get { return _trailers.Count < MaxTrailers; } }
        public bool CanSpawnProp { get { return _props.Count < MaxProps; } }

        public RelationshipGroup CustomersGroup { get { EnsureGroups(); return _customersGroup; } }
        public RelationshipGroup PassengersGroup { get { EnsureGroups(); return _passengersGroup; } }
        public RelationshipGroup HostileGroup { get { EnsureGroups(); return _hostileGroup; } }
        public RelationshipGroup DevGroup { get { EnsureGroups(); return _devGroup; } }

        public void EnsureGroups()
        {
            if (_groupsReady) return;
            _customersGroup = GTA.World.AddRelationshipGroup(Markers.CustomersGroup);
            _passengersGroup = GTA.World.AddRelationshipGroup(Markers.PassengersGroup);
            _devGroup = GTA.World.AddRelationshipGroup(Markers.DevGroup);
            _hostileGroup = GTA.World.AddRelationshipGroup(Markers.HostileGroup);
            _groupsReady = true;
        }

        public void Track(Ped ped, RelationshipGroup group)
        {
            if (ped == null) return;
            EnsureGroups();
            ped.IsPersistent = true;
            ped.RelationshipGroup = Markers.IsModGroup(group.Hash) ? group : _devGroup;
            _peds.Add(ped);
        }

        /// <summary>Takes ownership of an ambient ped without clearing its current task (used for street hails).</summary>
        public void TrackAmbientPed(Ped ped, RelationshipGroup group)
        {
            if (ped == null) return;
            EnsureGroups();
            ped.SetIsPersistentNoClearTask(true);
            ped.RelationshipGroup = Markers.IsModGroup(group.Hash) ? group : _passengersGroup;
            _peds.Add(ped);
        }

        public void TrackVehicle(Vehicle vehicle, string plate)
        {
            if (vehicle == null) return;
            if (!Markers.IsModPlate(plate))
            {
                Log.Write("WARNING: plate '" + plate + "' is not a JG plate, using JG99DV");
                plate = Markers.MakePlate(99, Markers.RoleDev);
            }
            vehicle.IsPersistent = true;
            vehicle.Mods.LicensePlate = plate;
            _vehicles.Add(vehicle);
        }

        public void TrackTrailer(Vehicle trailer, string plate)
        {
            if (trailer == null) return;
            if (!Markers.IsModPlate(plate))
            {
                Log.Write("WARNING: trailer plate '" + plate + "' is not a JG plate, using JG99TL");
                plate = Markers.MakePlate(99, Markers.RoleTrailer);
            }
            trailer.IsPersistent = true;
            trailer.Mods.LicensePlate = plate;
            _trailers.Add(trailer);
        }

        public void TrackProp(Prop prop)
        {
            if (prop == null) return;
            prop.IsPersistent = true;
            _props.Add(prop);
        }

        public Vehicle Trailer { get { return _trailers.Count > 0 ? _trailers[0] : null; } }

        /// <summary>The nearest of the mod's own vehicles, or null.</summary>
        public Vehicle VehicleNear(GTA.Math.Vector3 at, float range, Vehicle skip)
        {
            Vehicle best = null;
            for (int i = 0; i < _vehicles.Count; i++)
            {
                Vehicle v = _vehicles[i];
                if (v == null || !v.Exists() || v == skip) continue;
                float d = v.Position.DistanceTo(at);
                if (d <= range) { range = d; best = v; }
            }
            return best;
        }

        public bool Owns(Ped ped)
        {
            for (int i = 0; i < _peds.Count; i++) if (_peds[i] == ped) return true;
            return false;
        }

        /// <summary>Drops entries whose entity no longer exists in the world.</summary>
        public void Prune()
        {
            for (int i = _peds.Count - 1; i >= 0; i--)
                if (_peds[i] == null || !_peds[i].Exists()) _peds.RemoveAt(i);
            for (int i = _vehicles.Count - 1; i >= 0; i--)
                if (_vehicles[i] == null || !_vehicles[i].Exists()) _vehicles.RemoveAt(i);
            for (int i = _trailers.Count - 1; i >= 0; i--)
                if (_trailers[i] == null || !_trailers[i].Exists()) _trailers.RemoveAt(i);
            for (int i = _props.Count - 1; i >= 0; i--)
                if (_props[i] == null || !_props[i].Exists()) _props.RemoveAt(i);
        }

        public void Release(Ped ped)
        {
            if (ped == null) return;
            _peds.Remove(ped);
            if (ped.Exists()) { ped.IsPersistent = false; ped.MarkAsNoLongerNeeded(); }
        }

        public void Despawn(Ped ped)
        {
            if (ped != null && ped.Exists()) ped.Delete();
            _peds.Remove(ped);
        }

        public void Release(Vehicle vehicle)
        {
            if (vehicle == null) return;
            _vehicles.Remove(vehicle);
            _trailers.Remove(vehicle);
            LetGo(vehicle);
        }

        private static readonly Random PlateRng = new Random();
        private readonly List<int> _released = new List<int>(); // handles of vehicles we let go, newest last

        /// <summary>The vehicle was ours and has been released (its plate is an ordinary one now).</summary>
        public bool WasReleased(Vehicle vehicle)
        {
            return vehicle != null && _released.Contains(vehicle.Handle);
        }

        /// <summary>Released vehicles are the world's (or the player's) from now on: an ordinary plate, so the cleanup on the
        /// next load (SweepOrphans) doesn't take one back that the player kept, for example in a garage.</summary>
        private void LetGo(Vehicle vehicle)
        {
            if (!vehicle.Exists()) return;
            vehicle.IsPersistent = false;
            vehicle.MarkAsNoLongerNeeded();
            if (!Markers.IsModPlate(vehicle.Mods.LicensePlate)) return;
            const string letters = "ABCDEFGHJKLMNPRSTUVWXYZ";
            var p = new char[8];
            for (int i = 0; i < 8; i++)
                p[i] = i >= 2 && i <= 4 ? letters[PlateRng.Next(letters.Length)] : (char)('0' + PlateRng.Next(10)); // the game's own 12ABC345 style
            vehicle.Mods.LicensePlate = new string(p);
            _released.Add(vehicle.Handle);
            if (_released.Count > 32) _released.RemoveAt(0);
        }

        public void Despawn(Vehicle vehicle)
        {
            if (vehicle != null && vehicle.Exists()) vehicle.Delete();
            _vehicles.Remove(vehicle);
            _trailers.Remove(vehicle);
        }

        public void Release(Prop prop)
        {
            if (prop == null) return;
            _props.Remove(prop);
            if (prop.Exists()) { prop.IsPersistent = false; prop.MarkAsNoLongerNeeded(); }
        }

        public void Despawn(Prop prop)
        {
            if (prop != null && prop.Exists()) prop.Delete();
            _props.Remove(prop);
        }

        /// <summary>Deletes all tracked entities. Guarded per entity so one bad handle can't block cleanup.
        /// keep / keepTrailer (the vehicle the player sits in and its trailer) are released instead, so nobody is dropped onto the road.</summary>
        public int DeleteAll(Vehicle keep = null, Vehicle keepTrailer = null)
        {
            int n = 0;
            RemoveFires();
            for (int i = 0; i < _peds.Count; i++)
            {
                try { if (_peds[i] != null && _peds[i].Exists()) { _peds[i].Delete(); n++; } }
                catch (Exception ex) { Log.Error("DeleteAll ped", ex); }
            }
            for (int i = 0; i < _vehicles.Count; i++)
            {
                try
                {
                    Vehicle v = _vehicles[i];
                    if (v == null || !v.Exists()) continue;
                    if (Spared(v, keep, keepTrailer)) { LetGo(v); continue; }
                    v.Delete();
                    n++;
                }
                catch (Exception ex) { Log.Error("DeleteAll vehicle", ex); }
            }
            for (int i = 0; i < _trailers.Count; i++)
            {
                try
                {
                    Vehicle t = _trailers[i];
                    if (t == null || !t.Exists()) continue;
                    if (Spared(t, keep, keepTrailer)) { LetGo(t); continue; }
                    t.Delete();
                    n++;
                }
                catch (Exception ex) { Log.Error("DeleteAll trailer", ex); }
            }
            for (int i = 0; i < _props.Count; i++)
            {
                try { if (_props[i] != null && _props[i].Exists()) { _props[i].Delete(); n++; } }
                catch (Exception ex) { Log.Error("DeleteAll prop", ex); }
            }
            _peds.Clear();
            _vehicles.Clear();
            _trailers.Clear();
            _props.Clear();
            return n;
        }

        private static bool Spared(Vehicle v, Vehicle keep, Vehicle keepTrailer)
        {
            return keep != null && v == keep || keepTrailer != null && v == keepTrailer;
        }

        /// <summary>On load/reload: deletes leftover JG_ peds and JG-plated vehicles/trailers.
        /// Never touches the player or the vehicle the player is in or last drove.</summary>
        public static int SweepOrphans()
        {
            int peds = 0, vehicles = 0;
            Ped playerPed = Game.Player.Character;
            Ped[] allPeds = GTA.World.GetAllPeds();
            for (int i = 0; i < allPeds.Length; i++)
            {
                Ped p = allPeds[i];
                if (p == null || p == playerPed || p.IsPlayer) continue;
                if (Markers.IsModGroup(p.RelationshipGroup.Hash)) { p.Delete(); peds++; }
            }
            Vehicle current = playerPed.CurrentVehicle;
            Vehicle last = playerPed.LastVehicle;
            Vehicle[] allVehs = GTA.World.GetAllVehicles();
            for (int i = 0; i < allVehs.Length; i++)
            {
                Vehicle v = allVehs[i];
                if (v == null || v == current || v == last) continue;
                if (Markers.IsModPlate(v.Mods.LicensePlate)) { v.Delete(); vehicles++; }
            }
            Log.Write("Orphan sweep: removed " + peds + " peds, " + vehicles + " vehicles");
            return peds + vehicles;
        }
    }
}
