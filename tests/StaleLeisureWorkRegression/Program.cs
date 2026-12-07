using Time2Work.Utils;
using Identity=Time2Work.Utils.StaleLeisureWorkTracker.Identity;

int checks=0;
void Check(bool value,string why){if(!value)throw new Exception(why);checks++;}
long Minute(double value)=>TimeSpan.FromMinutes(value).Ticks;
long origin=new DateTime(2028,1,4,7,0,0).Ticks;
const int nativeDay=262144,rtDay=1179648;
bool Window(float t,float departure=.3f,float end=.7f,int day=rtDay)=>StaleLeisureWorkPolicy.InitialWindow(t,departure,end,day);
Check(Window(.3f),"A normal shift's exact departure opens the recovery gate");
Check(Window(.31f),"A normal initial work window is eligible");
Check(!Window(.299f),"A not-yet-open window cannot be recovered early");
Check(!Window(.34f),"Recovery never expands the user's existing departure cutoff");
Check(!Window(.8f),"An ended normal shift cannot trigger catch-up work");
Check(Window(.995f,.99f,.2f)&&Window(.005f,.99f,.2f),"Overnight initial windows work on both sides of midnight");
Check(!Window(.1f,.99f,.2f),"Overnight shift being active does not reopen its expired initial gate");
Check(!Window(.98f,.99f,.2f),"Overnight departure is not anticipated");
foreach(int day in new[]{nativeDay,rtDay,100000,10000000})
{
 double margin=Math.Max(1d/1440,512d/day);
 Check(Window((float)(.3+.03-margin-.00001),.3f,.7f,day),"Clock-scaled margin retains an earlier usable gate");
 Check(!Window((float)(.3+.03-margin+.00001),.3f,.7f,day),"Insufficient native worker-cycle margin rejects a late repair");
 Check(!Window(.3299f,.3f,.7f,day),"The last fraction of the native gate is reserved for the existing worker system");
}
Check(!Window(.3f,.3f,.7f,100),"A pathological clock too short for the safety margin disables recovery");
foreach(float invalid in new[]{float.NaN,float.NegativeInfinity,float.PositiveInfinity,-.01f,1f})
{
 Check(!Window(invalid),"Invalid current clock is rejected");
 Check(!Window(.31f,invalid),"Invalid departure clock is rejected");
 Check(!Window(.31f,.3f,invalid),"Invalid end clock is rejected");
}
Check(!Window(.3f,.3f,.3f)&&!Window(.3f,.3f,.7f,0)&&!Window(.3f,.3f,.7f,-1),"Equal bounds and missing day length are not valid recovery windows");
Check(WorkScheduleTimePolicy.NormalizeEnd(-.1f)>.89f&&WorkScheduleTimePolicy.NormalizeEnd(-.1f)<.91f,"Previously negative saved end is a late-day clock, not a fabricated new departure");

Identity Id(long citizen=1,long actor=2,long building=3,long target=3,long lane=4,long employer=5,
 int day=22,int level=1,int shift=0,float departure=.3f,float start=.31f,float end=.7f,
 long workplace=6,int version=2,int workType=1,float lunchStart=.5f,float lunchEnd=.55f,bool remote=false)
 =>new(citizen,actor,building,target,lane,employer,day,level,shift,departure,start,end,workplace,version,workType,lunchStart,lunchEnd,remote);
var identity=Id();
foreach(double delta in new[]{4d,5d,7d})
{
 var tracker=new StaleLeisureWorkTracker();tracker.Begin(origin);
 Check(!tracker.Observe(in identity),"A single eligible snapshot never triggers a removal");
 tracker.Begin(origin+Minute(delta));Check(tracker.Observe(in identity),"Matching two observations four-to-seven minutes apart become ready");
 Check(!tracker.Observe(in identity),"Repeated observation in the same pass does not enqueue a duplicate");
}
foreach(double delta in new[]{0d,2d,3.99d,7.01d,10d})
{
 var tracker=new StaleLeisureWorkTracker();tracker.Begin(origin);tracker.Observe(in identity);tracker.Begin(origin+Minute(delta));
 Check(!tracker.Observe(in identity),"Duplicate/too-soon/missed-bucket observations cannot certify stability");
}
var variants=new[]{
 Id(citizen:(2L<<32)|1),Id(actor:(2L<<32)|2),Id(building:13),Id(target:13),Id(lane:14),Id(employer:15),
 Id(day:23),Id(level:2),Id(shift:1),Id(departure:.301f),Id(start:.311f),Id(end:.701f),
 Id(workplace:16),Id(version:3),Id(workType:2),Id(lunchStart:.501f),Id(lunchEnd:.551f),Id(remote:true)
};
foreach(var changed in variants)
{
 var tracker=new StaleLeisureWorkTracker();tracker.Begin(origin);tracker.Observe(in identity);tracker.Begin(origin+Minute(5));
 Check(!tracker.Observe(in changed),"Citizen/actor version, lane, employer, destination or schedule change breaks continuity");
 tracker.Begin(origin+Minute(10));Check(tracker.Observe(in changed),"Changed identity requires its own new stable pair");
}
{
 var tracker=new StaleLeisureWorkTracker();tracker.Begin(origin);tracker.Observe(in identity);
 tracker.Begin(origin+Minute(5)); // Candidate is absent/ineligible in this pass.
 tracker.Begin(origin+Minute(10));Check(!tracker.Observe(in identity),"A failed guard/missing candidate between passes resets continuity");
 tracker.Begin(origin+Minute(15));Check(tracker.Observe(in identity),"A returning candidate can establish fresh evidence");tracker.Commit(in identity);
 tracker.Begin(origin+Minute(20));Check(!tracker.Observe(in identity),"Committed recovery cannot repeat for the same assignment/day");
 var newActor=Id(actor:100);Check(!tracker.Observe(in newActor),"New actor does not bypass the same-day committed recovery guard");
 tracker.Begin(origin+Minute(25));var nextDay=Id(day:23);Check(!tracker.Observe(in nextDay),"A new day still requires a new stable pair");
 tracker.Begin(origin+Minute(30));Check(tracker.Observe(in nextDay),"The next day can be recovered after fresh evidence");tracker.Commit(in nextDay);
 tracker.Begin(origin+Minute(25));Check(!tracker.Observe(in nextDay),"Clock rewind clears prior evidence");
 tracker.Begin(origin+Minute(30));Check(tracker.Observe(in nextDay),"Rewind starts a new session-local evidence sequence");tracker.Commit(in nextDay);
 tracker.Reset();tracker.Begin(origin+Minute(35));Check(!tracker.Observe(in nextDay),"City reset discards stable and committed identities");
}
{
 var tracker=new StaleLeisureWorkTracker();tracker.Begin(origin);
 for(int i=1;i<=128;i++){var id=Id(citizen:i);Check(!tracker.Observe(in id),"Capacity admission never authorizes a first sample");}
 var extra=Id(citizen:129);Check(!tracker.Observe(in extra)&&tracker.Count==128,"Active tracking is bounded at128 and overflow fails closed");
 tracker.Begin(origin+Minute(5));
 for(int i=1;i<=128;i++){var id=Id(citizen:i);Check(tracker.Observe(in id),"Every admitted candidate retains continuity at full capacity");tracker.Commit(in id);}
 tracker.Begin(origin+Minute(10));Check(!tracker.Observe(in extra)&&tracker.Count==0,"Full committed ledger fails closed instead of allocating or forgetting protection");
 tracker.Begin(origin+Minute(5)+TimeSpan.FromHours(26).Ticks);Check(!tracker.Observe(in extra)&&tracker.Count==0,"Committed identities remain protected at exactly26hours");
 tracker.Begin(origin+Minute(5)+TimeSpan.FromHours(26).Ticks+1);Check(!tracker.Observe(in extra)&&tracker.Count==1,"Expired26hour ledger entries are pruned and new first observations admitted");
}
{
 var tracker=new StaleLeisureWorkTracker();tracker.Begin(origin);
 for(int i=1;i<=127;i++){var id=Id(citizen:i);tracker.Observe(in id);}
 tracker.Begin(origin+Minute(5));int seeded=0;
 for(int i=1;i<=127;i++){var id=Id(citizen:i);if(tracker.Observe(in id)){tracker.Commit(in id);seeded++;}}
 Check(seeded==127,"Near-full ledger is populated through actual stable observations and commits");
 tracker.Begin(origin+Minute(10));
 for(int i=1000;i<1032;i++){var id=Id(citizen:i);tracker.Observe(in id);}
 Check(tracker.Count==32,"All32 first observations fit while the committed ledger has one remaining slot");
 tracker.Begin(origin+Minute(15));var pending=new List<Identity>();
 for(int i=1000;i<1032;i++){var id=Id(citizen:i);if(tracker.Observe(in id))pending.Add(id);}
 Check(pending.Count==1,"A whole batch observed before any commit reserves only the one available ledger slot");
 Check(tracker.Count==1,"Rejected ready candidates do not accumulate beyond the reserved ledger capacity");
 foreach(var id in pending)tracker.Commit(in id);
 var extra=Id(citizen:2000);Check(!tracker.Observe(in extra)&&tracker.Count==1,"Commit consumes the reservation and further same-pass candidates fail closed");
 tracker.Begin(origin+Minute(20));Check(!tracker.Observe(in extra)&&tracker.Count==0,"The ledger stays bounded at128 after the batched commit and next pass");
}
{
 var tracker=new StaleLeisureWorkTracker();long time=origin;
 for(int i=0;i<100;i++){tracker.Begin(time);tracker.Observe(in identity);time+=Minute(5);}
 long before=GC.GetAllocatedBytesForCurrentThread();
 for(int i=0;i<1000;i++){tracker.Begin(time);tracker.Observe(in identity);time+=Minute(5);}
 Check(GC.GetAllocatedBytesForCurrentThread()==before,"Steady bounded observation swapping allocates no per-citizen/pass managed storage");
}
Console.WriteLine($"PASS {checks} production initial-gate, overnight/margin, identity stability, once-per-assignment/day, bounded capacity/expiry and allocation checks. No game/world/jobs executed. Lunch and ECS guard eligibility belong to the managed system, not this clock policy.");
