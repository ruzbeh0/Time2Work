using System;

namespace Time2Work.Utils
{
    // Managed, session-only pilot policy. Counts completed observed shifts,
    // not result attempts. No ECS/clock/RNG access or simulation side effects.
    internal sealed class PersistentWorkFailurePolicy
    {
        internal const int Threshold=3;
        internal long Departure,End,Until,First,Last,EligibleAfter;
        internal int Day,QualifiedDays,LastQualifiedDay=int.MinValue;
        internal bool EmptyPath,WorkSeen,Uncertain,Protected,Gap,Finalized,Scheduled;
        internal string LastOutcome="unobserved";
        internal void Begin(int day,long departure,long end,long until)
        {
            Day=day;Departure=departure;End=end;Until=until;First=Last=0;
            EmptyPath=WorkSeen=Uncertain=Protected=Gap=Finalized=Scheduled=false;
        }
        internal void Observe(long now,bool exactWorking,bool uncertainWorking,bool protectedActivity)
        {
            // A positive working observation at any time protects the worker.
            if(exactWorking||uncertainWorking)QualifiedDays=0;
            if(now<Departure-TimeSpan.TicksPerHour||now>Until+TimeSpan.FromMinutes(5).Ticks)return;
            if(First==0)First=now;
            if(Last!=0&&now-Last>TimeSpan.FromMinutes(10).Ticks)Gap=true;
            Last=now;
            WorkSeen|=exactWorking;Uncertain|=uncertainWorking;Protected|=protectedActivity;
        }
        internal void Failure(long now){if(!Finalized&&now>=Departure&&now<=End)EmptyPath=true;}
        internal bool FinalizeShift(long now,bool ongoingWork)
        {
            if(Finalized||now<Until)return false;
            Finalized=true;
            bool covered=First!=0&&First<=Departure&&Last>=End&&!Gap;
            bool qualifies=covered&&EmptyPath&&!WorkSeen&&!Uncertain&&!Protected&&!ongoingWork;
            LastOutcome=qualifies?"fully-observed-unusable-workday":WorkSeen?"worked":Uncertain?"working-location-uncertain":Protected?"protected-activity":ongoingWork?"work-journey-still-active":!covered?"incomplete-coverage":"no-unusable-path";
            if(qualifies)
            {
                if(Day!=LastQualifiedDay){QualifiedDays++;LastQualifiedDay=Day;EligibleAfter=now;}
            }
            else QualifiedDays=0;
            return true;
        }
        internal bool Ready(long now)=>!Scheduled&&QualifiedDays>=Threshold&&now>=EligibleAfter;
        internal void Invalidate(){QualifiedDays=0;Uncertain=true;}
    }
}
