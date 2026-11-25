#if DEBUG
using System;
using System.Reflection;
using System.Threading;
using Colossal.TestFramework;
using Time2Work.Systems;
using Time2Work.Utils;
using Unity.Collections;
using Unity.Jobs;

namespace Time2Work.Tests
{
    // Runs at the main menu: no city, entity, or player-save changes are required.
    [TestDescriptor(ScenarioName, (Category)(1 << 24))]
    public sealed class EventSnapshotRegressionScenario : TestScenario
    {
        private const string ScenarioName = "Realistic Trips event snapshot regression";
        private static int s_ReleaseGate;

        public static void Register()
        {
            TestScenarioSystem system = TestScenarioSystem.instance;
            if (system == null)
            {
                Mod.log.Warn("Event snapshot regression scenario could not register: test framework is not initialized.");
                return;
            }

            // Initial framework discovery can precede loading mod assemblies.
            system.scenarios[ScenarioName] = new TestScenarioSystem.Scenario
            {
                category = (Category)(1 << 24),
                testPhase = TestPhase.Default,
                test = typeof(EventSnapshotRegressionScenario),
                disabled = false
            };
        }

        [Test]
        private void EventWindowsPreserveInclusiveBoundaries()
        {
            using (var buffers = new EventBufferScope())
            {
                ExpectActive(0.5f, false, "uncreated event buffers");
                buffers.Set(new float[0], new float[0]);
                ExpectActive(0.5f, false, "zero-length event buffers");

                buffers.Set(new[] { 0.25f }, new[] { 0.75f });
                ExpectActive(0.249f, false, "before event start");
                ExpectActive(0.25f, true, "inclusive event start");
                ExpectActive(0.5f, true, "inside event window");
                ExpectActive(0.75f, true, "inclusive event end");
                ExpectActive(0.751f, false, "after event end");

                buffers.Set(new[] { 0.1f, 0.6f }, new[] { 0.2f, 0.8f });
                ExpectActive(0.15f, true, "first of multiple events");
                ExpectActive(0.4f, false, "gap between events");
                ExpectActive(0.7f, true, "second of multiple events");

                // The old job scanned the buffers, not numberEvents. Preserve that behavior.
                SpecialEventSystem.numberEvents = 0;
                ExpectActive(0.7f, true, "event metadata count does not change buffer semantics");
            }
        }

        [Test]
        private void MissingDisposedAndMismatchedBuffersAreSafe()
        {
            using (var buffers = new EventBufferScope())
            {
                buffers.Set(null, new[] { 0.8f });
                ExpectActive(0.5f, false, "missing start buffer");
                buffers.Set(new[] { 0.2f }, null);
                ExpectActive(0.5f, false, "missing end buffer");

                buffers.Set(new[] { 0.2f }, new[] { 0.8f });
                buffers.DisposeOwnedBuffers();
                ExpectActive(0.5f, false, "disposed owner buffers");

                buffers.Set(new[] { 0.1f }, new[] { 0.2f, 0.9f });
                ExpectActive(0.15f, true, "valid matched prefix with extra end entry");
                ExpectActive(0.5f, false, "unmatched end entry is ignored");
                buffers.Set(new[] { 0.1f, 0.4f }, new[] { 0.2f });
                ExpectActive(0.15f, true, "valid matched prefix with extra start entry");
                ExpectActive(0.5f, false, "unmatched start entry is ignored");
            }
        }

        [Test]
        private void InvalidAndOvernightWindowsPreserveExistingSemantics()
        {
            using (var buffers = new EventBufferScope())
            {
                buffers.Set(new[] { 0.2f }, new[] { 0.8f });
                ExpectActive(float.NaN, false, "NaN current time");
                buffers.Set(new[] { float.NaN, 0.3f }, new[] { 0.9f, float.NaN });
                ExpectActive(0.5f, false, "NaN event boundaries");

                buffers.Set(new[] { 0.9f }, new[] { 0.1f });
                ExpectActive(0.95f, false, "reversed window is not newly wrapped");
                ExpectActive(0.05f, false, "reversed window after midnight is not newly wrapped");

                buffers.Set(new[] { 0.9f }, new[] { 1.1f });
                ExpectActive(0.95f, true, "unwrapped event before midnight");
                ExpectActive(1f, true, "unwrapped event at midnight");
                ExpectActive(1.05f, true, "input is not newly clamped or normalized");
                ExpectActive(0.05f, false, "unwrapped event does not acquire next-day behavior");
            }
        }

        [Test]
        private void NativeArrayAliasRetainsPointerMetadataAfterOwnerDisposal()
        {
            using (var buffers = new EventBufferScope())
            {
                var owner = new NativeArray<float>(1, Allocator.Persistent);
                NativeArray<float> alias = owner;
                try
                {
                    owner.Dispose();
                    Check(!owner.IsCreated, "Disposed owner should no longer be created.");
                    Check(alias.IsCreated,
                        "A copied NativeArray should retain its pointer metadata after the owner is disposed.");
                    // Deliberately never read from or dispose the alias: it refers to freed memory.
                }
                finally
                {
                    if (owner.IsCreated)
                        owner.Dispose();
                    alias = default;
                }
            }
        }

        [Test]
        private void PendingJobUsesSnapshotAfterOwnerBuffersAreReplaced()
        {
            using (var buffers = new EventBufferScope())
            {
                // Cover both captured values and several replacement lengths.
                for (int iteration = 0; iteration < 16; iteration++)
                {
                    bool expected = (iteration & 1) == 0;
                    buffers.Set(new[] { 0.25f }, new[] { 0.75f });
                    bool snapshot = SpecialEventSystem.IsEventActive(expected ? 0.5f : 0.9f);
                    Check(snapshot == expected, "Initial event snapshot disagrees with the test window.");

                    var result = new NativeArray<int>(1, Allocator.Persistent);
                    JobHandle pending = default;
                    Volatile.Write(ref s_ReleaseGate, 0);
                    try
                    {
                        JobHandle gate = new PendingGateJob().Schedule();
                        pending = new SnapshotConsumerJob { Active = snapshot, Result = result }.Schedule(gate);
                        JobHandle.ScheduleBatchedJobs();
                        Check(!pending.IsCompleted, "Snapshot job must still be pending before owner mutation.");

                        int count = iteration % 5;
                        var starts = new float[count];
                        var ends = new float[count];
                        for (int i = 0; i < count; i++)
                        {
                            starts[i] = 0.8f;
                            ends[i] = 0.9f;
                        }
                        buffers.Set(starts, ends);
                        buffers.DisposeOwnedBuffers();
                        Check(!pending.IsCompleted, "Snapshot job must remain pending through owner disposal.");

                        Volatile.Write(ref s_ReleaseGate, 1);
                        pending.Complete();
                        Check(result[0] == (expected ? 1 : 0),
                            "Pending job lost its captured event state after event-buffer replacement/disposal.");
                    }
                    finally
                    {
                        // Release even on an assertion failure; never leave a worker waiting for the test.
                        Volatile.Write(ref s_ReleaseGate, 1);
                        pending.Complete();
                        result.Dispose();
                    }
                }
            }
        }

        [Test]
        private void ProductionJobsContainNoEventNativeArrays()
        {
            using (var buffers = new EventBufferScope())
            {
                Type citizenJob = GetJobType(typeof(Time2WorkCitizenBehaviorSystem), "CitizenAITickJob");
                AssertNoEventArrays(citizenJob);
                AssertNoEventArrays(GetJobType(typeof(CitizenScheduleSystem), "AllCitizenScheduleJob"));
                AssertNoEventArrays(GetJobType(typeof(CitizenScheduleSystem), "NewCitizenScheduleJob"));

                FieldInfo snapshot = citizenJob.GetField("m_SpecialEventActive",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Check(snapshot != null && snapshot.FieldType == typeof(bool),
                    "Production citizen job must receive the event-active boolean snapshot.");

                MethodInfo helper = null;
                bool compatibilityOverloadFound = false;
                foreach (MethodInfo candidate in typeof(CitizenScheduleHelper).GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (candidate.Name != "CalculateScheduleForCitizen")
                        continue;
                    int count = candidate.GetParameters().Length;
                    if (count == 37)
                        helper = candidate;
                    else if (count == 39)
                        compatibilityOverloadFound = true;
                }
                Check(helper != null, "The 37-parameter snapshot-safe production schedule helper was not found.");
                Check(compatibilityOverloadFound, "The original 39-parameter schedule compatibility overload was not found.");
                foreach (ParameterInfo parameter in helper.GetParameters())
                {
                    Check(parameter.ParameterType != typeof(NativeArray<float>),
                        "Schedule helper still receives a native event array: " + parameter.Name);
                }
            }
        }

        private static Type GetJobType(Type systemType, string name)
        {
            Type type = systemType.GetNestedType(name, BindingFlags.Public | BindingFlags.NonPublic);
            Check(type != null, "Production job was not found: " + systemType.FullName + "." + name);
            return type;
        }

        private static void AssertNoEventArrays(Type jobType)
        {
            foreach (FieldInfo field in jobType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                Check(field.FieldType != typeof(NativeArray<float>),
                    "Production job retains a native event array: " + jobType.FullName + "." + field.Name);
            }
        }

        private static void ExpectActive(float time, bool expected, string reason)
        {
            bool actual = SpecialEventSystem.IsEventActive(time);
            Check(actual == expected,
                "Event snapshot mismatch (" + reason + "): time=" + time + ", expected=" + expected + ", actual=" + actual);
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        // Managed-only gate: intentionally not Burst-compiled. It avoids a timing-dependent
        // sleep assertion while bounding the worker wait if the test is externally interrupted.
        private struct PendingGateJob : IJob
        {
            public void Execute()
            {
                int started = Environment.TickCount;
                while (Volatile.Read(ref s_ReleaseGate) == 0 && unchecked((uint)(Environment.TickCount - started)) < 10000u)
                    Thread.Sleep(1);
            }
        }

        [Unity.Burst.BurstCompile]
        private struct SnapshotConsumerJob : IJob
        {
            public bool Active;
            public NativeArray<int> Result;

            public void Execute()
            {
                Result[0] = Active ? 1 : 0;
            }
        }

        private sealed class EventBufferScope : IDisposable
        {
            private readonly NativeArray<float> _originalStart = SpecialEventSystem.startTime;
            private readonly NativeArray<float> _originalEnd = SpecialEventSystem.endTime;
            private readonly int _originalCount = SpecialEventSystem.numberEvents;
            private NativeArray<float> _ownedStart;
            private NativeArray<float> _ownedEnd;

            public EventBufferScope()
            {
                SpecialEventSystem.startTime = default;
                SpecialEventSystem.endTime = default;
                SpecialEventSystem.numberEvents = 0;
            }

            public void Set(float[] starts, float[] ends)
            {
                DisposeOwnedBuffers();
                if (starts != null)
                    _ownedStart = new NativeArray<float>(starts, Allocator.Persistent);
                if (ends != null)
                    _ownedEnd = new NativeArray<float>(ends, Allocator.Persistent);
                SpecialEventSystem.startTime = _ownedStart;
                SpecialEventSystem.endTime = _ownedEnd;
                SpecialEventSystem.numberEvents = starts == null ? 0 : starts.Length;
            }

            public void DisposeOwnedBuffers()
            {
                // Clear the public aliases before freeing the allocations owned by this scope.
                SpecialEventSystem.startTime = default;
                SpecialEventSystem.endTime = default;
                SpecialEventSystem.numberEvents = 0;
                if (_ownedStart.IsCreated)
                    _ownedStart.Dispose();
                if (_ownedEnd.IsCreated)
                    _ownedEnd.Dispose();
            }

            public void Dispose()
            {
                try
                {
                    DisposeOwnedBuffers();
                }
                finally
                {
                    // Borrowed original buffers belong to the production system, never this test.
                    SpecialEventSystem.startTime = _originalStart;
                    SpecialEventSystem.endTime = _originalEnd;
                    SpecialEventSystem.numberEvents = _originalCount;
                }
            }
        }
    }
}
#endif
