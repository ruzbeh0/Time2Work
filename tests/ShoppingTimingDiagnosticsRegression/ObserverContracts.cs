using System.Reflection;
using System.Reflection.Emit;

internal static class ObserverContracts
{
    internal static int Check(string assemblyPath, bool expectNewShoppingJob = true)
    {
        const string managed = @"C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II\Cities2_Data\Managed";
        AppDomain.CurrentDomain.AssemblyResolve += (_, request) =>
        {
            var path = Path.Combine(managed, new AssemblyName(request.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        return Inspect(Assembly.LoadFrom(Path.GetFullPath(assemblyPath)), expectNewShoppingJob);
    }

    private static int Inspect(Assembly mod, bool expectNewShoppingJob)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        int checks = 0;
        void Assert(bool result, string message)
        { if (!result) throw new InvalidOperationException(message); checks++; }
        var observer = mod.GetType("Time2Work.Systems.WorkAttendanceSystem", true);
        var sample = observer.GetNestedType("WorkDiagnosticSample", BindingFlags.NonPublic);
        Assert(sample != null, "Managed diagnostic sample exists in built mod");
        foreach (var type in new[] { observer, sample })
        {
            Assert(!type.CustomAttributes.Any(a => a.AttributeType.FullName == "Unity.Burst.BurstCompileAttribute"), "Diagnostic container is managed");
            Assert(!type.GetFields(flags).Any(f => f.FieldType.FullName.StartsWith("Unity.Collections.Native")), "Observer retains no native collection fields");
            foreach (var method in type.GetMethods(flags))
            {
                Assert(!method.CustomAttributes.Any(a => a.AttributeType.FullName == "Unity.Burst.BurstCompileAttribute"), "Diagnostic method is managed: " + method.Name);
                Assert(!Il.Read(method).Any(i => i.Member is MethodInfo m &&
                    (m.DeclaringType.FullName.StartsWith("Unity.Entities.EntityManager") ||
                     m.DeclaringType.FullName.StartsWith("Unity.Entities.EntityCommandBuffer") ||
                     m.DeclaringType.FullName.StartsWith("Unity.Entities.ComponentLookup") ||
                     m.DeclaringType.FullName.StartsWith("Unity.Entities.BufferLookup") ||
                     m.DeclaringType.FullName.StartsWith("Unity.Entities.DynamicBuffer")) &&
                    (m.Name.StartsWith("Set") || m.Name.StartsWith("Add") || m.Name.StartsWith("Remove") ||
                     m.Name.StartsWith("Destroy") || m.Name.StartsWith("Create") || m.Name == "set_Item")),
                    "Observer contains no ECS mutation: " + method.Name);
            }
        }
        var prepare = Il.Read(observer.GetMethod("PrepareWorkDiagnostics", flags));
        int lookups = 0;
        for (int i = 1; i < prepare.Count; i++)
            if (prepare[i].Member is MethodInfo m && (m.Name == "GetComponentLookup" || m.Name == "GetBufferLookup"))
            {
                Assert(prepare[i - 1].Code == OpCodes.Ldc_I4_1, "Optional diagnostic lookup is read-only: " + m);
                lookups++;
            }
        int fields = sample.GetFields(flags).Count(f => f.FieldType.FullName.StartsWith("Unity.Entities.ComponentLookup") ||
            f.FieldType.FullName.StartsWith("Unity.Entities.BufferLookup"));
        Assert(lookups == fields && lookups == 31, "All thirty-one optional diagnostic lookups are registered read-only");
        var update = Il.Read(observer.GetMethod("OnUpdate", flags));
        int registered = update.FindIndex(i => i.Member is MethodInfo m && m.Name == "PrepareWorkDiagnostics");
        int completed = update.FindIndex(i => i.Member is MethodInfo m && m.Name == "Complete" && m.DeclaringType.FullName == "Unity.Jobs.JobHandle");
        Assert(registered >= 0 && completed > registered, "Optional readers register before completing producer dependencies");
        int clockRead = update.FindIndex(i => i.Member is MethodInfo m && m.Name == "ReadSimulationDay");
        Assert(clockRead > completed, "Clock singleton is read only after completing its registered producer dependencies");
        int revisionRead = update.FindIndex(i => i.Member is MethodInfo m && m.Name == "get_LastRefreshRevision");
        int refreshedGate = update.FindIndex(i => i.Member is MethodInfo m && m.Name == "IsRefreshConfirmed");
        Assert(revisionRead > completed && refreshedGate > revisionRead, "Refreshed cohort reads schedule revision after completing producers");
        Assert(update.Any(i => i.Member is MethodInfo m && m.Name == "Observe" && m.DeclaringType.FullName == "Time2Work.Utils.WorkAttendanceTracker" && m.GetParameters().Length == 6),
            "Observer supplies refresh confirmation to the shared legacy/refreshed tracker");
        Assert(update.Any(i => i.Member is MethodInfo m && m.Name == "SummarizeConfirmed"), "Refreshed totals are reported alongside legacy totals");
        int followupReport = update.FindIndex(i => i.Member is MethodInfo m && m.Name == "ReportRecoveryFollowups");
        Assert(followupReport > completed, "Recovery follow-up reads use the completed observer dependency set");
        int scheduleReport = update.FindIndex(i => i.Member is MethodInfo m && m.Name == "ObserveSchedule");
        Assert(scheduleReport > completed && update.Count(i => i.Member is MethodInfo m && m.Name == "ObserveSchedule") == 1,
            "Schedule freshness reuses the completed existing worker scan");
        var observeSchedule = Il.Read(sample.GetMethod("ObserveSchedule", flags));
        Assert(!observeSchedule.Any(i => i.Member is MethodInfo m &&
            (m.Name == "ToEntityArray" || m.Name == "ToArchetypeChunkArray" || m.Name == "CreateEntityQuery")),
            "Freshness accounting performs no extra ECS scan");
        var reportFollowup = Il.Read(sample.GetMethod("ReportRecoveryFollowups", flags));
        Assert(reportFollowup.Any(i => i.Member is MethodInfo m && m.Name == "DescribePath") &&
            reportFollowup.Any(i => i.Member is MethodInfo m && m.Name == "DescribeActorActivity"),
            "Recovered workers reuse managed actor/path descriptions");
        Assert(!reportFollowup.Any(i => i.Member is MethodInfo m &&
            (m.Name == "GetComponentLookup" || m.Name == "GetBufferLookup" || m.Name == "CreateEntityQuery" || m.Name == "ToArchetypeChunkArray")),
            "Detailed follow-ups register no late dependencies and perform no extra world scan");
        Assert(reportFollowup.Any(i => i.Member is MethodInfo m && m.Name == "Observe" && m.DeclaringType.Name == "Movement"),
            "Follow-ups use the tested entity/gap-aware movement helper");
        Assert(update.All(i => i.Member is not MethodInfo m || m.DeclaringType.FullName != "Time2Work.Time2WorkWorkerSystem"),
            "Managed observer does not invoke or replace worker departure decisions");
        var recovery = mod.GetType("Time2Work.Systems.OrphanLeisureRecoverySystem", true);
        var recoveryUpdate = Il.Read(recovery.GetMethod("OnUpdate", flags));
        int recoveryRemoval = recoveryUpdate.FindIndex(i => i.Member is MethodInfo m && m.Name == "RemoveComponent" && m.DeclaringType.FullName == "Unity.Entities.EntityManager");
        int journalRecord = recoveryUpdate.FindIndex(i => i.Member is MethodInfo m && m.Name == "Record" && m.DeclaringType.FullName == "Time2Work.Utils.RecoveryFollowupTracker");
        var modLoad = Il.Read(mod.GetType("Time2Work.Mod", true).GetMethod("OnLoad", flags));
        bool samplingEnabled = modLoad.Any(i => i.Member is MethodInfo m && m.IsGenericMethod &&
            m.GetGenericArguments().Any(t => t == observer));
        Assert(recoveryRemoval >= 0 && (samplingEnabled ? journalRecord > recoveryRemoval : journalRecord < 0),
            "Enabled follow-up journal runs only after recovery; quiet release does not populate it");
        var clockCalls = Il.Read(sample.GetMethod("ReadSimulationDay", flags));
        Assert(clockCalls.Any(i => i.Member is MethodInfo m && m.Name == "GetDay" && m.DeclaringType.FullName == "Time2Work.Time2WorkTimeSystem"),
            "Schedule diagnostic uses the same internal day-index calculation as schedule generation");
        var observe = Il.Read(sample.GetMethod("Observe", flags));
        Assert(observe.Any(i => i.Member is FieldInfo f && f.Name == "SimulationDay") &&
            !observe.Any(i => i.Member is FieldInfo f && f.Name == "CalendarDay"), "Schedule mismatch compares simulation-day indices, not day-of-month");
        var travel = mod.GetType("Time2Work.Time2WorkCitizenTravelPurposeSystem", true);
        var stopJob = travel.GetNestedType("CitizenStopShoppingJob", BindingFlags.NonPublic);
        var transportField = stopJob.GetField("m_CurrentTransports", flags);
        Assert(transportField == null, "Shopping completion preserves the stable job layout without a transport lookup field");
        var travelUpdate = Il.Read(travel.GetMethod("OnUpdate", flags));
        int transportRead = travelUpdate.FindIndex(i => i.Member is MethodInfo m && m.Name == "GetComponentLookup" &&
            m.IsGenericMethod && m.GetGenericArguments()[0].FullName == "Game.Citizens.CurrentTransport");
        int firstJob = travelUpdate.FindIndex(i => i.Member is MethodInfo m && m.Name == "ScheduleParallel");
        Assert(transportRead == -1, "Travel-purpose scheduler adds no transport lookup registration");
        var stopInstructions = Il.Read(stopJob.GetMethod("Execute", flags));
        int chunkPresenceChecks = stopInstructions.Count(i => i.Member is MethodInfo m && m.Name == "Has" &&
            m.DeclaringType.FullName == "Unity.Entities.ArchetypeChunk" && m.IsGenericMethod &&
            m.GetGenericArguments()[0].FullName == "Game.Citizens.CurrentTransport");
        Assert(chunkPresenceChecks == (expectNewShoppingJob ? 1 : 0),
            "Transport presence is checked once per chunk only in the repaired completion job");
        Assert(!Il.Read(stopJob.GetMethod("Execute", flags)).Any(i => i.Member is MethodInfo m && m.DeclaringType.FullName.Contains("Logging")),
            "No managed logger call was added to the Burst shopping-completion job");
        Console.WriteLine($"PASS: {checks} compiled observer/transport contracts: 31 read-only observer lookups, dependency registration, managed logging and no observer ECS mutations/native collection fields.");
        return checks;
    }
}
