using System;
using Game.Citizens;
using Game.Simulation;

namespace Time2Work.Utils
{
    internal static class GameApiCompatibility
    {
        // Check the leisure API before enabling any RT systems. In particular,
        // a 1.6.4 Burst build must not run with the reworked 1.6.5 leisure API.
        public static void Validate()
        {
            RequireField(typeof(Citizen), "m_LeisureCounter", typeof(byte));
            RequireField(typeof(LeisureSeekerCooldown), "m_SimulationFrame", typeof(uint));
            RequireField(typeof(LeisureEvent), "m_Efficiency", typeof(int));
        }

        private static void RequireField(Type type, string name, Type fieldType)
        {
            var field = type.GetField(name);
            if (field == null || field.IsStatic || field.FieldType != fieldType)
            {
                throw new NotSupportedException(
                    "This Realistic Trips build requires the Cities: Skylines II 1.6.4 leisure API: " + type.FullName + "." + name + ". " +
                    "Rebuild Realistic Trips against the installed game before running simulation.");
            }
        }
    }
}
