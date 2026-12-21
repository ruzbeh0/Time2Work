using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 2) throw new ArgumentException("Pass the built Time2Work.dll and installed Game.dll paths.");
using var mod = AssemblyDefinition.ReadAssembly(args[0]);
using var game = AssemblyDefinition.ReadAssembly(args[1]);
int checks = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }

int Constant(Instruction instruction) => instruction.OpCode.Code switch
{
    Code.Ldc_I4 => (int)instruction.Operand,
    Code.Ldc_I4_S => (sbyte)instruction.Operand,
    Code.Ldc_I4_0 => 0,
    Code.Ldc_I4_1 => 1,
    Code.Ldc_I4_2 => 2,
    Code.Ldc_I4_3 => 3,
    Code.Ldc_I4_4 => 4,
    Code.Ldc_I4_5 => 5,
    Code.Ldc_I4_6 => 6,
    Code.Ldc_I4_7 => 7,
    Code.Ldc_I4_8 => 8,
    _ => throw new Exception("Unrecognized phase argument: " + instruction)
};
IEnumerable<(GenericInstanceMethod Method, int Phase, int Index)> Registrations(MethodDefinition method) =>
    method.Body.Instructions.Select((instruction, index) => (instruction, index))
        .Where(x => x.instruction.Operand is GenericInstanceMethod call && call.DeclaringType.FullName == "Game.UpdateSystem" &&
            call.Name is "UpdateAt" or "UpdateBefore" or "UpdateAfter")
        .Select(x => ((GenericInstanceMethod)x.instruction.Operand, Constant(x.instruction.Previous), x.index));

int simulation = Convert.ToInt32(game.MainModule.GetType("Game.SystemUpdatePhase").Fields.Single(f => f.Name == "GameSimulation").Constant);
const string consumer = "Game.Simulation.AreaVisitorEventSystem";
var nativeOrder = game.MainModule.GetType("Game.Common.SystemOrder").Methods.Where(m => m.HasBody)
    .SelectMany(Registrations).ToArray();
Check(nativeOrder.Any(r => r.Method.GenericArguments[0].FullName == consumer && r.Phase == simulation),
    "The installed game must register the consumer anchor in GameSimulation.");
var registrations = Registrations(mod.MainModule.GetType("Time2Work.Mod").Methods.Single(m => m.Name == "OnLoad")).ToArray();

const string cooldown = "Game.Citizens.LeisureSeekerCooldown";
Check(game.MainModule.GetType("Game.Prefabs.CitizenPrefab").Methods.Where(m => m.HasBody)
    .SelectMany(m => m.Body.Instructions).Any(i => i.Operand is GenericInstanceMethod call &&
        call.Name == "ReadWrite" && call.GenericArguments.Any(t => t.FullName == cooldown)),
    "The installed game gives citizens a permanent leisure cooldown component.");
Check(!mod.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
    .SelectMany(m => m.Body.Instructions).Any(i => i.Operand is GenericInstanceMethod call &&
        call.Name == "RemoveComponent" && call.GenericArguments.Any(t => t.FullName == cooldown)),
    "RT must clear the cooldown value without removing the permanent component.");

// Discover native event producers without requiring diagnostic wrappers.
var producers = mod.MainModule.Types.Where(t => t.Methods.Where(m => m.HasBody).Any(m => m.Body.Instructions.Any(i =>
    i.Operand is MethodReference call && call.DeclaringType.FullName == consumer && call.Name == "GetEventWriter"))).ToArray();
Check(producers.Length >= 4, "Expected the citizen, leisure, social and mortality producers.");
Check(!mod.MainModule.GetTypes().Any(t => t.Namespace == "Time2Work.Diagnostics"),
    "Temporary leisure observers, trace queues and trace jobs must not ship.");
Check(!mod.MainModule.GetTypes().Any(t => t.Name == "LeisureDiagnosticsPatches"),
    "Temporary command-buffer playback hooks must not ship.");
Check(!mod.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
    .SelectMany(m => m.Body.Instructions).Any(i => i.Operand is string text && text.Contains("RealisticTrips.LeisureDiagnostics.log")),
    "Temporary leisure journal messages must not ship.");
Check(!mod.MainModule.GetTypes().Any(t => t.Name is "LeisureSearchTotals" or "SearchLog") &&
    !mod.MainModule.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
        .SelectMany(m => m.Body.Instructions).Any(i => i.Operand is string text &&
            (text.Contains("LeisureSearchLog") || text.Contains("RealisticTrips.Leisure"))),
    "Release must omit the temporary leisure search tracker and its log messages.");
var clock = registrations.Single(r => r.Method.GenericArguments[0].Name == "Time2WorkTimeSystem" && r.Phase == simulation);
foreach (var producer in producers)
{
    var stages = registrations.Where(r => r.Method.GenericArguments[0].FullName == producer.FullName && r.Phase == simulation).ToArray();
    Check(stages.Length == 1, "Exactly one simulation registration for " + producer.Name);
    var stage = stages[0];
    Check(stage.Method.Name == "UpdateBefore" && stage.Method.GenericArguments.Count == 2 && stage.Method.GenericArguments[1].FullName == consumer,
        producer.Name + " must produce before vanilla consumes, before next-frame entity destruction.");
    Check(clock.Index < stage.Index, "Clock must precede " + producer.Name + ".");
}
var attendanceRegistrations = registrations.Where(r => r.Method.GenericArguments[0].Name == "WorkAttendanceSystem").ToArray();
var debugging = mod.CustomAttributes.SingleOrDefault(a => a.AttributeType.FullName == "System.Diagnostics.DebuggableAttribute");
bool debugBuild = debugging != null && debugging.ConstructorArguments.Count == 1 &&
    (Convert.ToInt32(debugging.ConstructorArguments[0].Value) & 256) != 0; // DisableOptimizations
Check(attendanceRegistrations.Length == (debugBuild ? 1 : 0),
    "Attendance observer is registered once in Debug and omitted from optimized Release builds.");
if (attendanceRegistrations.Length != 0)
{
    var attendance = attendanceRegistrations.Single();
    Check(attendance.Phase == simulation && attendance.Method.Name == "UpdateAfter" &&
        attendance.Method.GenericArguments.Count == 2 && attendance.Method.GenericArguments[1].Name == "CitizenScheduleSystem",
        "Attendance observations must follow schedule calculation in the simulation phase.");
}
var observer = mod.MainModule.GetType("Time2Work.Systems.WorkAttendanceSystem");
Check(observer.CustomAttributes.Any(a => a.AttributeType.Name == "DisableAutoCreationAttribute"),
    "Unregistered Release attendance observer cannot be created automatically.");
Check(!observer.CustomAttributes.Any(a => a.AttributeType.Name == "BurstCompileAttribute") &&
    !observer.Methods.Any(m => m.CustomAttributes.Any(a => a.AttributeType.Name == "BurstCompileAttribute")),
    "Managed attendance logging cannot be registered as a Burst entry point.");
Check(!observer.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions)
    .Any(i => i.Operand is MethodReference m && m.Name is "SetComponentData" or "AddComponent" or "RemoveComponent" or "SetComponentEnabled"),
    "The attendance observer must not alter simulation components.");
Check(mod.MainModule.GetType("Time2Work.Time2WorkWorkerSystem").Methods.Single(m => m.Name == "IsTodayWorkFromHome")
    .Body.Instructions.Any(i => i.Operand is MethodReference m && m.DeclaringType.Name == "RemoteWorkPolicy" && m.Name == "IsRemote"),
    "The deployed worker uses the tested remote-work random stream.");
Console.WriteLine($"PASS {checks} compiled leisure/attendance scheduling, read-only logging and remote-policy wiring checks against the installed game (no Unity world).");
