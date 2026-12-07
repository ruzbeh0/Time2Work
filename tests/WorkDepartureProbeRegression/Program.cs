using Mono.Cecil;
using Mono.Cecil.Cil;
using Time2Work.Utils;

int checks = 0;
void Check(bool value, string why) { if (!value) throw new Exception(why); checks++; }
DateTime now = new DateTime(2028, 1, 4, 7, 0, 0);
Check(WorkDepartureProbePolicy.TryWindow(now, 7f/24, 7.5f/24, 16f/24, out var start, out var end), "Prospective half-hour shift enrollment");
Check(Math.Abs((start-now).TotalMinutes-30)<.01 && Math.Abs((end-start).TotalHours-8.5)<.01, "Enrollment uses normalized travel departure and shift end");
Check(!WorkDepartureProbePolicy.TryWindow(now, .5f, .4f, .7f, out _,out _), "Already passed initial window is not enrolled retrospectively");
Check(!WorkDepartureProbePolicy.TryWindow(now, .2f, .3f, .7f, out _,out _), "Far future enrollment is excluded");
foreach(float v in new[]{float.NaN,float.PositiveInfinity,-1,1})
 Check(!WorkDepartureProbePolicy.TryWindow(now,v,.3f,.7f,out _,out _),"Invalid native clock rejected");
Check(!WorkDepartureProbePolicy.TryWindow(now,.2f,.2f,.2f,out _,out _),"Uninitialized equal bounds rejected");
Check(WorkDepartureProbePolicy.TryWindow(now,.98f,.01f,.3f,out var midnight,out var finish) && midnight>now && finish>midnight,"Overnight enrollment wraps forward once");
Check(WorkDepartureProbePolicy.TryWindow(now,.65f,.67433f,-.08923f,out var negativeStart,out var negativeEnd) &&
 Math.Abs((negativeEnd-negativeStart).TotalDays-(.91077-.67433))<.00001,"Negative raw shift end is accepted with a diagnostic-only wrapped clock");
Check(WorkDepartureProbePolicy.TryRepairedWindow(now,.74276f,.67433f,.91077f,out var inProgressStart,out var inProgressEnd) &&
 inProgressStart<now && inProgressEnd>now,"Repaired current shift enrolls immediately after its departure");
Check(WorkDepartureProbePolicy.TryRepairedWindow(now,.95f,.67433f,.91077f,out var passedStart,out var passedEnd) &&
 passedEnd<now,"Already completed repaired shift is explicitly anchored in the past");
Check(!WorkDepartureProbePolicy.TryRepairedWindow(now,.2f,.3f,float.NaN,out _,out _),"Nonfinite repaired end remains invalid");
Check(!WorkDepartureProbePolicy.TryRepairedWindow(now,.2f,.3f,1.3f,out _,out _),"Collapsed wrapped bounds cannot fabricate an observed complete window");
Check(2*WorkDepartureProbePolicy.OrdinaryGroupCapacity+WorkDepartureProbePolicy.CapacityPerGroup==64,"Two16-worker cohorts leave32 corrected-end slots within64 total");
var repairedPartial=new WorkDepartureProbePolicy.Coverage(inProgressStart,inProgressEnd);
repairedPartial.Observe(now,false,true,false,false,false);
Check(repairedPartial.PartialInitialWindow&&!repairedPartial.WindowCovered,"Already-started repair cohort explicitly lacks initial-window history");
Check(WorkDepartureProbePolicy.RepairFollowupUntil(now,now.AddHours(-2))==now.AddHours(1),"Past-ended repaired shift remains observable for a full hour after correction");
Check(WorkDepartureProbePolicy.RepairFollowupUntil(now,now.AddHours(2))==now.AddHours(2).AddMinutes(15),"Ongoing repaired shift retains its true end plus followup");
Check(WorkDepartureProbePolicy.NormalizeEnd(-float.Epsilon)==0,"Wrapped tiny negatives cannot round to an out-of-range diagnostic1");
Check(WorkDepartureProbePolicy.NormalizeEnd(-1e-8f)==0,"Small negative near-midnight diagnostic clocks wrap to valid0");
var sample = new WorkDepartureProbePolicy.Coverage(now,now.AddHours(8));
Check(!sample.WindowCovered && sample.Outcome=="insufficient-window-coverage","Empty observation is not a missed departure");
for(int minute=-5;minute<=50;minute+=5) sample.Observe(now.AddMinutes(minute),true,false,false,false,false);
Check(sample.WindowCovered && sample.WindowSamples==9 && sample.LeisureWindowSamples==9,"Five-minute initial-window coverage and leisure samples");
Check(sample.Outcome=="no-work-departure-observed","No observed departure is labeled an observation");
sample.Observe(now.AddMinutes(55),false,false,true,false,false);
Check(sample.Outcome=="work-bound-or-queued-without-observed-working","Work bound is not a confirmed arrival");
sample.Observe(now.AddMinutes(60),false,true,false,false,false);
Check(sample.Outcome=="observed-working-at-employer","Actual working evidence is retained");
var gap=new WorkDepartureProbePolicy.Coverage(now,now.AddHours(8));
gap.Observe(now.AddMinutes(-5),true,false,false,false,false); gap.Observe(now.AddHours(1),true,false,false,false,false);
Check(gap.Gap&&!gap.WindowCovered,"A gap does not prove continuously occupied window");
var rewind=new WorkDepartureProbePolicy.Coverage(now,now.AddHours(8));
rewind.Observe(now,false,false,false,false,false); rewind.Observe(now.AddMinutes(-1),false,false,false,false,false);
Check(rewind.Gap,"Rewinds invalidate coverage");
var shortShift=new WorkDepartureProbePolicy.Coverage(now,now.AddMinutes(10));
Check(shortShift.Close==shortShift.End,"Window cannot extend beyond the shift");

bool observerOnly = args.Length==3 && args[2]=="--observer-only";
if(args.Length==2 || observerOnly)
{
 using var old=AssemblyDefinition.ReadAssembly(args[0]); using var fresh=AssemblyDefinition.ReadAssembly(args[1]);
 var probe=fresh.MainModule.GetType("Time2Work.Systems.WorkDepartureProbeSystem");
 Check(probe!=null,"Opt-in observer exists in test build");
 Check(probe.CustomAttributes.Any(a=>a.AttributeType.Name=="DisableAutoCreationAttribute"),"Probe cannot auto-create in other builds");
 IEnumerable<TypeDefinition> Types(TypeDefinition t)=>new[]{t}.Concat(t.NestedTypes.SelectMany(Types));
 IEnumerable<MethodDefinition> Methods(TypeDefinition t)=>Types(t).SelectMany(t=>t.Methods).Where(m=>m.HasBody);
 var calls=Methods(probe).SelectMany(m=>m.Body.Instructions).Where(i=>i.Operand is MethodReference).Select(i=>(MethodReference)i.Operand).ToArray();
 Check(!Types(probe).Any(t=>t.Interfaces.Any(i=>i.InterfaceType.Name.Contains("Job"))),"No diagnostic jobs");
 Check(!Methods(probe).Any(m=>m.CustomAttributes.Any(a=>a.AttributeType.Name=="BurstCompileAttribute")),"Managed logger is outside Burst");
 Check(!calls.Any(m=>m.DeclaringType.FullName.Contains("EntityManager") && (m.Name.StartsWith("Set")||m.Name.StartsWith("Add")||m.Name.StartsWith("Remove")||m.Name.StartsWith("Create")||m.Name.StartsWith("Destroy"))),"No observer ECS mutations");
 Check(!calls.Any(m=>m.DeclaringType.FullName.Contains("CommandBuffer")||m.Name=="set_Item"||m.Name=="SetComponentEnabled"),"No command buffers, component/buffer writes or enabled-state writes");
 var readers=probe.Methods.Single(m=>m.Name=="ReadDependencies");
 var readersCalls=readers.Body.Instructions.Where(i=>i.Operand is MethodReference mr && mr.Name is "GetComponentLookup" or "GetBufferLookup").ToArray();
 Check(readersCalls.Length==38&&readersCalls.All(i=>i.Previous.OpCode.Code==Code.Ldc_I4_1),"All 38 optional readers register read-only");
 var update=probe.Methods.Single(m=>m.Name=="OnUpdate").Body.Instructions;
 int readIndex=update.ToList().FindIndex(i=>i.Operand is MethodReference m&&m.Name=="ReadDependencies");
 int completeIndex=update.ToList().FindIndex(i=>i.Operand is MethodReference m&&m.Name=="Complete");
 Check(readIndex>=0&&completeIndex>readIndex,"Optional reader dependencies registered before completing producers");
 var observe=probe.Methods.Single(m=>m.Name=="Observe");
 Check(observe.Body.Instructions.Count(i=>i.Operand is MethodReference m&&m.DeclaringType.Name=="EntityQuery"&&m.Name=="Matches")==4,"Observer records all four real/hypothetical membership queries without executing them");
 var visit=probe.NestedTypes.Single(t=>t.Name=="Readers").Methods.Single(m=>m.Name=="VisitState");
 Check(visit.Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.Name=="m_VisitorEntity")&&
       visit.Body.Instructions.Any(i=>i.Operand is MethodReference m&&m.DeclaringType.FullName.Contains("LeisureState")&&m.Name=="TryGetComponent"),"Visitor evidence reads the linked visitor entity's leisure state");
 Check(!Methods(probe).SelectMany(m=>m.Body.Instructions).Any(i=>i.Operand is MethodReference m&&m.DeclaringType.Name=="ComponentType"&&m.Name=="ReadWrite"),"All diagnostic membership queries request read-only components");
 var onLoad=fresh.MainModule.GetType("Time2Work.Mod").Methods.Single(m=>m.Name=="OnLoad");
 Check(onLoad.Body.Instructions.Any(i=>i.Operand is GenericInstanceMethod m&&m.Name=="UpdateAfter"&&m.GenericArguments[0].Name==probe.Name&&m.GenericArguments[1].Name=="CitizenScheduleSystem"),"Probe registered after schedule system in native update pipeline");
 string Body(MethodDefinition m)=>!m.HasBody?"":string.Join("|",m.Body.Instructions.Select(i=>i.OpCode.Code+":"+(i.Operand switch {
  Instruction target=>"@"+m.Body.Instructions.IndexOf(target), Instruction[] targets=>string.Join(",",targets.Select(t=>m.Body.Instructions.IndexOf(t))),
  MemberReference member=>member.FullName, _=>i.Operand?.ToString()??"" })))+" locals:"+string.Join(",",m.Body.Variables.Select(v=>v.VariableType.FullName));
 var freshTypes=fresh.MainModule.Types.SelectMany(Types).ToDictionary(t=>t.FullName);
 // Adding a managed system necessarily regenerates the assembly's system/type
 // registry. Compare all original gameplay and job types, not that registry.
 foreach(var before in old.MainModule.Types.SelectMany(Types).Where(t=>t.Name!="<Module>" && t.Namespace!="Unity.Entities.CodeGeneratedRegistry"))
 {
  if(observerOnly && before.FullName.StartsWith(probe.FullName))continue;
  Check(freshTypes.TryGetValue(before.FullName,out var after),"Existing type retained: "+before.FullName);
  if(!observerOnly && before.FullName=="Time2Work.Systems.CitizenScheduleSystem")
  {
   var oldNames=before.Fields.Select(f=>f.FullName).ToArray();
   Check(after.Fields.Select(f=>f.FullName).Where(n=>oldNames.Contains(n)).SequenceEqual(oldNames),"Managed schedule system retains existing fields in order while adding load repair state");
  }
  else
   Check(before.Fields.Select(f=>f.FullName).SequenceEqual(after.Fields.Select(f=>f.FullName)),"Existing field layout retained: "+before.FullName);
  foreach(var method in before.Methods)
  {
   if(!observerOnly && before.FullName=="Time2Work.Mod"&&method.Name=="OnLoad")continue;
   if(!observerOnly && before.FullName=="Time2Work.Time2WorkWorkerSystem"&&method.Name=="GetTimeToWork")continue;
   if(!observerOnly && before.FullName=="Time2Work.Systems.CitizenScheduleSystem"&&new[]{"OnUpdate","OnCreate","OnGamePreload",".ctor"}.Contains(method.Name))continue;
   var match=after.Methods.Single(m=>m.FullName==method.FullName);
   Check(Body(method)==Body(match),"Existing gameplay/generated method and locals unchanged: "+method.FullName);
  }
 }
}
else if(args.Length!=0)throw new ArgumentException("Optional arguments: baseline RT DLL and probe RT DLL, optionally --observer-only for strict equality outside the observer.");
Console.WriteLine($"PASS {checks} prospective-window/coverage, observer safety and unchanged compiled gameplay checks. No Unity world/jobs executed.");
