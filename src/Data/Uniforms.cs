// Jobs & Gigs: the ready-made uniform for each job and character. Paper Route has none on purpose (owner). Every number was picked from pictures of the clothes
// (Dev Tools > Clothes Pictures), always in the first colour, which is the one the pictures show. Pure data, unit-tested.
using System.Collections.Generic;

namespace JobsAndGigs.Data
{
    public static class Uniforms
    {
        public const int Length = 9 * 3 + 2 * 2; // parts 3-11 with colour and palette, then hat and glasses with colour

        private static readonly Dictionary<string, Dictionary<DutyJob, int[]>> All = new Dictionary<string, Dictionary<DutyJob, int[]>>
        {
            { "michael", new Dictionary<DutyJob, int[]>
            {
                { DutyJob.Delivery, Set(17, 22, hat: 6) },              // polo shirt, jeans, red cap
                { DutyJob.Taxi, Set(24, 21) },                          // sweater over a shirt, khakis
                { DutyJob.Trucking, Set(31, 22) },                      // checked jacket, jeans
                { DutyJob.Courier, Set(16, 21, hat: 1) },               // navy polo shirt, khakis, blue cap
                { DutyJob.Tow, Set(20, 22) },                           // denim shirt, jeans
                { DutyJob.Paramedic, Set(16, 6) },                      // all navy
                { DutyJob.Firefighter, Set(1, 1, hat: 0) },             // full gear and helmet
                { DutyJob.Bus, Set(25, 6) },                            // light blue shirt, navy trousers
                { DutyJob.Garbage, Set(2, 22) },                        // grey T-shirt, jeans
                { DutyJob.CashTransit, Set(11, 10) },                   // green shirt under a vest
                { DutyJob.Chauffeur, Set(29, 25) },                     // black suit
                { DutyJob.Vigilante, Set(6, 6, hat: 9) },               // police uniform
                { DutyJob.Mechanic, Set(12, 11) },                      // red coveralls
                { DutyJob.AirCargo, Set(22, 21) }                       // leather jacket, khakis
            } },
            { "franklin", new Dictionary<DutyJob, int[]>
            {
                { DutyJob.Delivery, Set(4, 20, hat: 15) },              // white T-shirt, jeans, red cap
                { DutyJob.Taxi, Set(28, 20) },                          // grey hoodie, jeans
                { DutyJob.Trucking, Set(27, 8, shoes: 6) },             // vest over a checked shirt, work boots
                { DutyJob.Courier, Set(8, 2, shoes: 10) },              // blue work shirt, dark trousers
                { DutyJob.Tow, Set(1, 1, shoes: 1) },                   // dark coveralls
                { DutyJob.Paramedic, Set(19, 2, shoes: 10) },           // light uniform shirt, dark trousers
                { DutyJob.Firefighter, Set(10, 10, shoes: 10, hat: 5) },
                { DutyJob.Bus, Set(17, 2, shoes: 10) },                 // light blue jacket, dark trousers
                { DutyJob.Garbage, Set(7, 8, shoes: 6, hat: 7) },       // grey work shirt, boots, hard hat
                { DutyJob.CashTransit, Set(16, 16, shoes: 10) },        // all black
                { DutyJob.Chauffeur, Set(25, 19, shoes: 18, shirt: 5) },// dark jacket over a white shirt
                { DutyJob.Vigilante, Set(3, 16, shoes: 10) },           // black tactical jacket, he has no police uniform
                { DutyJob.Mechanic, Set(1, 1, shoes: 1, hat: 16) },     // dark coveralls, cap
                { DutyJob.AirCargo, Set(14, 2, shoes: 10) }             // field jacket
            } },
            { "trevor", new Dictionary<DutyJob, int[]>
            {
                { DutyJob.Delivery, Set(20, 20, hat: 26) },             // red and yellow shirt, orange cap
                { DutyJob.Taxi, Set(28, 21) },                          // patterned sweater, khakis
                { DutyJob.Trucking, Set(23, 23) },                      // vest over a checked shirt, old jeans
                { DutyJob.Courier, Set(25, 20) },                       // blue uniform shirt, grey trousers
                { DutyJob.Tow, Set(19, 18) },                           // denim shirt, cargo trousers
                { DutyJob.Paramedic, Set(21, 3) },                      // all navy
                { DutyJob.Firefighter, Set(1, 1, hat: 0) },
                { DutyJob.Bus, Set(30, 20) },                           // grey jacket and trousers
                { DutyJob.Garbage, Set(0, 17, over: 4) },               // safety vest
                { DutyJob.CashTransit, Set(8, 18) },                    // green shirt under a vest
                { DutyJob.Chauffeur, Set(31, 14) },                     // dark suit
                { DutyJob.Vigilante, Set(7, 8) },                       // sheriff's uniform
                { DutyJob.Mechanic, Set(5, 5) },                        // brown coveralls
                { DutyJob.AirCargo, Set(22, 21) }                       // leather jacket, khakis
            } }
        };

        /// <summary>Null when there is none. The array is shared, so never change it.</summary>
        public static int[] For(string character, DutyJob job)
        {
            Dictionary<DutyJob, int[]> jobs;
            int[] parts;
            return character != null && All.TryGetValue(character, out jobs) && jobs.TryGetValue(job, out parts) ? parts : null;
        }

        private static int[] Set(int top, int legs, int shoes = 0, int over = 0, int shirt = 0, int hat = -1)
        {
            var v = new int[Length];
            v[0] = top;                 // part 3
            v[3] = legs;                // part 4
            v[9] = shoes;               // part 6
            v[15] = over;               // part 8
            v[24] = shirt;              // part 11
            v[27] = hat;
            v[29] = -1;                 // no glasses
            return v;
        }
    }
}
