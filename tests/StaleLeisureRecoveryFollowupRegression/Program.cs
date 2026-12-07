using Time2Work.Utils;

int checks = 0;
void Check(bool condition, string why) { if (!condition) throw new Exception(why); checks++; }
long Key(int index, int version=1)=>((long)version<<32)|(uint)index;
const long hour=TimeSpan.TicksPerHour, minute=TimeSpan.TicksPerMinute;
long now=new DateTime(2028,1,4,7,45,0).Ticks;
long citizen=Key(42,3),actor=Key(99,2),building=Key(100),employer=Key(101);
var tracker=new StaleLeisureRecoveryFollowup();
StaleLeisureRecoveryFollowup.Entry Entry()=>tracker.Entries.Single(e=>e!=null);
StaleLeisureRecoveryFollowup.Observation Snapshot(long target=0)=>new(){
 CitizenAvailable=true, EmployerKey=employer, HasActor=true, ActorKey=actor,
 BuildingKey=building, ActorTargetKey=target
};
Check(tracker.Entries.Length==32&&StaleLeisureRecoveryFollowup.Capacity==32,"Storage has exactly32 fixed slots");
Check(tracker.Record(citizen,actor,building,employer,now,8f/24,16f/24),"Recovery accepted");
var entry=Entry();
Check(entry.Citizen==citizen&&entry.Actor==actor&&entry.Building==building&&entry.Employer==employer,"Initial full entity identities retained");
Check(entry.Samples==0&&!entry.HasObservation&&!entry.Finished&&!entry.Expired&&!entry.WorkingObserved&&entry.CensorReason==string.Empty,"Recovery alone creates no work progress");
Check(Math.Abs((entry.EndTicks-new DateTime(2028,1,4,16,0,0).Ticks)/(double)minute)<.001&&
 Math.Abs((entry.ExpiresTicks-entry.EndTicks)/(double)hour-1)<.001,"TTL follows next recorded shift end plus one hour");
var snapshot=Snapshot(building);
tracker.Observe(entry,now,in snapshot);
Check(entry.Samples==1&&entry.LastActor==actor&&entry.LastActorTarget==building&&!entry.WorkingObserved,"First leisure snapshot is not success");
tracker.Observe(entry,now,in snapshot);
Check(entry.Samples==1,"Duplicate timestamp does not inflate sample count");
snapshot.QueuedWorkMatchesEmployer=true; snapshot.QueuedWorkTargetKey=employer;
tracker.Observe(entry,now+5*minute,in snapshot);
Check(entry.QueuedWorkObserved&&!entry.WorkBoundObserved&&!entry.WorkingObserved&&entry.FirstQueuedWorkTicks==now+5*minute,"Queued work is retained separately from departure and arrival");
Check(entry.Outcome=="queued-without-observed-work-bound-or-working","Queue-only outcome is explicit");
snapshot.QueuedWorkMatchesEmployer=false; snapshot.QueuedWorkTargetKey=0;
snapshot.ActorTargetKey=building; snapshot.ActorTargetMatchesEmployer=true;
tracker.Observe(entry,now+10*minute,in snapshot);
Check(entry.ActorTargetingEmployerObserved&&entry.LastActorTarget==building&&entry.FirstActorTargetingEmployerTicks==now+10*minute,
 "Resolved actor target can match the employer without raw key equality");
Check(entry.QueuedWorkObserved&&entry.LastQueuedWorkTarget==employer,"Already-consumed queue disappearance does not erase earlier positive evidence");
snapshot.WorkBound=true;
tracker.Observe(entry,now+15*minute,in snapshot);
Check(entry.WorkBoundObserved&&!entry.WorkingObserved&&!entry.Finished&&entry.FirstWorkBoundTicks==now+15*minute,"Work-bound purpose alone is not arrival");
Check(entry.Outcome=="work-bound-without-observed-working","Work-bound-only outcome is explicit");
snapshot.ActorKey=Key(99,3); snapshot.ActorTargetKey=employer;
tracker.Observe(entry,now+20*minute,in snapshot);
Check(entry.ActorChanges==1,"Actor version changes count as a different actor");
snapshot.ActorTargetKey=Key(102);
tracker.Observe(entry,now+25*minute,in snapshot);
Check(entry.TargetChanges==1,"Retargeting the same actor is recorded independently");
snapshot.HasActor=false; snapshot.ActorTargetMatchesEmployer=false;
tracker.Observe(entry,now+30*minute,in snapshot);
Check(!entry.HasActor&&entry.LastActor==0&&entry.LastActorTarget==0&&!entry.WorkingObserved,"Actor disappearance is not an arrival");
snapshot.HasActor=true;snapshot.ActorKey=Key(103);snapshot.ActorTargetKey=employer;
tracker.Observe(entry,now+35*minute,in snapshot);
Check(entry.ActorChanges==1,"An absent-actor interval is not continuous actor-change evidence");
long originalExpiry=entry.ExpiresTicks,originalRecovery=entry.RecoveredTicks;
Check(tracker.Record(citizen,Key(104),Key(105),employer,now+40*minute,9f/24,18f/24),"Repeat recovery deduplicates");
Check(ReferenceEquals(entry,Entry())&&entry.RecoveredTicks==originalRecovery&&entry.ExpiresTicks==originalExpiry&&entry.Actor==actor&&entry.Building==building&&entry.RecoveryCount==2&&entry.WorkBoundObserved,
 "Repeat recovery preserves original identity/deadline/outcomes");
snapshot.WorkingAtResolvedEmployer=true;
tracker.Observe(entry,now+45*minute,in snapshot);
Check(entry.WorkingObserved&&entry.Finished&&!entry.Expired&&entry.CensorReason==string.Empty&&entry.FirstWorkingTicks==now+45*minute,"Observed actual working ends the follow-up successfully");
Check(entry.Outcome=="observed-working-at-recorded-employer","Success label requires actual working evidence");
Check(!tracker.Record(citizen,actor,building,employer,now+50*minute,8f/24,16f/24),"Finished result cannot be silently displaced");
tracker.Release(entry);Check(tracker.Entries.All(e=>e==null),"Explicit release returns slot after caller logs outcome");
tracker.Reset();

tracker.Record(citizen,actor,building,employer,now,8f/24,16f/24);entry=Entry();
snapshot=Snapshot();snapshot.HasActor=false;snapshot.ActorKey=0;snapshot.ActorTargetMatchesEmployer=true;
snapshot.QueuedWorkMatchesEmployer=true;snapshot.QueuedWorkTargetKey=0;
tracker.Observe(entry,now,in snapshot);
Check(!entry.ActorTargetingEmployerObserved&&!entry.QueuedWorkObserved&&!entry.WorkingObserved,
 "Inconsistent absent actor or empty queue target cannot fabricate work progress");
tracker.Reset();tracker.Record(citizen,actor,building,employer,now,8f/24,16f/24);entry=Entry();
snapshot=Snapshot();snapshot.ActorKey=Key(99,3);tracker.Observe(entry,now,in snapshot);
Check(entry.ActorChanges==1,"First observed replacement actor retains change evidence from recovery identity");
tracker.Reset();

// Missing snapshots, changed jobs and clock rewinds are censored, not failures.
Check(tracker.Record(citizen,actor,building,employer,now,8f/24,16f/24),"Fresh cohort after reset");entry=Entry();
snapshot=Snapshot();snapshot.CitizenAvailable=false;snapshot.WorkingAtResolvedEmployer=true;
tracker.Observe(entry,now,in snapshot);
Check(entry.Finished&&entry.CensorReason=="citizen-or-worker-missing"&&!entry.WorkingObserved&&!entry.Expired,"Unavailable citizen/worker cannot fabricate success");
tracker.Reset();tracker.Record(citizen,actor,building,employer,now,8f/24,16f/24);entry=Entry();snapshot=Snapshot();snapshot.EmployerKey=Key(101,2);snapshot.WorkingAtResolvedEmployer=true;
tracker.Observe(entry,now,in snapshot);
Check(entry.Finished&&entry.CensorReason=="employer-changed"&&!entry.WorkingObserved,"Employer version change censors before attendance attribution");
tracker.Reset();tracker.Record(citizen,actor,building,employer,now,8f/24,16f/24);entry=Entry();snapshot=Snapshot();
tracker.Observe(entry,now+11*minute,in snapshot);
Check(entry.SampleGap,"Late first observation exposes unobserved interval");
tracker.Observe(entry,now+22*minute,in snapshot);
Check(entry.SampleGap,"Later sampling gap stays marked");
Check(tracker.AdvanceClock(now+21*minute),"Backward clock detected");
Check(entry.Finished&&entry.CensorReason=="clock-rewind"&&!entry.Expired&&tracker.Entries.Contains(entry),"Clock rewind retains explicit censored result for logging");

tracker.Reset();tracker.Record(citizen,actor,building,employer,now,8f/24,16f/24);entry=Entry();
tracker.AdvanceClock(entry.ExpiresTicks-1);
Check(!entry.Finished&&!entry.Expired,"Last tick before expiry remains active");
tracker.AdvanceClock(entry.ExpiresTicks);
Check(entry.Finished&&entry.Expired&&entry.CensorReason==string.Empty&&!entry.WorkingObserved,"TTL expiry is explicit and does not claim missed attendance");
Check(entry.Outcome=="no-work-progress-observed","No sampled progress has observational label");

// Midnight/wrapped schedule clocks affect diagnostics only, never simulation.
tracker.Reset();long night=new DateTime(2028,1,4,23,30,0).Ticks;
tracker.Record(citizen,actor,building,employer,night,23f/24,6f/24);entry=Entry();
Check(entry.EndTicks==new DateTime(2028,1,5,6,0,0).Ticks&&entry.ExpiresTicks==new DateTime(2028,1,5,7,0,0).Ticks,"Overnight end uses next calendar date");
Check(!tracker.AdvanceClock(new DateTime(2028,1,5,0,0,0).Ticks)&&!entry.Finished,"Midnight alone does not reset a follow-up");
tracker.Reset();tracker.Record(citizen,actor,building,employer,now,-.05f,1.25f);entry=Entry();
Check(Math.Abs(entry.DepartureClock-.95f)<.00001&&entry.EndClock==.25f&&entry.RawDepartureClock==-.05f&&entry.RawEndClock==1.25f,"Wrapped finite clocks are interpreted diagnostically with original values retained");
Check(entry.ExpiresTicks-now<=StaleLeisureRecoveryFollowup.MaximumWindowTicks,"Deadline cannot exceed26h bound");
tracker.Reset();tracker.Record(citizen,actor,building,employer,now,.25f,-float.Epsilon);entry=Entry();
Check(entry.EndClock>=0&&entry.EndClock<1,"Near-boundary rounding cannot produce out-of-range normalized clock");
tracker.Reset();long nearMax=DateTime.MaxValue.Ticks-5*minute;
Check(tracker.Record(citizen,actor,building,employer,nearMax,.1f,.9f),"Near maximum calendar time remains representable");
Check(Entry().ExpiresTicks<=DateTime.MaxValue.Ticks&&Entry().ExpiresTicks>=nearMax,"Expiry addition never overflows date ticks");

// Capacity and identity ownership never turn into an unbounded population cache.
tracker.Reset();
for(int i=0;i<32;i++)Check(tracker.Record(Key(i+1),actor,building,employer,now,.3f,.8f),"Bounded slot accepted");
var owned=tracker.Entries.ToArray();
bool rejected=true;for(int i=0;i<10000;i++)rejected&=!tracker.Record(Key(i+100),actor,building,employer,now,.3f,.8f);
Check(rejected&&tracker.Entries.SequenceEqual(owned),"Ten thousand candidates cannot grow storage or evict existing records");
tracker.Release(new StaleLeisureRecoveryFollowup.Entry{Citizen=owned[0].Citizen});
Check(tracker.Entries.SequenceEqual(owned),"An unowned entry with same citizen key cannot release the actual record");
snapshot=Snapshot();snapshot.WorkingAtResolvedEmployer=true;
var foreign=new StaleLeisureRecoveryFollowup.Entry{Citizen=citizen};tracker.Observe(foreign,now,in snapshot);
Check(!foreign.HasObservation&&!foreign.Finished,"An unowned observation target is ignored");
tracker.Release(owned[0]);
Check(tracker.Record(Key(1,2),actor,building,employer,now,.3f,.8f),"Recycled citizen index with new version can use released slot");
Check(tracker.Entries.Count(e=>e!=null)==32&&tracker.Entries.Any(e=>e.Citizen==Key(1,2))&&!tracker.Entries.Any(e=>e.Citizen==Key(1)),"Entity versions stay distinct");
tracker.Reset();Check(tracker.Entries.All(e=>e==null)&&!tracker.AdvanceClock(now-1),"City reset releases records and clock ownership");
foreach(float invalid in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity})
 Check(!tracker.Record(citizen,actor,building,employer,now,invalid,.8f)&&!tracker.Record(citizen,actor,building,employer,now,.3f,invalid),"Nonfinite schedule clocks rejected");
Check(!tracker.Record(0,actor,building,employer,now,.3f,.8f)&&!tracker.Record(citizen,actor,building,0,now,.3f,.8f)&&
 !tracker.Record(citizen,actor,building,employer,-1,.3f,.8f)&&!tracker.Record(citizen,actor,building,employer,long.MaxValue,.3f,.8f),"Missing identities and invalid calendar ticks rejected");

tracker.Reset();tracker.Record(citizen,actor,building,employer,now,.3f,.8f);entry=Entry();snapshot=Snapshot(building);
tracker.Observe(entry,now,in snapshot);
long allocatedBefore=GC.GetAllocatedBytesForCurrentThread();
for(int i=1;i<=10000;i++)tracker.Observe(entry,now+i,in snapshot);
Check(GC.GetAllocatedBytesForCurrentThread()==allocatedBefore,"Repeated production observations perform no managed allocation");
Check(entry.Samples==10001&&!entry.SampleGap&&!entry.Finished,"Allocation check actually exercised live tracking");
// Property relocation is diagnostic evidence, never an employer identity change
// or automatic onsite attendance. Repeated recovery keeps the original property.
tracker.Reset();
Check(tracker.Record(citizen,actor,building,employer,now,.3f,.8f,Key(201,4)),"Recovery accepts original resolved workplace identity");
entry=Entry();
Check(entry.InitialWorkplace==Key(201,4),"Original resolved property includes entity version");
Check(tracker.Record(citizen,actor,building,employer,now+minute,.3f,.8f,Key(202)),"Repeated recovery can retain property evidence");
Check(entry.InitialWorkplace==Key(201,4),"Repeated recovery cannot overwrite initial resolved workplace");
snapshot=Snapshot();snapshot.BuildingKey=Key(203);snapshot.WorkBound=true;
tracker.Observe(entry,now+5*minute,in snapshot);
Check(!entry.WorkingObserved&&!entry.Finished&&entry.CensorReason==string.Empty,"Different property alone neither fabricates attendance nor censors unchanged employer");
Console.WriteLine($"PASS {checks} bounded recovery-followup identity, timestamp, queue/target/work evidence, censoring and lifetime checks. No ECS/world/jobs or logging executed.");
