using System.Reflection;
using System.Reflection.Emit;
using Time2Work.Utils;

int checks = 0;
void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); checks++; }
long Key(int index, int version) => ((long)version << 32) | (uint)index;
const long hour = TimeSpan.TicksPerHour;
for (int mask = 0; mask < 64; mask++)
{
    bool activeVisit = (mask & 1) != 0, area = (mask & 2) != 0, arrived = (mask & 4) != 0;
    bool venue = (mask & 8) != 0, moving = (mask & 16) != 0, queued = (mask & 32) != 0;
    Check(OrphanLeisurePolicy.CanRecover(true, queued ? 1 : 0, activeVisit, area, arrived, venue, moving) == (mask == 0),
        "Every combination of active visit, park, arrival, event, migration and ANY queued trip is protected");
}
Check(!OrphanLeisurePolicy.CanRecover(false, 0, false, false, false, false, false), "Invalid building is protected");
Check(!OrphanLeisurePolicy.CanRecover(true, -1, false, false, false, false, false), "Unknown/invalid queue length is not an empty queue");
var tracker = new OrphanLeisureTracker();
long citizen = Key(11, 1), building = Key(22, 1);
tracker.BeginSample(0);
Check(!tracker.Observe(citizen, building), "First orphan observation is never enough");
Check(!tracker.Observe(citizen, building) && tracker.Count == 1, "Same-sample duplicates cannot count as persistence");
tracker.BeginSample(hour);
Check(tracker.Observe(citizen, building), "Same identity/building across a complete hour can recover");
Check(!tracker.Observe(citizen, building), "At most one recovery per citizen per sample");
tracker.BeginSample(2 * hour);
Check(!tracker.Observe(citizen, building), "A fresh activity cannot inherit persistence from an already recovered activity");
tracker.Reset(); tracker.BeginSample(hour - 1);
Check(!tracker.Observe(citizen, building), "Late first observation begins a new timer");
tracker.BeginSample(hour);
Check(!tracker.Observe(citizen, building), "Crossing an hour boundary by one tick is not one hour of persistence");
tracker.BeginSample(2 * hour);
Check(tracker.Observe(citizen, building), "The following hourly sample spans enough actual simulation time");
tracker.Reset(); tracker.BeginSample(0); tracker.Observe(citizen, building);
tracker.BeginSample(hour);
Check(!tracker.Observe(Key(11, 2), building), "Reused citizen index with another version is a new identity");
tracker.BeginSample(2 * hour);
Check(!tracker.Observe(Key(11, 2), Key(22, 2)), "Reused building index with another version resets persistence");
tracker.Reset(); tracker.BeginSample(0); tracker.Observe(citizen, building);
tracker.BeginSample(2 * hour);
Check(!tracker.Observe(citizen, building), "Skipped observations cannot prove continued orphan status");
tracker.BeginSample(hour);
Check(!tracker.Observe(citizen, building), "Clock rewind resets observations");
tracker.Reset(); tracker.BeginSample(0); tracker.Observe(citizen, building);
tracker.BeginSample(hour); // Citizen is protected/absent: do not Observe it.
tracker.BeginSample(2 * hour);
Check(!tracker.Observe(citizen, building), "An intervening protected or absent sample resets persistence");
tracker.Reset(); tracker.BeginSample(0);
bool noPrematureRecovery = true;
for (int i = 0; i < 10000; i++) noPrematureRecovery &= !tracker.Observe(Key(i, 1), building);
Check(noPrematureRecovery, "Ten thousand first observations cannot recover even under capacity pressure");
Check(tracker.Count == OrphanLeisureTracker.Capacity, "Ten thousand candidates cannot grow storage beyond 256");
tracker.BeginSample(hour);
int ready = 0;
for (int i = 0; i < 10000; i++) if (tracker.Observe(Key(i, 1), building)) ready++;
Check(ready == OrphanLeisureTracker.Capacity, "Structural recovery batch is capped at 256 citizens per hour");
tracker.Reset(); Check(tracker.Count == 0, "City/load reset releases observations");

if (args.Length != 1) throw new ArgumentException("Pass the installed Time2Work.dll path.");
const string managed = @"C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II\Cities2_Data\Managed";
AppDomain.CurrentDomain.AssemblyResolve += (_, e) => {
    string p = Path.Combine(managed, new AssemblyName(e.Name).Name + ".dll");
    return File.Exists(p) ? Assembly.LoadFrom(p) : null;
};
var mod = Assembly.LoadFrom(Path.GetFullPath(args[0]));
const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
var system = mod.GetType("Time2Work.Systems.OrphanLeisureRecoverySystem", true);
Check(!system.CustomAttributes.Any(a => a.AttributeType.Name == "BurstCompileAttribute"), "Recovery remains managed");
Check(!system.GetFields(flags).Any(f => f.FieldType.FullName.StartsWith("Unity.Collections.Native")), "No native allocation is retained by the system");
var create = Il.Read(system.GetMethod("OnCreate", flags));
var excluded = create.Where(i => i.Member is MethodInfo m && m.Name == "Exclude").Select(i => ((MethodInfo)i.Member).GetGenericArguments()[0]).ToArray();
string[] required = { "Deleted", "Temp", "CurrentTransport", "Leisure", "Shopper", "SocialTripData", "SocialLeisureOpportunity", "AttendingMeeting", "EngagedInActivity", "ResourceBuyer", "HealthProblem", "HospitalStay", "Target", "PathOwner", "PathInformation", "PathElement", "PathfindUpdated" };
foreach (string name in required) Check(excluded.Any(t => t.Name == name), "Native query excludes active/pending context: " + name);
Check(excluded.All(t => !t.GetInterfaces().Any(i => i.Name == "IEnableableComponent")), "Chunk iteration does not ignore an enableable query mask");
var update = Il.Read(system.GetMethod("OnUpdate", flags));
int completed = update.FindIndex(i => i.Member is MethodInfo m && m.Name == "Complete" && m.DeclaringType.FullName == "Unity.Jobs.JobHandle");
int lastReader = -1;
for (int i = 1; i < update.Count; i++)
    if (update[i].Member is MethodInfo m && (m.Name == "GetComponentLookup" || m.Name == "GetComponentTypeHandle" || m.Name == "GetBufferTypeHandle"))
    { Check(update[i - 1].Code == OpCodes.Ldc_I4_1, "Every component/buffer reader is read-only"); lastReader = i; }
Check(completed > lastReader, "Optional readers register before completing producers");
var removes = update.Where(i => i.Member is MethodInfo m && m.DeclaringType.FullName == "Unity.Entities.EntityManager" && m.Name == "RemoveComponent").ToArray();
Check(removes.Length == 1 && ((MethodInfo)removes[0].Member).GetGenericArguments()[0].Name == "TravelPurpose", "Only TravelPurpose can be structurally removed");
int removeIndex = update.FindIndex(i => i.Member == removes[0].Member);
bool IsChunkArray(Type type) => type.IsGenericType && type.GetGenericTypeDefinition().FullName == "Unity.Collections.NativeArray`1" &&
    type.GetGenericArguments()[0].Name == "ArchetypeChunk";
int disposedChunks = Enumerable.Range(0, update.Count).FirstOrDefault(i => update[i].Member is MethodInfo m && m.Name == "Dispose" &&
    (IsChunkArray(m.DeclaringType) || i > 0 && update[i - 1].Code == OpCodes.Constrained && update[i - 1].Member is Type t && IsChunkArray(t)), -1);
if (disposedChunks < 0 || removeIndex <= disposedChunks)
    Console.WriteLine(string.Join("\n", update.Select((ins, index) => (ins, index)).Where(p => p.ins.Member is MethodInfo m && (m.Name == "Dispose" || m.Name == "RemoveComponent"))
        .Select(p => $"IL item {p.index}: {p.ins.Member}; preceding={update[p.index - 1].Code} {update[p.index - 1].Member}")));
Check(disposedChunks >= 0 && removeIndex > disposedChunks, "ECS chunk views are disposed before the structural batch");
Check(!update.Skip(removeIndex + 1).Any(i => i.Member is MethodInfo m &&
    (m.DeclaringType.FullName.StartsWith("Unity.Entities.ComponentLookup") || m.DeclaringType.FullName.StartsWith("Unity.Entities.BufferLookup"))),
    "No cached component/buffer lookup is used after structural change");
Check(!update.Any(i => i.Member is MethodInfo m && m.DeclaringType.FullName == "Unity.Entities.EntityManager" &&
    (m.Name.StartsWith("Set") || m.Name.StartsWith("Add") || m.Name.StartsWith("Create") || m.Name.StartsWith("Destroy"))), "No new arrival, visitor, trip or entity state is fabricated");
Check(Il.Read(system.GetMethod("OnGamePreload", flags)).Any(i => i.Member is MethodInfo m && m.Name == "Reset"), "Loading a city resets recovery observations");
var load = Il.Read(mod.GetType("Time2Work.Mod", true).GetMethod("OnLoad", flags));
Check(load.Any(i => i.Member is MethodInfo m && m.Name == "UpdateBefore" && m.IsGenericMethod &&
    m.GetGenericArguments().Length == 2 && m.GetGenericArguments()[0] == system && m.GetGenericArguments()[1].Name == "Time2WorkCitizenBehaviorSystem"),
    "Recovery registers before citizen behavior in the simulation phase");
Console.WriteLine($"PASS {checks} orphan recovery policy, bounded persistence and compiled ECS safety contracts. No game/world/jobs executed.");
