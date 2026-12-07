using Mono.Cecil;
using Mono.Cecil.Cil;
using Time2Work.Utils;
using System.Reflection;
using Unity.Mathematics;

int checks=0; void Check(bool value,string why){if(!value)throw new Exception(why);checks++;}
float N(float v)=>WorkScheduleTimePolicy.NormalizeEnd(v);
Check(Math.Abs(N(-.08923f)-.91077f)<.000001,"Logged negative evening end wraps to21:51");
foreach(float end in new[]{0f,.1f,.5f,.99999f})Check(N(end)==end,"Valid end retains its exact value");
foreach(float end in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity})Check(float.IsNaN(end)?float.IsNaN(N(end)):N(end)==end,"Nonfinite ends remain visibly invalid");
Check(N(1)==0&&N(-1)==0&&Math.Abs(N(1.1f)-.1f)<.000001,"Midnight and overflow normalize consistently");
Check(N(-float.Epsilon)==0&&N(-1e-8f)==0,"Sub-ULP negative ends cannot round outside the clock range");
for(int i=-2000;i<=2000;i++){float end=i/1000f;float n=N(end);Check(n>=0&&n<1&&N(n)==n,"Finite normalized end is in-range and idempotent");}
Check(WorkScheduleTimePolicy.TryNormalizeSavedEnd(22,.67433f,.70315f,-.08923f,out float fixedEnd)&&Math.Abs(fixedEnd-.91077f)<.000001,"Initialized worker cache is corrected");
Check(!WorkScheduleTimePolicy.TryNormalizeSavedEnd(-1000,.5f,.6f,-.1f,out _),"Uninitialized cache is not corrected");
foreach(float bad in new[]{-1,1,float.NaN,float.PositiveInfinity})
{
 Check(!WorkScheduleTimePolicy.TryNormalizeSavedEnd(22,bad,.6f,-.1f,out _),"Malformed departure is not guessed");
 Check(!WorkScheduleTimePolicy.TryNormalizeSavedEnd(22,.5f,bad,-.1f,out _),"Malformed work start is not guessed");
 Check(!WorkScheduleTimePolicy.TryNormalizeSavedEnd(22,.5f,.6f,bad is -1 or 1?float.NaN:bad,out _),"Nonfinite saved end is not guessed");
}
Check(!WorkScheduleTimePolicy.TryNormalizeSavedEnd(22,.5f,.6f,.8f,out var unchanged)&&unchanged==.8f,"Valid cached end is untouched");
if(args.Length is 1 or 2)
{
 string builtPath=args[^1];
 using var asm=AssemblyDefinition.ReadAssembly(builtPath);
 var worker=asm.MainModule.GetType("Time2Work.Time2WorkWorkerSystem");
 var gen=worker.Methods.Single(m=>m.Name=="GetTimeToWork");
 Check(gen.Body.Instructions.Count(i=>i.Operand is MethodReference m&&m.DeclaringType.Name=="WorkScheduleTimePolicy"&&m.Name=="NormalizeEnd")==1,"Generator performs final normalization");
 var sys=asm.MainModule.GetType("Time2Work.Systems.CitizenScheduleSystem");
 var repair=sys.Methods.Single(m=>m.Name=="NormalizeLoadedWorkEnds");
 var instructions=repair.Body.Instructions;
 Check(instructions.Count(i=>i.OpCode.Code==Code.Stfld&&i.Operand is FieldReference f&&f.DeclaringType.Name=="CitizenSchedule")==1&&
       instructions.Any(i=>i.OpCode.Code==Code.Stfld&&i.Operand is FieldReference f&&f.Name=="end_work"),"Cache repair changes only the end_work schedule field");
 Check(!instructions.Any(i=>i.Operand is MethodReference m&&(m.Name=="GetTimeToWork"||m.Name=="GetTimeToStudy"||m.DeclaringType.Name.Contains("CommandBuffer")||m.Name.StartsWith("NextFloat"))),"Cache repair does not redraw schedules or enqueue structural changes");
 int complete=instructions.ToList().FindIndex(i=>i.Operand is MethodReference m&&m.Name=="CompleteDependency");
 int snapshot=instructions.ToList().FindIndex(i=>i.Operand is MethodReference m&&m.Name=="ToEntityArray");
 Check(complete>=0&&snapshot>complete,"Cache snapshot/writes follow producer completion");
 var update=sys.Methods.Single(m=>m.Name=="OnUpdate").Body.Instructions;
 int migration=update.ToList().FindIndex(i=>i.Operand is MethodReference m&&m.Name=="NormalizeLoadedWorkEnds");
 int refresh=update.ToList().FindIndex(i=>i.Operand is MethodReference m&&m.Name=="Update");
 Check(migration>=0&&migration<refresh,"Cache correction precedes refreshing job handles");
 var create=sys.Methods.Single(m=>m.Name=="OnCreate").Body.Instructions;
 Check(create.Any(i=>i.Operand is GenericInstanceMethod m&&m.Name=="ReadOnly"&&m.GenericArguments[0].Name=="Worker"),"Cache query is worker-scoped");
 var preload=sys.Methods.Single(m=>m.Name=="OnGamePreload").Body.Instructions;
 Check(preload.Any(i=>i.OpCode.Code==Code.Stfld&&i.Operand is FieldReference f&&f.Name=="m_WorkEndsPending"&&i.Previous.OpCode.Code==Code.Ldc_I4_1),"City preload rearms one-shot saved correction");
 Check(!repair.CustomAttributes.Any(a=>a.AttributeType.Name=="BurstCompileAttribute"),"Cache repair logging remains managed");
 if(args.Length==2)
 {
  using var baseline=AssemblyDefinition.ReadAssembly(args[0]);
  var before=baseline.MainModule.GetType("Time2Work.Time2WorkWorkerSystem").Methods.Single(m=>m.Name=="GetTimeToWork");
  string Canonical(MethodDefinition m,bool strip)
  {
   var kept=m.Body.Instructions.Where(i=>!strip||!(i.Operand is MethodReference call&&call.DeclaringType.Name=="WorkScheduleTimePolicy"&&call.Name=="NormalizeEnd")).ToList();
   return string.Join("|",kept.Select(i=>i.OpCode.Code+":"+(i.Operand switch {
    Instruction target=>"@"+kept.IndexOf(target),Instruction[] targets=>string.Join(",",targets.Select(t=>kept.IndexOf(t))),MemberReference member=>member.FullName,_=>i.Operand?.ToString()??""})))+" locals:"+string.Join(",",m.Body.Variables.Select(v=>v.VariableType.FullName));
  }
  Check(Canonical(before,false)==Canonical(gen,true),"The only generated-schedule instruction change is the final end normalization call");
 }
 AppDomain.CurrentDomain.AssemblyResolve+=(_,e)=>{
  string p=Path.Combine(@"C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II\Cities2_Data\Managed",new AssemblyName(e.Name).Name+".dll");
  return File.Exists(p)?Assembly.LoadFrom(p):null;
 };
 var live=Assembly.LoadFrom(Path.GetFullPath(builtPath));
 var predicate=live.GetType("Time2Work.Time2WorkWorkerSystem",true).GetMethod("IsTimeToWork",BindingFlags.Public|BindingFlags.Static);
 bool Window(float hour,float start,float end)=>(bool)predicate.Invoke(null,new object[]{hour/24f,new float2(start,end)});
 Check(Window(21,.67433f,N(-.08923f))&&!Window(22,.67433f,N(-.08923f))&&!Window(23,.67433f,N(-.08923f)),"Actual RT predicate releases the logged evening shift at its intended21:51 end");
 Check(Window(23,22f/24,N(1.25f))&&Window(2,22f/24,N(1.25f))&&!Window(7,22f/24,N(1.25f)),"Genuine overnight work remains active across midnight until06:00");
 Check(Window(23,20f/24,N(1f))&&!Window(1,20f/24,N(1f)),"An intended midnight end remains a midnight end");
 Check(Window(10,8f/24,N(17f/24))&&!Window(18,8f/24,N(17f/24)),"Normal day shifts retain work windows");
 var probePolicy=live.GetType("Time2Work.Utils.WorkDepartureProbePolicy");
 if(probePolicy!=null)
 {
  var probeNormalize=probePolicy.GetMethod("NormalizeEnd",BindingFlags.NonPublic|BindingFlags.Static);
  Check((float)probeNormalize.Invoke(null,new object[]{-float.Epsilon})==0,"Actual compiled probe also guards sub-ULP midnight rounding");
 }
}
else if(args.Length!=0)throw new ArgumentException("Optional built RT DLL path, optionally preceded by baseline DLL path");
Console.WriteLine($"PASS {checks} production end-time normalization and compiled saved-cache migration checks; no Unity world/jobs.");
