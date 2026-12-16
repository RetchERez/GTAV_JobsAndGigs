// Jobs & Gigs: vehicle suitability checks for Taxi / Strangr (design 8.2, RESEARCH_FINDINGS A.11).
// Never calls GET_PED_IN_VEHICLE_SEAT on ambient vehicles; uses IS_VEHICLE_SEAT_FREE(veh, seat, true) directly.
using System.Collections.Generic;
using GTA;
using GTA.Native;
using JobsAndGigs.Core;

namespace JobsAndGigs.World
{
    public enum VehicleVerdict
    {
        Ok,
        NoVehicle,
        VanillaTaxi,
        EmergencyOrMilitary,
        NotPassengerCar,
        NoFreeSeat,
        DamagedOrUnsafe
    }

    public static class VehicleCheck
    {
        public const float MinBodyHealth = 400f;
        public const float MinEngineHealth = 400f;
        public const float MinUprightValue = 0.7f; // tipped over, not just parked on one of the city's steep streets

        private static readonly VehicleSeat[] PreferredSeats =
        {
            VehicleSeat.RightRear,
            VehicleSeat.LeftRear,
            VehicleSeat.RightFront
        };

        public static VehicleVerdict ForRideshare(Ped driver, out Vehicle vehicle)
        {
            vehicle = null;
            if (driver == null || !driver.Exists() || !driver.IsInVehicle())
                return VehicleVerdict.NoVehicle;

            Vehicle v = driver.CurrentVehicle;
            if (v == null || !v.Exists() || v.Driver != driver)
                return VehicleVerdict.NoVehicle;

            vehicle = v;
            if (PauseGate.IsInVanillaTaxi(driver)) return VehicleVerdict.VanillaTaxi;

            VehicleClass cls = v.ClassType;
            if (cls == VehicleClass.Emergency || cls == VehicleClass.Military)
                return VehicleVerdict.EmergencyOrMilitary;

            if (cls == VehicleClass.Motorcycles || cls == VehicleClass.Cycles || cls == VehicleClass.Boats
                || cls == VehicleClass.Helicopters || cls == VehicleClass.Planes || cls == VehicleClass.Trains)
                return VehicleVerdict.NotPassengerCar;

            if (IsDamagedOrUnsafe(v))
                return VehicleVerdict.DamagedOrUnsafe;

            if (CountFreePassengerSeats(v) <= 0)
                return VehicleVerdict.NoFreeSeat;

            return VehicleVerdict.Ok;
        }

        public static bool IsDamagedOrUnsafe(Vehicle v)
        {
            if (v == null || !v.Exists() || v.IsDead) return true;
            float body = Function.Call<float>(Hash.GET_VEHICLE_BODY_HEALTH, v);
            float engine = Function.Call<float>(Hash.GET_VEHICLE_ENGINE_HEALTH, v);
            if (body < MinBodyHealth || engine < MinEngineHealth || engine <= 0f) return true;
            float upright = Function.Call<float>(Hash.GET_ENTITY_UPRIGHT_VALUE, v);
            if (upright < MinUprightValue) return true;
            if (Function.Call<bool>(Hash.IS_VEHICLE_STUCK_ON_ROOF, v)) return true;
            if (Function.Call<bool>(Hash.IS_ENTITY_IN_WATER, v) && !Function.Call<bool>(Hash.IS_VEHICLE_ON_ALL_WHEELS, v))
                return true;
            return false;
        }

        public static int CountFreePassengerSeats(Vehicle v)
        {
            if (v == null || !v.Exists()) return 0;
            int maxPax = Function.Call<int>(Hash.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS, v);
            int free = 0;
            for (int i = 0; i < PreferredSeats.Length; i++)
            {
                int seatIdx = (int)PreferredSeats[i];
                if (seatIdx >= maxPax) continue;
                if (Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v, seatIdx, true)) free++;
            }
            return free;
        }

        /// <summary>Fills dst with up to maxCount free passenger seats (rear seats first, then front passenger).
        /// forPed: who will get in. The game's door check needs a ped, so without one every free seat counts as reachable.</summary>
        public static void FindFreePassengerSeats(Vehicle v, int maxCount, List<VehicleSeat> dst, Ped forPed = null)
        {
            dst.Clear();
            if (v == null || !v.Exists() || maxCount <= 0) return;
            int maxPax = Function.Call<int>(Hash.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS, v);
            for (int i = 0; i < PreferredSeats.Length && dst.Count < maxCount; i++)
            {
                int seatIdx = (int)PreferredSeats[i];
                if (seatIdx >= maxPax) continue;
                bool free = Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v, seatIdx, true);
                bool clear = forPed == null || !forPed.Exists()
                    || Function.Call<bool>(Hash.IS_ENTRY_POINT_FOR_SEAT_CLEAR, forPed, v, seatIdx, false, true);
                if (free && clear) dst.Add(PreferredSeats[i]);
            }
            // If entry-point check was strict due to curb angle, fall back to any free seat.
            if (dst.Count == 0)
            {
                for (int i = 0; i < PreferredSeats.Length && dst.Count < maxCount; i++)
                {
                    int seatIdx = (int)PreferredSeats[i];
                    if (seatIdx >= maxPax) continue;
                    if (Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v, seatIdx, true))
                        dst.Add(PreferredSeats[i]);
                }
            }
        }
    }
}
