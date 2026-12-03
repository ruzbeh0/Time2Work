using System;
using System.Linq;
using System.Reflection;
using Game.Citizens;
using Game.Simulation;
using HarmonyLib;
using Unity.Collections;
using Unity.Entities;

namespace Time2Work.Utils
{
    internal static class GameApiCompatibility
    {
        internal static int ValidatedHappinessTimeDataStores { get; private set; }
        // Check contracts before disabling any vanilla system. A matching
        // assembly reference alone does not validate reflection/Harmony targets.
        public static void Validate()
        {
            RequireField(typeof(Citizen), "m_LeisureData", typeof(byte));
            RequireMethod(typeof(Citizen), "GetLeisureCounter", typeof(int), Type.EmptyTypes);
            RequireMethod(typeof(Citizen), "SetLeisureCounter", typeof(void), new[] { typeof(int) });
            RequireMethod(typeof(Citizen), "GetLeisureQuality", typeof(int), Type.EmptyTypes);
            RequireMethod(typeof(Citizen), "SetLeisureQuality", typeof(void), new[] { typeof(int) });
            RequireMethod(typeof(Citizen), "GetLeisureWellbeing", typeof(int), Type.EmptyTypes);
            RequireField(typeof(LeisureSeekerCooldown), "m_EndFrame", typeof(uint));
            RequireField(typeof(LeisureEvent), "m_ServiceUse", typeof(int));
            RequireField(typeof(Leisure), "m_LastPossibleFrameSkippingWork", typeof(uint));
            if (!typeof(IEnableableComponent).IsAssignableFrom(typeof(AreaVisitor)) ||
                !typeof(IEnableableComponent).IsAssignableFrom(typeof(CurrentVisit)))
                throw Incompatible("enableable AreaVisitor/CurrentVisit");

            RequireField(typeof(TimeSystem), "m_Time", typeof(float));
            RequireField(typeof(TimeSystem), "m_Date", typeof(float));
            RequireField(typeof(TimeSystem), "m_Year", typeof(int));
            RequireField(typeof(CityServiceBudgetSystem), "m_Expenses", typeof(NativeArray<int>));
            RequireField(typeof(CityServiceBudgetSystem), "m_ExpensesTemp", typeof(NativeArray<int>));
            ValidateDeclaredHarmonyTargets();
            HappinessTimeDataPatchContract.ValidateOriginal();
            ValidatedHappinessTimeDataStores = 1;
        }

        private static void RequireField(Type type, string name, Type fieldType)
        {
            var field = AccessTools.Field(type, name);
            if (field == null || field.IsStatic || field.FieldType != fieldType)
            {
                throw Incompatible(type.FullName + "." + name);
            }
        }

        private static void RequireMethod(Type type, string name, Type returnType, Type[] parameters)
        {
            var method = AccessTools.Method(type, name, parameters);
            if (method == null || method.ReturnType != returnType)
                throw Incompatible(type.FullName + "." + name);
        }

        private static void ValidateDeclaredHarmonyTargets()
        {
            foreach (Type patchType in typeof(GameApiCompatibility).Assembly.GetTypes())
            {
                ValidateAttributes(patchType.GetCustomAttributes(typeof(HarmonyPatch), false).Cast<HarmonyPatch>());
                foreach (MethodInfo method in patchType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    ValidateAttributes(method.GetCustomAttributes(typeof(HarmonyPatch), false).Cast<HarmonyPatch>());
            }
        }

        private static void ValidateAttributes(System.Collections.Generic.IEnumerable<HarmonyPatch> attributes)
        {
            foreach (var attribute in attributes)
            {
                var target = attribute.info;
                if (target.declaringType == null || string.IsNullOrEmpty(target.methodName)) continue;
                MethodInfo method = AccessTools.Method(target.declaringType, target.methodName, target.argumentTypes);
                if (method == null) throw Incompatible(target.declaringType.FullName + "." + target.methodName);
            }
        }

        private static NotSupportedException Incompatible(string contract) => new NotSupportedException(
            "This Realistic Trips build requires the Cities: Skylines II 1.6.5 visitor/leisure API: " + contract +
            ". Rebuild against the installed game before running simulation.");
    }
}
