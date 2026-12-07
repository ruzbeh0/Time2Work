using Time2Work.Utils;
using Identity=Time2Work.Utils.StaleLeisureWorkTracker.Identity;

int checks=0;
void Check(bool condition,string why){if(!condition)throw new Exception(why);checks++;}
long At(int hour,int minute=0)=>new DateTime(2028,1,4,hour,minute,0).Ticks;
float Clock(int hour,int minute=0)=>(hour*60+minute)/1440f;
const int rtDay=1179648;
bool Gate(int hour,int minute=0)=>StaleLeisureWorkPolicy.InitialWindow(Clock(hour,minute),Clock(12,51),Clock(17,6),rtDay);
var empty=new AbandonedWorkTripPolicy.Evidence();
Check(AbandonedWorkTripPolicy.HasNoJourney(in empty),"Logged no-actor/no-path/no-queue/disabled-arrival case is eligible evidence");
foreach(var blocked in new[]{
 new AbandonedWorkTripPolicy.Evidence{ActorOrVehicle=true},
 new AbandonedWorkTripPolicy.Evidence{CitizenPath=true},
 new AbandonedWorkTripPolicy.Evidence{ArrivalPending=true},
 new AbandonedWorkTripPolicy.Evidence{ProtectedActivity=true},
 new AbandonedWorkTripPolicy.Evidence{ActiveVisit=true},
 new AbandonedWorkTripPolicy.Evidence{QueuedTrips=1},
 new AbandonedWorkTripPolicy.Evidence{QueuedTrips=-1}})
 Check(!AbandonedWorkTripPolicy.HasNoJourney(in blocked),"An active/uncertain context or nonempty queue vetoes recovery even with no visible actor");
Check(!Gate(12,50)&&Gate(12,55)&&Gate(13,0),"Captured January4departure12:51can be retried after12:55/13:00stable observations");
Check(!Gate(13,35)&&!Gate(17,0)&&!Gate(18,0),"Neither a late active shift nor a six-hour stale purpose can reopen the missed initial gate");
foreach(int ticks in new[]{262144,rtDay,100000,10000000})
{
 Check(StaleLeisureWorkPolicy.InitialWindow(.995f,.99f,.2f,ticks),"Night-shift initial admission before midnight");
 Check(StaleLeisureWorkPolicy.InitialWindow(.005f,.99f,.2f,ticks),"Night-shift initial admission after midnight");
 Check(!StaleLeisureWorkPolicy.InitialWindow(.04f,.99f,.2f,ticks),"Night-shift cutoff is not extended");
}
Identity Id(long citizen=1,long building=2,long employer=3,int day=22,float departure=12.85f/24f)=>
 new Identity(citizen,0,building,0,0,employer,day,2,0,departure,13.65f/24f,17.1f/24f,4,1,0,-1,-1,false);
var tracker=new StaleLeisureWorkTracker();var identity=Id();
tracker.Begin(At(12,55));Check(!tracker.Observe(in identity),"One snapshot cannot authorize mutation");
tracker.Begin(At(13,0));Check(tracker.Observe(in identity),"Two consecutive stable snapshots within gate authorize one candidate");
tracker.Commit(in identity);tracker.Begin(At(13,5));Check(!tracker.Observe(in identity),"A recovered assignment cannot be repeatedly reset that workday");
tracker.Reset();tracker.Begin(At(12,55));tracker.Observe(in identity);tracker.Begin(At(13,10));Check(!tracker.Observe(in identity),"A missed observation resets stability");
foreach(var changed in new[]{Id(building:9),Id(employer:9),Id(day:23),Id(departure:.54f)})
{
 tracker.Reset();tracker.Begin(At(12,55));tracker.Observe(in identity);tracker.Begin(At(13,0));
 Check(!tracker.Observe(in changed),"Changed location/employer/workday/schedule cannot inherit evidence");
}
tracker.Reset();tracker.Begin(At(12,55));tracker.Observe(in identity);tracker.Begin(At(13,0)); // Protected snapshot is not observed.
tracker.Begin(At(13,5));Check(!tracker.Observe(in identity),"A protected intermediate sample breaks consecutive eligibility");
var follow=new StaleLeisureRecoveryFollowup();
Check(follow.Record(1,0,2,3,At(13),Clock(12,51),Clock(17,6),4),"Null initial actor is supported by the bounded followup");
var e=follow.Entries.Single(x=>x!=null)!;
var observation=new StaleLeisureRecoveryFollowup.Observation{CitizenAvailable=true,EmployerKey=3,HasActor=true,ActorKey=5,BuildingKey=0,WorkBound=true,ActorTargetMatchesEmployer=true};
follow.Observe(e,At(13,5),in observation);
Check(e.WorkBoundObserved&&!e.WorkingObserved&&!e.Finished,"Replacement actor/departure is progress, not attendance");
observation.BuildingKey=9;observation.WorkingAtResolvedEmployer=false;
follow.Observe(e,At(13,10),in observation);Check(!e.WorkingObserved,"Working elsewhere is not promoted to assigned-site attendance");
observation.BuildingKey=4;observation.WorkingAtResolvedEmployer=true;
follow.Observe(e,At(13,15),in observation);Check(e.WorkingObserved&&e.Finished,"Exact-site Working completes recovery followup");
follow.Reset();Check(follow.Entries.All(x=>x==null),"City load/session reset releases all followup entries");
Console.WriteLine($"PASS {checks} captured abandoned-work evidence, active-context vetoes, unchanged departure windows, stable-identity recovery and null-actor followup checks.");
