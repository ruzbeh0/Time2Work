using Time2Work.Utils;
int checks=0;void Check(bool b,string why){if(!b)throw new Exception(why);checks++;}
DateTime now=new(2028,1,6,3,5,0);
Check(WorkJourneyWindowPolicy.TryProject(now,7f/24+40f/1440,8f/24+21f/1440,18f/24,out var dep,out var start,out var end)&&dep.Date==now.Date&&dep>now&&start>dep&&end>start,"Recorded day24morning watch must projectJanuary6,notJanuary5");
Check(WorkJourneyWindowPolicy.TryProject(now,22f/24,23f/24,6f/24,out dep,out start,out end)&&dep.Date==now.Date&&end.Date==now.Date.AddDays(1),"Evening departure retains next-morning end");
Check(WorkJourneyWindowPolicy.TryProject(now,1f/24,2f/24,5f/24,out dep,out start,out end)&&dep.Date==now.Date.AddDays(1),"Workday's01:00departure belongs to following calendar date");
Check(WorkJourneyWindowPolicy.TryProject(now.Date.AddHours(2),1f/24,2f/24,5f/24,out dep,out start,out end)&&dep.Date==now.Date&&end>now.Date.AddHours(2),"Before03:00uses previous workday anchor and current-calendar early shift");
Check(WorkJourneyWindowPolicy.TryProject(now,3f/24,4f/24,12f/24,out dep,out start,out end)&&dep.Date==now.Date,"03:00boundary is inclusive on this workday");
foreach(float invalid in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity,-.1f,1f})
 Check(!WorkJourneyWindowPolicy.TryProject(now,invalid,.4f,.7f,out _,out _,out _),"Invalid projection clock rejected");
Check(!WorkJourneyWindowPolicy.TryProject(now,.4f,.7f,.6f,out _,out _,out _)&&!WorkJourneyWindowPolicy.TryProject(now,.4f,.4f,.4f,out _,out _,out _),"Reversed/zero-length shifts rejected");
Check(!WorkJourneyWindowPolicy.TryProject(DateTime.MaxValue,.8f,.9f,.2f,out _,out _,out _),"Projection cannot overflow DateTime");
var p=new PersistentWorkFailurePolicy();const long minute=TimeSpan.TicksPerMinute;
long baseTicks=new DateTime(2028,1,3,8,0,0).Ticks;
void Shift(int day,bool work=false,bool uncertain=false,bool protect=false,bool gap=false,bool ongoing=false,bool empty=true,bool partial=false)
{
 long departure=baseTicks+(day-21L)*TimeSpan.TicksPerDay,endAt=departure+8*TimeSpan.TicksPerHour;
 p.Begin(day,departure,endAt,endAt+TimeSpan.TicksPerHour);
 long first=partial?departure+5*minute:departure-60*minute;
 for(long t=first;t<=p.Until;t+=5*minute)
 {
  if(gap&&t>departure+2*TimeSpan.TicksPerHour&&t<departure+3*TimeSpan.TicksPerHour)continue;
  bool moment=t==departure+4*TimeSpan.TicksPerHour;
  p.Observe(t,work&&moment,uncertain&&moment,protect&&moment);
  if(empty&&t==departure+10*minute){p.Failure(t);p.Failure(t+minute);}
 }
 Check(p.FinalizeShift(p.Until,ongoing),"Completed shift finalizes once");
 Check(!p.FinalizeShift(p.Until+minute,ongoing),"Repeated finalization cannot double-count");
}
Shift(21);Check(p.QualifiedDays==1&&!p.Ready(p.Until),"One failed shift cannot quit");
Shift(22);Check(p.QualifiedDays==2&&!p.Ready(p.Until),"Two failed shifts cannot quit");
Shift(23);Check(p.QualifiedDays==3&&p.Ready(p.Until)&&!p.Ready(p.EligibleAfter-1),"Three fully observed unusable shifts reach guarded readiness after completion");
p.Scheduled=true;Check(!p.Ready(p.Until),"Already scheduled quit cannot repeat");
Shift(24,work:true);Check(p.QualifiedDays==0&&p.LastOutcome=="worked","Actual observed work arrival clears history");
Shift(25);Shift(26,uncertain:true);Check(p.QualifiedDays==0&&p.LastOutcome=="working-location-uncertain","Working elsewhere protects unresolved workplace relationships");
Shift(27);Shift(28,protect:true);Check(p.QualifiedDays==0&&p.LastOutcome=="protected-activity","Illness/meeting/hospital/engaged contexts disqualify the shift");
Shift(29);Shift(30,gap:true);Check(p.QualifiedDays==0&&p.LastOutcome=="incomplete-coverage","Missing observation interval breaks qualification");
Shift(31);Shift(32,ongoing:true);Check(p.QualifiedDays==0&&p.LastOutcome=="work-journey-still-active","Transit wait or pending/queued work journey cannot trigger quitting");
Shift(33);Shift(34,partial:true);Check(p.QualifiedDays==0,"Late admission cannot count as fully observed absence");
Shift(35);Shift(36,empty:false);Check(p.QualifiedDays==0&&p.LastOutcome=="no-unusable-path","No empty completed result is not a failed-route day");
Shift(37);p.Invalidate();Check(p.QualifiedDays==0,"Employer/property/role or schedule invalidation clears history");
p=new PersistentWorkFailurePolicy();Shift(21);Shift(21);Check(p.QualifiedDays==1,"Duplicate record for same scheduled workday cannot become another failed day");
p.Begin(22,baseTicks+TimeSpan.TicksPerDay,baseTicks+TimeSpan.TicksPerDay+8*TimeSpan.TicksPerHour,baseTicks+TimeSpan.TicksPerDay+9*TimeSpan.TicksPerHour);
p.Observe(p.Departure-TimeSpan.TicksPerHour,true,false,false);Check(p.QualifiedDays==0,"Positive exact work observed before departure still protects the worker");
var cooldown=new FailedEmployerCooldown();
Check(cooldown.Add(1,2,3,baseTicks)&&cooldown.Avoid(1,2,3,baseTicks),"Recently failed employer/property excluded for this citizen");
Check(!cooldown.Avoid(4,2,3,baseTicks)&&!cooldown.Avoid(1,4,3,baseTicks)&&!cooldown.Avoid(1,2,4,baseTicks),"Other applicants/employers and relocated workplace remain eligible");
Check(!cooldown.Add(1,2,3,baseTicks+minute),"Repeated scheduling cannot extend a live cooldown");
Check(!cooldown.Avoid(1,2,3,baseTicks+FailedEmployerCooldown.Duration),"Exclusion expires exactly after48game hours");
Check(!cooldown.Prune(baseTicks+FailedEmployerCooldown.Duration)&&cooldown.Entries.All(x=>x==null),"Expired exclusions release references and let ranking patch exit cheaply");
cooldown.Reset();for(int i=1;i<=64;i++)Check(cooldown.Add(i,2,3,baseTicks),"Bounded cooldown slot admitted");
Check(!cooldown.Add(65,2,3,baseTicks)&&cooldown.Entries.Count(x=>x!=null)==64,"Full cooldown storage fails closed without eviction");
Check(cooldown.Add(65,2,3,baseTicks+FailedEmployerCooldown.Duration),"Expired slots can be reclaimed");
cooldown.Reset();Check(cooldown.Entries.All(x=>x==null),"Session reset clears pilot exclusion history");
Console.WriteLine($"PASS {checks} production date projection, completed-shift qualification, success/protection/gap resets, distinct-day and rehire-exclusion checks.");
