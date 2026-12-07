using Mono.Cecil;
using Mono.Cecil.Cil;

if(args.Length is <2 or >3)throw new ArgumentException("Pass baseline RT DLL, recovery RT DLL and optional previous recovery DLL");
using var old=AssemblyDefinition.ReadAssembly(args[0]);using var fresh=AssemblyDefinition.ReadAssembly(args[1]);
int checks=0;void Check(bool value,string why){if(!value)throw new Exception(why);checks++;}
IEnumerable<TypeDefinition> Types(TypeDefinition t)=>new[]{t}.Concat(t.NestedTypes.SelectMany(Types));
var system=fresh.MainModule.GetType("Time2Work.Systems.StaleLeisureWorkRecoverySystem");
Check(system!=null,"Opt-in recovery is included");
Check(system.CustomAttributes.Any(a=>a.AttributeType.Name=="DisableAutoCreationAttribute"),"Recovery cannot auto-create outside explicit registration");
var methods=Types(system).SelectMany(t=>t.Methods).Where(m=>m.HasBody).ToArray();
var instructions=methods.SelectMany(m=>m.Body.Instructions).ToArray();
var calls=instructions.Where(i=>i.Operand is MethodReference).Select(i=>(MethodReference)i.Operand).ToArray();
Check(!Types(system).Any(t=>t.Interfaces.Any(i=>i.InterfaceType.Name.Contains("Job"))),"No new diagnostic/recovery native jobs");
Check(!methods.Any(m=>m.CustomAttributes.Any(a=>a.AttributeType.Name=="BurstCompileAttribute")),"Managed logging remains outside Burst");
var writes=calls.Where(m=>m.DeclaringType.FullName=="Unity.Entities.EntityManager"&&new[]{"Set","Add","Remove","Destroy","Create"}.Any(p=>m.Name.StartsWith(p))).ToArray();
Check(writes.Length==1&&writes[0] is GenericInstanceMethod write&&write.Name=="RemoveComponent"&&write.GenericArguments.Single().FullName=="Game.Citizens.TravelPurpose","Exactly one gameplay write site: remove TravelPurpose only");
Check(!calls.Any(m=>m.DeclaringType.FullName.Contains("EntityCommandBuffer")||m.Name=="SetComponentEnabled"||
 (m.Name=="set_Item"&&(m.DeclaringType.FullName.Contains("ComponentLookup")||m.DeclaringType.FullName.Contains("BufferLookup")))),"No actor/arrival/visitor writes, ECBs or enabled-bit changes");
var reader=system.Methods.Single(m=>m.Name=="AcquireReaders").Body.Instructions;
var lookups=reader.Where(i=>i.Operand is MethodReference m&&m.Name is "GetComponentLookup" or "GetBufferLookup").ToArray();
Check(lookups.Length==38&&lookups.All(i=>i.Previous.OpCode.Code==Code.Ldc_I4_1),"All38 optional reads register read-only");
var diagnosticReader=system.Methods.Single(m=>m.Name=="AcquireDiagnosticReaders").Body.Instructions;
var diagnosticLookups=diagnosticReader.Where(i=>i.Operand is MethodReference m&&m.Name is "GetComponentLookup" or "GetBufferLookup").ToArray();
Check(diagnosticLookups.Length>0&&diagnosticLookups.All(i=>i.Previous.OpCode.Code==Code.Ldc_I4_1),"All journey diagnostic lookups register read-only");
var update=system.Methods.Single(m=>m.Name=="OnUpdate").Body.Instructions;
int Index(string name)=>update.ToList().FindIndex(i=>i.Operand is MethodReference m&&m.Name==name);
Check(Index("AcquireReaders")>=0&&Index("Complete")>Index("AcquireReaders")&&Index("ToEntityArray")>Index("CompleteDependency"),"Dependencies complete before candidate snapshot/reads");
Check(Index("AcquireDiagnosticReaders")>Index("AcquireReaders")&&Index("AcquireDiagnosticReaders")<Index("Complete")&&Index("ObserveFollowups")>Index("CompleteDependency"),"Journey readers registered before completion; followup reads start after completion");
int removal=Index("RemoveComponent");
Check(removal>0&&!update.Skip(removal+1).Any(i=>i.Operand is MethodReference m&&(m.DeclaringType.FullName.Contains("ComponentLookup")||m.DeclaringType.FullName.Contains("BufferLookup")||m.DeclaringType.FullName=="Unity.Entities.EntityManager")),"No cached ECS access occurs after structural removal");
Check(update.Count(i=>i.Operand is MethodReference m&&m.Name=="TryCandidate")==2&&update.Take(removal).Count(i=>i.Operand is MethodReference m&&m.Name=="TryCandidate")==2,"Every batch candidate is revalidated before removal");
Check(system.Methods.Single(m=>m.Name=="OnUpdate").Body.ExceptionHandlers.Count(h=>h.HandlerType==ExceptionHandlerType.Finally)>=2,"Native snapshots and batch storage have finally disposal");
var guard=system.Methods.Single(m=>m.Name=="TryCandidate").Body.Instructions;
var protectedTypes=new[]{"Leisure","Shopper","HospitalStay","HealthProblem","ResourceBuyer","SocialTripData","SocialLeisureOpportunity","AttendingMeeting","EngagedInActivity","CurrentVisit","AreaVisitor","GroupMember","CurrentVehicle","Divert"};
foreach(string type in protectedTypes)Check(guard.Any(i=>i.Operand is MethodReference m&&m.DeclaringType is GenericInstanceType g&&g.GenericArguments.Single().Name==type&&(m.Name is "HasComponent" or "TryGetComponent")),"Guard checks protected context: "+type);
Check(guard.Any(i=>i.Operand is MethodReference m&&m.Name=="IsLunchTime")&&guard.Any(i=>i.Operand is MethodReference m&&m.Name=="InitialWindow"),"Recovery respects current work/lunch window");
var load=fresh.MainModule.GetType("Time2Work.Mod").Methods.Single(m=>m.Name=="OnLoad").Body.Instructions;
var registration=load.Where(i=>i.Operand is GenericInstanceMethod m&&m.GenericArguments.Any(t=>t.FullName==system.FullName)).ToArray();
Check(registration.Length==1&&registration[0].Operand is GenericInstanceMethod anchor&&anchor.Name=="UpdateBefore"&&anchor.GenericArguments[1].FullName=="Time2Work.Time2WorkWorkerSystem","Exactly one before-worker recovery registration");
using(var game=AssemblyDefinition.ReadAssembly(@"C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II\Cities2_Data\Managed\Game.dll"))
{
 int simulation=Convert.ToInt32(game.MainModule.GetType("Game.SystemUpdatePhase").Fields.Single(f=>f.Name=="GameSimulation").Constant);
 var instruction=registration[0].Previous;
 int value=instruction.OpCode.Code switch {Code.Ldc_I4=>(int)instruction.Operand,Code.Ldc_I4_S=>(sbyte)instruction.Operand,Code.Ldc_I4_0=>0,Code.Ldc_I4_1=>1,Code.Ldc_I4_2=>2,Code.Ldc_I4_3=>3,Code.Ldc_I4_4=>4,_=>-1};
 Check(value==simulation,"Recovery and its worker anchor share actual GameSimulation phase");
}
string Body(MethodDefinition m)=>!m.HasBody?"":string.Join("|",m.Body.Instructions.Select(i=>i.OpCode.Code+":"+(i.Operand switch {
 Instruction t=>"@"+m.Body.Instructions.IndexOf(t),Instruction[] ts=>string.Join(",",ts.Select(t=>m.Body.Instructions.IndexOf(t))),MemberReference member=>member.FullName,_=>i.Operand?.ToString()??""})))+" locals:"+string.Join(",",m.Body.Variables.Select(v=>v.VariableType.FullName));
var afterTypes=fresh.MainModule.Types.SelectMany(Types).ToDictionary(t=>t.FullName);
var journey=fresh.MainModule.GetType("Time2Work.Systems.WorkJourneyProbeSystem");
Check(journey!=null&&journey.CustomAttributes.Any(a=>a.AttributeType.Name=="DisableAutoCreationAttribute"),"Journey observer requires explicit opt-in registration");
var journeyMethods=Types(journey).SelectMany(t=>t.Methods).Where(m=>m.HasBody).ToArray();
var journeyCalls=journeyMethods.SelectMany(m=>m.Body.Instructions).Where(i=>i.Operand is MethodReference).Select(i=>(MethodReference)i.Operand).ToArray();
Check(!Types(journey).Any(t=>t.Interfaces.Any(i=>i.InterfaceType.Name.Contains("Job")))&&!journeyMethods.Any(m=>m.CustomAttributes.Any(a=>a.AttributeType.Name=="BurstCompileAttribute")),"Journey logging stays managed without native jobs");
Check(!journeyCalls.Any(m=>(m.DeclaringType.FullName=="Unity.Entities.EntityManager"&&new[]{"Set","Add","Remove","Destroy","Create"}.Any(p=>m.Name.StartsWith(p)))||m.DeclaringType.FullName.Contains("EntityCommandBuffer")||m.Name=="SetComponentEnabled"||(m.Name=="set_Item"&&(m.DeclaringType.FullName.Contains("ComponentLookup")||m.DeclaringType.FullName.Contains("BufferLookup")))),"Journey diagnostics have no ECS mutations or enabled-bit changes");
var journeyReaders=journey.Methods.Single(m=>m.Name=="AcquireReaders").Body.Instructions.Where(i=>i.Operand is MethodReference m&&m.Name is "GetComponentLookup" or "GetBufferLookup").ToArray();
Check(journeyReaders.Length==24&&journeyReaders.All(i=>i.Previous.OpCode.Code==Code.Ldc_I4_1),"All24 journey/protection readers are read-only");
var journeyUpdate=journey.Methods.Single(m=>m.Name=="OnUpdate").Body.Instructions.ToList();
int JourneyIndex(string name)=>journeyUpdate.FindIndex(i=>i.Operand is MethodReference m&&m.Name==name);
Check(JourneyIndex("AcquireReaders")>=0&&JourneyIndex("Complete")>JourneyIndex("AcquireReaders")&&JourneyIndex("CapturePath")>JourneyIndex("CompleteDependency"),"Pre-consumer capture reads only after reader registration/dependency completion");
var trackCalls=journey.Methods.Single(m=>m.Name=="Track").Body.Instructions.Where(i=>i.Operand is MethodReference).Select(i=>(MethodReference)i.Operand).ToArray();
Check(!trackCalls.Any(m=>m.DeclaringType.FullName.StartsWith("Unity.Entities.")),"Post-recovery diagnostic admission accesses no ECS/World data");
Check(journey.Methods.Single(m=>m.Name=="GetUpdateInterval").Body.Instructions.Any(i=>i.OpCode.Code==Code.Ldc_I4_S&&Convert.ToInt32(i.Operand)==16),"Journey observer matches actual consumer interval16");
var employment=fresh.MainModule.GetType("Time2Work.Systems.PersistentWorkRecoverySystem");
Check(employment!=null&&employment.CustomAttributes.Any(a=>a.AttributeType.Name=="DisableAutoCreationAttribute"),"Employment pilot cannot auto-create");
var employmentMethods=Types(employment).SelectMany(t=>t.Methods).Where(m=>m.HasBody).ToArray();
var employmentCalls=employmentMethods.SelectMany(m=>m.Body.Instructions).Where(i=>i.Operand is MethodReference).Select(i=>(MethodReference)i.Operand).ToArray();
Check(!Types(employment).Any(t=>t.Interfaces.Any(i=>i.InterfaceType.Name.Contains("Job")))&&!employmentMethods.Any(m=>m.CustomAttributes.Any(a=>a.AttributeType.Name=="BurstCompileAttribute")),"No employment logging or new jobs in Burst");
var deferredRemovals=employmentCalls.Where(m=>m.DeclaringType.FullName=="Unity.Entities.EntityCommandBuffer"&&m.Name=="RemoveComponent").ToArray();
Check(deferredRemovals.Length==1&&deferredRemovals[0] is GenericInstanceMethod removalType&&removalType.GenericArguments.Single().FullName=="Game.Citizens.Worker","Employment pilot only defers removal of Worker");
Check(!employmentCalls.Any(m=>m.DeclaringType.FullName=="Unity.Entities.EntityManager"&&new[]{"Set","Add","Remove","Destroy","Create"}.Any(p=>m.Name.StartsWith(p))),"No immediate structural mutation during lookup iteration");
Check(!employmentCalls.Any(m=>m.DeclaringType.FullName=="Unity.Entities.EntityCommandBuffer"&&m.Name!="RemoveComponent")&&!employmentCalls.Any(m=>m.Name=="SetComponentEnabled"),"No purpose/actor/visitor/schedule/trip edits in employment pilot");
Check(employmentCalls.Any(m=>m.DeclaringType.FullName=="Game.Triggers.TriggerSystem"&&m.Name=="CreateActionBuffer")&&employmentCalls.Any(m=>m.DeclaringType.FullName=="Game.Triggers.TriggerAction"&&m.Name==".ctor"),"Normal native unemployment trigger queue is used");
var employmentReads=employmentMethods.SelectMany(m=>m.Body.Instructions).Where(i=>i.Operand is MethodReference m&&m.Name is "GetComponentLookup" or "GetBufferLookup").ToArray();
Check(employmentReads.All(i=>i.Previous.OpCode.Code==Code.Ldc_I4_1),"Employment revalidation lookups are read-only");
var exclusion=fresh.MainModule.GetType("Time2Work.Patches.FailedEmployerCooldownPatch");
Check(exclusion!=null,"Failed-employer candidate exclusion is compiled in the pilot");
var exclusionCode=exclusion.Methods.Single(m=>m.Name=="Prefix").Body.Instructions;
var exclusionReads=exclusionCode.Where(i=>i.Operand is MethodReference m&&m.Name=="GetComponentLookup").ToArray();
Check(exclusionReads.Length==2&&exclusionReads.All(i=>i.Previous.OpCode.Code==Code.Ldc_I4_1),"Candidate exclusion reads Owner/property read-only");
Check(!exclusionCode.Any(i=>i.Operand is MethodReference m&&(m.DeclaringType.FullName.Contains("EntityCommandBuffer")||(m.DeclaringType.FullName=="Unity.Entities.EntityManager"&&new[]{"Set","Add","Remove","Destroy","Create"}.Any(p=>m.Name.StartsWith(p))))),"Candidate filtering has no ECS component changes");
Check(exclusionCode.Any(i=>i.Operand is MethodReference m&&m.Name=="Complete")&&exclusionCode.Any(i=>i.Operand is FieldReference f&&f.Name=="m_Type"&&f.DeclaringType.Name=="SetupQueueTarget"),"Filtering completes target producers and checks target purpose");
if(args.Length==3)
{
 using var recoveryBefore=AssemblyDefinition.ReadAssembly(args[2]);
 var beforeSystem=recoveryBefore.MainModule.GetType(system.FullName);
 Check(Body(beforeSystem.Methods.Single(m=>m.Name=="TryCandidate"))==Body(system.Methods.Single(m=>m.Name=="TryCandidate")),"Previously tested recovery eligibility is unchanged");
 foreach(var before in recoveryBefore.MainModule.Types.SelectMany(Types).Where(t=>t.FullName.StartsWith("Time2Work.Utils.StaleLeisureWork")))
 {
  var after=afterTypes[before.FullName];
  Check(before.Fields.Select(f=>f.FullName).SequenceEqual(after.Fields.Select(f=>f.FullName)),"Recovery policy/tracker field layout unchanged: "+before.FullName);
  foreach(var method in before.Methods)Check(Body(method)==Body(after.Methods.Single(m=>m.FullName==method.FullName)),"Recovery policy/tracker method unchanged: "+method.FullName);
 }
}
var abandoned=fresh.MainModule.GetType("Time2Work.Systems.AbandonedWorkTripRecoverySystem");
if(abandoned!=null)
{
 Check(abandoned.CustomAttributes.Any(a=>a.AttributeType.Name=="DisableAutoCreationAttribute"),"Abandoned work recovery cannot auto-create");
 var abandonedMethods=Types(abandoned).SelectMany(t=>t.Methods).Where(m=>m.HasBody).ToArray();
 var abandonedCalls=abandonedMethods.SelectMany(m=>m.Body.Instructions).Where(i=>i.Operand is MethodReference).Select(i=>(MethodReference)i.Operand).ToArray();
 Check(!Types(abandoned).Any(t=>t.Interfaces.Any(i=>i.InterfaceType.Name.Contains("Job")))&&!abandonedMethods.Any(m=>m.CustomAttributes.Any(a=>a.AttributeType.Name=="BurstCompileAttribute")),"Abandoned recovery adds no jobs or Burst logging");
 var abandonedWrites=abandonedCalls.Where(m=>m.DeclaringType.FullName=="Unity.Entities.EntityManager"&&new[]{"Set","Add","Remove","Destroy","Create"}.Any(p=>m.Name.StartsWith(p))).ToArray();
 Check(abandonedWrites.Length==1&&abandonedWrites[0].Name=="RemoveComponent"&&abandonedWrites[0] is GenericInstanceMethod gm&&gm.GenericArguments.Single().FullName=="Game.Citizens.TravelPurpose","Abandoned recovery only removes TravelPurpose");
 Check(!abandonedCalls.Any(m=>m.DeclaringType.FullName.Contains("EntityCommandBuffer")||m.Name=="SetComponentEnabled"||m.Name=="set_Item"&&(m.DeclaringType.FullName.Contains("ComponentLookup")||m.DeclaringType.FullName.Contains("BufferLookup"))),"Abandoned recovery never writes actor/visitor/trip/schedule data or enabled bits");
 var code=abandoned.Methods.Single(m=>m.Name=="OnUpdate").Body.Instructions.ToList();
 int Position(string name)=>code.FindIndex(i=>i.Operand is MethodReference m&&m.Name==name);
 int boundary=Position("RemoveComponent");
 Check(Position("AcquireReaders")>=0&&Position("Complete")>Position("AcquireReaders")&&Position("ToEntityArray")>Position("CompleteDependency"),"Abandoned candidate reads register before dependency completion");
 Check(code.Count(i=>i.Operand is MethodReference m&&m.Name=="TryCandidate")==2&&code.Take(boundary).Count(i=>i.Operand is MethodReference m&&m.Name=="TryCandidate")==2,"Abandoned candidates revalidate before structural mutation");
 Check(!code.Skip(boundary+1).Any(i=>i.Operand is MethodReference m&&(m.DeclaringType.FullName.Contains("ComponentLookup")||m.DeclaringType.FullName.Contains("BufferLookup")||m.DeclaringType.FullName=="Unity.Entities.EntityManager")),"No cached ECS access after abandoned-purpose removal");
 Check(abandoned.Methods.Single(m=>m.Name=="OnUpdate").Body.ExceptionHandlers.Count(h=>h.HandlerType==ExceptionHandlerType.Finally)>=2,"Abandoned snapshot and batch storage dispose on all exits");
 var reads=abandoned.Methods.Single(m=>m.Name=="AcquireReaders").Body.Instructions.Where(i=>i.Operand is MethodReference m&&m.Name is "GetComponentLookup" or "GetBufferLookup").ToArray();
 Check(reads.Length==38&&reads.All(i=>i.Previous.OpCode.Code==Code.Ldc_I4_1),"All38 abandoned context readers are read-only");
 var guardCode=abandoned.Methods.Single(m=>m.Name=="TryCandidate").Body.Instructions;
 foreach(string type in new[]{"Leisure","Shopper","HealthProblem","HospitalStay","ResourceBuyer","AttendingMeeting","EngagedInActivity","SocialTripData","SocialLeisureOpportunity","CurrentTransport","CurrentVehicle","GroupMember","GroupCreature","Divert","PathOwner","PathInformation","PathfindUpdated","PathElement","Target","Arrived","CurrentVisit","AreaVisitor","SpecialEventData","MovingAway","CarKeeper","WorkProvider"})
  Check(guardCode.Any(i=>i.Operand is MethodReference m&&m.DeclaringType is GenericInstanceType g&&g.GenericArguments.Single().Name==type),"Abandoned guard reads required context: "+type);
 Check(guardCode.Any(i=>i.Operand is MethodReference m&&m.Name=="InitialWindow")&&guardCode.Any(i=>i.Operand is MethodReference m&&m.Name=="IsLunchTime")&&guardCode.Any(i=>i.Operand is MethodReference m&&m.Name=="HasNoJourney"),"Abandoned recovery retains initial/lunch gates and complete journey veto");
 var registration2=load.Where(i=>i.Operand is GenericInstanceMethod m&&m.GenericArguments.Any(t=>t.FullName==abandoned.FullName)).ToArray();
 Check(registration2.Length==1&&registration2[0].Operand is GenericInstanceMethod before&&before.Name=="UpdateBefore"&&before.GenericArguments[1].FullName=="Time2Work.Time2WorkWorkerSystem","Abandoned recovery registers once before the normal RT worker");
}
var relationReader=journey.Methods.SingleOrDefault(m=>m.Name=="AcquireWorkplaceReaders");
if(relationReader!=null)
{
 var reads=relationReader.Body.Instructions.Where(i=>i.Operand is MethodReference m&&m.Name=="GetComponentLookup").ToArray();
 Check(reads.Length==7&&reads.All(i=>i.Previous.OpCode.Code==Code.Ldc_I4_1),"Seven optional workplace-relation readers are read-only");
 Check(JourneyIndex("AcquireWorkplaceReaders")<JourneyIndex("Complete"),"Workplace-relation readers acquire before producer completion");
 Check(journey.Methods.Any(m=>m.Name=="LogWorkplaceEvidence"),"Working-at-another-building evidence is logged without changing strict classification");
}
foreach(var before in old.MainModule.Types.SelectMany(Types).Where(t=>t.Name!="<Module>"&&t.Namespace!="Unity.Entities.CodeGeneratedRegistry"&&!t.FullName.StartsWith("Time2Work.Systems.WorkDepartureProbeSystem")))
{
 Check(afterTypes.TryGetValue(before.FullName,out var after),"Existing type retained: "+before.FullName);
 Check(before.Fields.Select(f=>f.FullName).SequenceEqual(after.Fields.Select(f=>f.FullName)),"Existing field/job layout unchanged: "+before.FullName);
 foreach(var method in before.Methods)
 {
  if(before.FullName=="Time2Work.Mod"&&method.Name=="OnLoad")continue;
  var match=after.Methods.Single(m=>m.FullName==method.FullName);
  Check(Body(method)==Body(match),"Existing methods/locals unchanged: "+method.FullName);
 }
}
Console.WriteLine($"PASS {checks} compiled recovery write/guard/scheduling/ownership checks and strict existing gameplay comparisons. No world/jobs executed.");
