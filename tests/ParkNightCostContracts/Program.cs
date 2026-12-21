using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length < 1) throw new ArgumentException("Pass the final post-processed Time2Work.dll, followed optionally by installed Managed directory.");
string managed = args.Length > 1 ? args[1] : @"C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II\Cities2_Data\Managed";
using var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(managed); resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args[0])));
var options = new ReaderParameters { AssemblyResolver = resolver };
using var mod = AssemblyDefinition.ReadAssembly(args[0], options);
using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Game.dll"), options);
using var entities = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Unity.Entities.dll"), options);
using var collections = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Unity.Collections.dll"), options);
using var core = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "UnityEngine.CoreModule.dll"), options);
int checks = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
IEnumerable<TypeDefinition> Types(ModuleDefinition module) => module.Types.SelectMany(Flatten);
IEnumerable<TypeDefinition> Flatten(TypeDefinition type) => new[] { type }.Concat(type.NestedTypes.SelectMany(Flatten));
TypeDefinition ModType(string name) => Types(mod.MainModule).Single(type => type.FullName == name);
TypeDefinition GameType(string name) => Types(game.MainModule).Single(type => type.FullName == name);
MethodDefinition Method(TypeDefinition type, string name) => type.Methods.Single(method => method.Name == name);
IEnumerable<MethodReference> Calls(MethodDefinition method) => method.HasBody
    ? method.Body.Instructions.Where(i => i.OpCode.Code == Code.Call || i.OpCode.Code == Code.Callvirt || i.OpCode.Code == Code.Newobj)
        .Select(i => i.Operand).OfType<MethodReference>() : Enumerable.Empty<MethodReference>();
bool CallsNamed(MethodDefinition method, string name) => Calls(method).Any(call => call.Name == name);
IEnumerable<FieldReference> GameWrites(MethodDefinition method) => method.Body.Instructions
    .Where(i => i.OpCode.Code == Code.Stfld || i.OpCode.Code == Code.Stsfld).Select(i => i.Operand)
    .OfType<FieldReference>().Where(field => field.DeclaringType.FullName.StartsWith("Game."));
bool ReadOnly(FieldDefinition field) => field.CustomAttributes.Any(a => a.AttributeType.FullName == "Unity.Collections.ReadOnlyAttribute");
bool GenericType(TypeReference type, string element, string argument) => type is GenericInstanceType generic &&
    generic.ElementType.FullName == element && generic.GenericArguments.Any(a => a.FullName == argument);
bool Constant(Instruction i, int n) => i.OpCode.Code switch
{
    Code.Ldc_I4 => (int)i.Operand == n,
    Code.Ldc_I4_S => Convert.ToInt32(i.Operand) == n,
    Code.Ldc_I4_0 => n == 0, Code.Ldc_I4_1 => n == 1, Code.Ldc_I4_2 => n == 2,
    Code.Ldc_I4_3 => n == 3, Code.Ldc_I4_4 => n == 4, Code.Ldc_I4_5 => n == 5,
    Code.Ldc_I4_6 => n == 6, Code.Ldc_I4_7 => n == 7, Code.Ldc_I4_8 => n == 8,
    _ => false
};

var collection = ModType("Time2Work.Systems.ParkNightCostCollectionSystem");
var collectionJob = collection.NestedTypes.Single(type => type.Name.StartsWith("RemovePark") && type.Name.EndsWith("CostsJob"));
var collectionUpdate = Method(collection, "OnUpdate");
var collectionExecute = Method(collectionJob, "Execute");
Check(Calls(collectionUpdate).Any(call => call is GenericInstanceMethod generic && generic.Name == "Schedule" &&
    generic.GenericArguments.Any(type => type.FullName == collectionJob.FullName)), "Shared collected-upkeep buffers use a single scheduled writer");
Check(!CallsNamed(collectionUpdate, "ScheduleParallel"), "Park monetary collection is not parallelized across shared service totals");
Check(CallsNamed(collectionUpdate, "get_Dependency") && CallsNamed(collectionUpdate, "set_Dependency") &&
    CallsNamed(collectionUpdate, "AddArrayReader") && CallsNamed(collectionUpdate, "AddPrefabsReader"),
    "Park collection publishes native array/resource/component dependencies");
Check(CallsNamed(collectionUpdate, "ShouldWaive") && CallsNamed(collectionUpdate, "get_Enabled"),
    "Collection checks nighttime policy and the enabled native collector");
var onCreateCalls = Calls(Method(collection, "OnCreate")).OfType<GenericInstanceMethod>().ToArray();
Check(new[] { "Game.Common.Deleted", "Game.Tools.Temp", "Game.Buildings.ServiceUpgrade" }.All(name =>
    onCreateCalls.Any(call => call.Name == "Exclude" && call.GenericArguments.Single().FullName == name)),
    "Collection excludes deleted/temporary entities and separately charged service upgrades");
Check(collectionJob.Fields.Where(field => field.FieldType is GenericInstanceType generic &&
    (generic.ElementType.Name.StartsWith("ComponentLookup") || generic.ElementType.Name.StartsWith("BufferLookup") ||
     generic.ElementType.Name.StartsWith("DynamicBuffer") || generic.ElementType.Name.StartsWith("ComponentTypeHandle")))
    .All(field => field.Name == "CollectedUpkeeps" ? !ReadOnly(field) : ReadOnly(field)),
    "Only collected upkeep is writable among collection job component/buffer inputs");
Check(collectionJob.Fields.Any(field => GenericType(field.FieldType, "Unity.Entities.BufferLookup`1", "Game.Simulation.CollectedCityServiceUpkeepData") && !ReadOnly(field)),
    "Collection targets the native collected city-service upkeep buffer");
Check(GameWrites(collectionExecute).Select(field => field.FullName).Distinct().OrderBy(name => name).SequenceEqual(
    new[] { "System.Int32 Game.Simulation.CollectedCityServiceUpkeepData::m_Cost", "System.Int32 Game.Simulation.CollectedCityServiceUpkeepData::m_FullCost" }.OrderBy(name => name)),
    "Park collection writes only monetary cost fields, preserving quantities and operation");
Check(CallsNamed(collectionExecute, "GetUpkeepWithUsageScale") && CallsNamed(collectionExecute, "GetUpkeepOfEmployeeWage"),
    "Park money relief uses native upgrade/usage and staff cost helpers");
var nativeLists = Calls(collectionExecute).Where(call => call.DeclaringType.FullName.StartsWith("Unity.Collections.NativeList`1")).ToArray();
Check(nativeLists.Count(call => call.Name == ".ctor") == 1 && nativeLists.Count(call => call.Name == "Dispose") == 1,
    "One temporary upkeep list per chunk is explicitly disposed");
int tempAllocator = Convert.ToInt32(core.MainModule.GetType("Unity.Collections.Allocator").Fields.Single(field => field.Name == "Temp").Constant);
Check(collectionExecute.Body.Instructions.Where(i => i.Operand is MethodReference call && call.Name == ".ctor" &&
    call.DeclaringType.FullName.StartsWith("Unity.Collections.NativeList`1")).All(i => Constant(i.Previous, tempAllocator) ||
    i.Previous.Operand is MethodReference conversion && conversion.Name == "op_Implicit" && Constant(i.Previous.Previous, tempAllocator)),
    "Chunk scratch list uses Allocator.Temp, not a persistent allocation");
Check(!collection.Fields.Any(field => field.FieldType.FullName.StartsWith("Unity.Collections.Native")),
    "Collection system retains no persistent native containers");

var discount = ModType("Time2Work.Patches.NightServiceBudgetAdjustment");
var apply = Method(discount, "Apply");
var applyCalls = Calls(apply).Select(call => call.Name).ToArray();
Check(Array.IndexOf(applyCalls, "GetExpenseArray") >= 0 && Array.IndexOf(applyCalls, "Schedule") > Array.IndexOf(applyCalls, "GetExpenseArray") &&
    Array.IndexOf(applyCalls, "AddArrayReader") > Array.IndexOf(applyCalls, "Schedule"),
    "General discount chains to the fresh native expense writer and republishes its job dependency");
Check(!GameWrites(apply).Any() && !CallsNamed(apply, "SetValue") && !CallsNamed(apply, "Complete"),
    "General adjustment schedules safely without reflective field writes or blocking completion");
var budget = GameType("Game.Simulation.CityServiceBudgetSystem");
var expenseGetter = Method(budget, "GetExpenseArray");
Check(expenseGetter.Body.Instructions.Any(i => i.Operand is FieldReference field && field.Name == "m_TempArrayDeps") &&
    expenseGetter.Body.Instructions.Any(i => i.Operand is FieldReference field && field.Name == "m_ExpensesTemp"),
    "Installed expense API returns the native cash array with its producer dependency");
var nativeBudgetApply = Method(GameType("Game.Simulation.BudgetApplySystem"), "OnUpdate");
Check(CallsNamed(nativeBudgetApply, "GetExpenseArray") && CallsNamed(nativeBudgetApply, "CombineDependencies") &&
    CallsNamed(nativeBudgetApply, "AddArrayReader"), "Actual city cash application observes the adjusted array dependency");
Check(CallsNamed(Method(budget, "OnUpdate"), "Complete"), "Native budget update waits before consuming/replacing collected totals");

var landPatch = ModType("Time2Work.Patches.ParkNightLandCollectionPatch");
var landExecute = Method(landPatch.NestedTypes.Single(type => type.Name == "ReduceLandCostJob"), "Execute");
Check(GameWrites(landExecute).Select(field => field.FullName).Distinct().SequenceEqual(
    new[] { "System.Int32 Game.Areas.LeisureDistrictEconomy::m_LandValueUpkeep" }),
    "District adjustment writes only land upkeep, preserving all progression and visitor fields");
Check(landPatch.Fields.All(field => field.IsStatic && field.IsInitOnly), "Private district-query and dependency accessors are cached once");
var district = GameType("Game.Simulation.DistrictUpkeepSystem");
Check(district.Fields.Any(field => field.Name == "m_LeisureDistrictQuery" && field.FieldType.FullName == "Unity.Entities.EntityQuery"),
    "Installed private district query has the exact cached accessor type");
var dependencyProperty = entities.MainModule.GetType("Unity.Entities.SystemBase").Properties.Single(property => property.Name == "Dependency");
Check(dependencyProperty.PropertyType.FullName == "Unity.Jobs.JobHandle" && dependencyProperty.GetMethod != null && dependencyProperty.SetMethod != null,
    "Installed ECS dependency property supports cached getter/setter delegates");
var nativeLandExecute = Method(district.NestedTypes.Single(type => type.Name == "LeisureDistrictUpkeepJob"), "Execute");
Check(CallsNamed(nativeLandExecute, "CalculateLandValueUpkeep") && GameWrites(nativeLandExecute).Any(field => field.Name == "m_LandValueUpkeep"),
    "Native district writer recomputes raw land upkeep before the appended reduction");

var patchNames = new[] { "ParkNightBuildingForecastPatch", "ParkNightLandForecastPatch", "ParkNightLandCollectionPatch", "ParkVisitorNotificationsPatch" };
foreach (string name in patchNames)
{
    var patch = ModType("Time2Work.Patches." + name);
    var attribute = patch.CustomAttributes.Single(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch");
    var targetType = (TypeReference)attribute.ConstructorArguments[0].Value;
    string targetName = (string)attribute.ConstructorArguments[1].Value;
    var target = GameType(targetType.FullName).Methods.Single(method => method.Name == targetName);
    var postfix = Method(patch, "Postfix");
    Check(postfix.IsStatic && postfix.ReturnType.MetadataType == MetadataType.Void && target.HasBody,
        "Compiled Harmony target is callable: " + name);
    foreach (var parameter in postfix.Parameters.Where(parameter => !parameter.Name.StartsWith("__")))
        Check(target.Parameters.Any(original => original.Name == parameter.Name && original.ParameterType.FullName == parameter.ParameterType.FullName),
            "Harmony named argument matches installed signature: " + name + "." + parameter.Name);
}
var setting = ModType("Time2Work.Setting");
Check(setting.Methods.Where(method => method.Name == ".ctor").SelectMany(method => method.Body.Instructions).Any(i =>
    i.OpCode.Code == Code.Stfld && i.Operand is FieldReference field && field.Name == "<park_expenses_night_reduction>k__BackingField" && Constant(i.Previous, 100)),
    "Actual compiled settings constructor defaults park relief to 100 percent");
Check(setting.Methods.Where(method => method.HasBody).SelectMany(method => method.Body.Instructions).Any(i =>
    i.Operand is MethodReference call && call.Name == "set_park_expenses_night_reduction" && Constant(i.Previous, 100)),
    "Actual compiled settings preset/reset path restores 100 percent park relief");
var changeMethods = new[] { collectionExecute, landExecute, apply }.Concat(
    patchNames.Select(name => Method(ModType("Time2Work.Patches." + name), "Postfix")));
Check(changeMethods.SelectMany(Calls).All(call => call.Name != "SetServiceBudget" && call.Name != "SetComponentData" &&
    call.Name != "SetComponentEnabled" && call.Name != "SetSharedComponent"),
    "Night-cost paths do not change service budgets, shared prefabs, park enablement or citizen state");
int phase(string name) => Convert.ToInt32(game.MainModule.GetType("Game.SystemUpdatePhase").Fields.Single(field => field.Name == name).Constant);
bool Registration(IEnumerable<MethodDefinition> methods, string target, string anchor, int expectedPhase) => methods
    .Where(method => method.HasBody).SelectMany(method => method.Body.Instructions).Any(i =>
    i.Operand is GenericInstanceMethod call && call.DeclaringType.FullName == "Game.UpdateSystem" &&
    call.GenericArguments[0].FullName == target && (anchor == null || call.Name == "UpdateAfter" &&
    call.GenericArguments.Count == 2 && call.GenericArguments[1].FullName == anchor) && Constant(i.Previous, expectedPhase));
var registrations = new[] { Method(ModType("Time2Work.Mod"), "OnLoad") };
var nativeOrder = GameType("Game.Common.SystemOrder").Methods;
Check(Registration(registrations, collection.FullName, budget.FullName, phase("ModificationEnd")) &&
    Registration(nativeOrder, budget.FullName, null, phase("ModificationEnd")),
    "Park operating-cost collector runs after an actual native budget anchor in ModificationEnd");
var boundary = ModType("Time2Work.Systems.ParkNightLandBoundarySystem");
Check(Registration(registrations, boundary.FullName, district.FullName, phase("GameSimulation")) &&
    Registration(nativeOrder, district.FullName, null, phase("GameSimulation")),
    "Boundary refresher runs after an actual district-upkeep anchor in GameSimulation");
Check(boundary.CustomAttributes.Any(attribute => attribute.AttributeType.Name == "DisableAutoCreationAttribute") &&
    Calls(Method(boundary, "OnUpdate")).Count(call => call.Name == "Update") == 2 &&
    Calls(Method(boundary, "Restore")).Count(call => call.Name == "Update") == 2,
    "Boundary and restore paths explicitly refresh both native owners without automatic creation");
var disposalCalls = Calls(Method(ModType("Time2Work.Mod"), "OnDispose")).ToArray();
Check(Array.FindIndex(disposalCalls, call => call.Name == "UnpatchAll") >= 0 &&
    Array.FindIndex(disposalCalls, call => call.Name == "Restore" && call.DeclaringType.FullName == boundary.FullName) >
    Array.FindIndex(disposalCalls, call => call.Name == "UnpatchAll"),
    "Teardown restores raw land and forecasts after RT's patches are removed");
Check(CallsNamed(collectionUpdate, "get_DistrictFactor") &&
    CallsNamed(Method(ModType("Time2Work.Patches.ParkNightBuildingForecastPatch"), "Postfix"), "get_DistrictFactor") &&
    CallsNamed(Method(boundary, "OnUpdate"), "get_DistrictFactor"),
    "Operating charges, forecasts and boundary refresh share the district time policy");
Check(CallsNamed(Method(landPatch, "Postfix"), "LandFactor") &&
    CallsNamed(Method(ModType("Time2Work.Patches.ParkNightLandForecastPatch"), "Postfix"), "LandFactor"),
    "Land billing and UI share the same combined district factor");
Check(collectionExecute.Body.Instructions.Where(i => i.OpCode.Code == Code.Ldfld).Select(i => i.Operand)
    .OfType<FieldReference>().Select(field => field.Name).Intersect(new[]{"Removal","DistrictRemoval"}).Count() == 2,
    "Collection keeps separate rates for ordinary parks and district parks");
Console.WriteLine($"PASS: {checks} final ILPP-processed mod/installed-game metadata and job-contract checks; no mod/game assembly was executed.");
