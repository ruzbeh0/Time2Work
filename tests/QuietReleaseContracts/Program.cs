using Mono.Cecil;
using Mono.Cecil.Cil;

if(args.Length!=4)throw new ArgumentException("quietRT testedRT quietRPF testedRPF");
int checks=0;
void Check(bool pass,string message){checks++;if(!pass)throw new Exception(message);}
IEnumerable<TypeDefinition> Types(TypeDefinition type){yield return type;foreach(var child in type.NestedTypes.SelectMany(Types))yield return child;}
IEnumerable<TypeDefinition> All(AssemblyDefinition assembly)=>assembly.MainModule.Types.SelectMany(Types);
IEnumerable<MethodReference> Calls(TypeDefinition type)=>Types(type).SelectMany(t=>t.Methods).Where(m=>m.HasBody).SelectMany(m=>m.Body.Instructions).Select(i=>i.Operand).OfType<MethodReference>();
string Body(MethodDefinition method)=>!method.HasBody?"":string.Join("|",method.Body.Instructions.Select(i=>i.OpCode.Code+":"+(i.Operand switch {
    Instruction target=>"@"+method.Body.Instructions.IndexOf(target),Instruction[] targets=>string.Join(",",targets.Select(t=>method.Body.Instructions.IndexOf(t))),
    MemberReference member=>member.FullName,_=>i.Operand?.ToString()??""})))+" locals:"+string.Join(",",method.Body.Variables.Select(v=>v.VariableType.FullName));
void SameMethod(TypeDefinition before,TypeDefinition after,string name){Check(Body(before.Methods.Single(m=>m.Name==name))==Body(after.Methods.Single(m=>m.Name==name)),"Tested method unchanged: "+after.FullName+"."+name);}
using var quiet=AssemblyDefinition.ReadAssembly(args[0]);
using var tested=AssemblyDefinition.ReadAssembly(args[1]);
var fresh=All(quiet).ToDictionary(t=>t.FullName);
var prior=All(tested).ToDictionary(t=>t.FullName);
var load=quiet.MainModule.GetType("Time2Work.Mod").Methods.Single(m=>m.Name=="OnLoad").Body.Instructions;
foreach(string name in new[]{"WorkDepartureProbeSystem","WorkJourneyProbeSystem","PersistentWorkRecoverySystem","FailedEmployerCooldownPatch","WorkDepartureProbePolicy","WorkEndRepairRecord","WorkJourneyProbeLedger","WorkJourneyWindowPolicy","FailedEmployerCooldown","PersistentWorkFailurePolicy"})
    Check(!fresh.Values.Any(t=>t.Name==name),"Temporary observer/pilot absent: "+name);
foreach(string name in new[]{"StaleLeisureWorkRecoverySystem","AbandonedWorkTripRecoverySystem"})
{
    var system=fresh.Values.Single(t=>t.Name==name);
    Check(system.CustomAttributes.Any(a=>a.AttributeType.Name=="DisableAutoCreationAttribute"),name+" cannot auto-create");
    var registrations=load.Where(i=>i.Operand is GenericInstanceMethod call&&call.GenericArguments.Any(t=>t.FullName==system.FullName)).ToArray();
    Check(registrations.Length==1&&registrations[0].Operand is GenericInstanceMethod registration&&registration.Name=="UpdateBefore"&&registration.GenericArguments[1].FullName=="Time2Work.Time2WorkWorkerSystem",name+" registers once before the normal worker");
    SameMethod(prior[system.FullName],system,"TryCandidate");
    SameMethod(prior[system.FullName],system,"AcquireReaders");
    var calls=Calls(system).ToArray();
    Check(!calls.Any(m=>m.DeclaringType.FullName.Contains("Colossal.Logging")||m.DeclaringType.FullName.Contains("Stopwatch")),name+" has no logging or diagnostic timing calls");
    var writes=calls.Where(m=>m.DeclaringType.FullName=="Unity.Entities.EntityManager"&&new[]{"Set","Add","Remove","Create","Destroy"}.Any(p=>m.Name.StartsWith(p))).ToArray();
    Check(writes.Length==1&&writes[0] is GenericInstanceMethod write&&write.Name=="RemoveComponent"&&write.GenericArguments.Single().FullName=="Game.Citizens.TravelPurpose",name+" only removes stale TravelPurpose");
    Check(!calls.Any(m=>m.DeclaringType.FullName.Contains("EntityCommandBuffer")||m.Name=="SetComponentEnabled"||m.Name=="set_Item"&&(m.DeclaringType.FullName.Contains("ComponentLookup")||m.DeclaringType.FullName.Contains("BufferLookup"))),name+" never rewrites actors, visitors, schedules or trips");
    var code=system.Methods.Single(m=>m.Name=="OnUpdate").Body.Instructions.ToList();
    int Index(string method)=>code.FindIndex(i=>i.Operand is MethodReference m&&m.Name==method);
    int boundary=Index("RemoveComponent");
    Check(Index("AcquireReaders")>=0&&Index("Complete")>Index("AcquireReaders")&&Index("ToEntityArray")>Index("CompleteDependency"),name+" registers reads and completes producers before snapshots");
    Check(code.Count(i=>i.Operand is MethodReference m&&m.Name=="TryCandidate")==2&&code.Take(boundary).Count(i=>i.Operand is MethodReference m&&m.Name=="TryCandidate")==2,name+" revalidates before removal");
    Check(!code.Skip(boundary+1).Any(i=>i.Operand is MethodReference m&&(m.DeclaringType.FullName.Contains("ComponentLookup")||m.DeclaringType.FullName.Contains("BufferLookup")||m.DeclaringType.FullName=="Unity.Entities.EntityManager")),name+" has no cached ECS reads after structural mutation");
    Check(system.Methods.Single(m=>m.Name=="OnUpdate").Body.ExceptionHandlers.Count(h=>h.HandlerType==ExceptionHandlerType.Finally)>=2,name+" disposes snapshots and batch buffers");
}
var abandoned=fresh["Time2Work.Systems.AbandonedWorkTripRecoverySystem"];
Check(abandoned.Fields.Any(f=>f.Name=="m_Followups"),"Quiet abandoned recovery retains its tested bounded capacity gate");
Check(Calls(abandoned).Any(m=>m.Name=="ObserveFollowups")&&Calls(abandoned).Any(m=>m.Name=="Record")&&Calls(abandoned).Any(m=>m.Name=="Release"),"Quiet recovery retains capacity reservation and slot release");
foreach(var before in prior.Values.Where(t=>t.FullName.StartsWith("Time2Work.Utils.StaleLeisureWork")||t.FullName.StartsWith("Time2Work.Utils.StaleLeisureRecoveryFollowup")||t.FullName=="Time2Work.Utils.WorkScheduleTimePolicy"||t.FullName=="Time2Work.Utils.AbandonedWorkTripPolicy"))
{
    var after=fresh[before.FullName];
    Check(before.Fields.Select(f=>f.FullName).SequenceEqual(after.Fields.Select(f=>f.FullName)),"Policy/tracker fields unchanged: "+before.FullName);
    foreach(var method in before.Methods)Check(Body(method)==Body(after.Methods.Single(m=>m.FullName==method.FullName)),"Policy/tracker behaviour unchanged: "+method.FullName);
}
foreach(var before in prior.Values.Where(t=>t.Interfaces.Any(i=>i.InterfaceType.Name.StartsWith("IJob"))))
{
    var after=fresh[before.FullName];
    Check(before.Fields.Select(f=>f.FullName).SequenceEqual(after.Fields.Select(f=>f.FullName)),"Tested job layout unchanged: "+before.FullName);
    foreach(var method in before.Methods)Check(Body(method)==Body(after.Methods.Single(m=>m.FullName==method.FullName)),"Tested gameplay job unchanged: "+method.FullName);
}
SameMethod(prior["Time2Work.Time2WorkWorkerSystem"],fresh["Time2Work.Time2WorkWorkerSystem"],"GetTimeToWork");
var repair=fresh["Time2Work.Systems.CitizenScheduleSystem"].Methods.Single(m=>m.Name=="NormalizeLoadedWorkEnds");
Check(repair.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.Name=="TryNormalizeSavedEnd"),"Loaded end normalization remains active");
Check(!repair.Body.Instructions.Any(i=>i.Operand is MethodReference m&&(m.DeclaringType.FullName.Contains("Colossal.Logging")||m.DeclaringType.FullName=="System.Random")),"Loaded schedule repair has no temporary sampling/logging");
using var rpf=AssemblyDefinition.ReadAssembly(args[2]);
using var testedRpf=AssemblyDefinition.ReadAssembly(args[3]);
var rpfTypes=All(rpf).ToDictionary(t=>t.FullName);
Check((bool)rpfTypes["RealisticPathFinding.Utils.WorkRouteBudgetPolicy"].Fields.Single(f=>f.Name=="BuildEnabled").Constant,"Expanded work-only search allowance is enabled in default Release");
foreach(var before in All(testedRpf).Where(t=>t.Name!="<Module>"&&t.Namespace!="Unity.Entities.CodeGeneratedRegistry"))
{
    Check(rpfTypes.TryGetValue(before.FullName,out var after),"RPF type retained: "+before.FullName);
    Check(before.Fields.Select(f=>f.FullName).SequenceEqual(after.Fields.Select(f=>f.FullName)),"RPF fields/job layout unchanged: "+before.FullName);
    foreach(var method in before.Methods)
    {
        if(before.FullName=="RealisticPathFinding.Mod"&&method.Name=="OnLoad")continue;
        Check(Body(method)==Body(after.Methods.Single(m=>m.FullName==method.FullName)),"Tested RPF behaviour unchanged: "+method.FullName);
    }
}
Check(!All(rpf).SelectMany(t=>t.Methods).Where(m=>m.HasBody).SelectMany(m=>m.Body.Instructions).Any(i=>i.OpCode.Code==Code.Ldstr&&i.Operand is string s&&s=="RealisticPathFinding.WorkRouteTrial"),"Temporary RPF trial logger absent");
Console.WriteLine($"PASS {checks} quiet-release contracts: tested recovery guards, policies, native job layouts/bodies and routing preserved; observers and quitting pilot excluded.");
