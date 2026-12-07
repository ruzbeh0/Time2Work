using System;

namespace Time2Work.Utils
{
    // Session-only diagnostic state. Never changes eligibility, schedules or ECS.
    internal sealed class WorkJourneyProbeLedger
    {
        internal const int ActiveCapacity = 96, WatchCapacity = 32, Capacity = ActiveCapacity + WatchCapacity;
        internal const long WatchTicks = 4 * TimeSpan.TicksPerDay;
        internal sealed class Entry
        {
            internal long Citizen, Employer, AdmittedTicks, DepartureTicks, StartTicks, EndTicks, ActiveUntil, WatchUntil;
            internal int Day, Sources, PathResults, EmptyPaths, FailedWorkdays, LastFailedDay = int.MinValue, LastSuccessDay = int.MinValue;
            internal float DepartureClock, StartClock, EndClock;
            internal readonly PersistentWorkFailurePolicy Employment=new PersistentWorkFailurePolicy();
            internal long Workplace;
            internal bool RoleKnown;
            internal int RoleLevel,RoleShift;
            internal bool Watch, PathSeen, ResultLogged, Bound, Working, Gap;
            internal long FirstSampleTicks, LastSampleTicks, FirstWorkingTicks;
            internal int Diversions, Stops;
            internal bool Diverting, Shopping;
            internal long DivertTarget, ShopBuilding, ShopFirstTicks;
            internal float ShopStart, ShopEnd, ShopLastElapsed;
        }
        internal readonly Entry[] Entries = new Entry[Capacity];
        internal int Rejected { get; private set; }
        internal Entry Find(long citizen)
        { foreach(var e in Entries) if(e != null && e.Citizen == citizen) return e; return null; }
        internal Entry Admit(long citizen,long employer,long now,long departure,long start,long end,int day,int sources)
        {
            if(citizen==0 || employer==0 || now<0 || departure<0 || start<departure || end<start || end> DateTime.MaxValue.Ticks-TimeSpan.TicksPerHour) return null;
            var e=Find(citizen);
            if(e!=null)
            {
                if(e.Employer!=employer) return null; // Caller logs/censors before replacement.
                e.Sources |= sources;
                return e;
            }
            int count=0,empty=-1;
            for(int i=0;i<Entries.Length;i++) { var item=Entries[i];if(item==null){if(empty<0)empty=i;}else if(!item.Watch)count++; }
            if(count>=ActiveCapacity || empty<0){Rejected++;return null;}
            e=new Entry{Citizen=citizen,Employer=employer,AdmittedTicks=now,Sources=sources};
            BeginShift(e,departure,start,end,day);Entries[empty]=e;return e;
        }
        internal static void BeginShift(Entry e,long departure,long start,long end,int day)
        {
            e.DepartureTicks=departure;e.StartTicks=start;e.EndTicks=end;e.Day=day;
            e.ActiveUntil=end+TimeSpan.TicksPerHour;
            e.Bound=e.Working=e.Gap=e.Diverting=e.Shopping=false;
            e.Diversions=e.Stops=0;e.FirstSampleTicks=e.LastSampleTicks=e.FirstWorkingTicks=0;
            e.DivertTarget=e.ShopBuilding=e.ShopFirstTicks=0;e.ShopStart=e.ShopEnd=e.ShopLastElapsed=0;
            e.Employment.Begin(day,departure,end,e.ActiveUntil);
            // Do not clear path-cycle deduplication at a clock/day boundary.
        }
        internal bool ObservePath(Entry e,bool present,bool pending,bool empty,bool countWorkday,int day,long now)
        {
            if(!present){e.PathSeen=e.ResultLogged=false;return false;}
            e.PathSeen=true;
            if(pending){e.ResultLogged=false;return false;}
            if(e.ResultLogged)return false;
            e.ResultLogged=true;e.PathResults++;
            if(empty)
            {
                e.EmptyPaths++;
                if(countWorkday && day>e.LastSuccessDay && day!=e.LastFailedDay)
                {e.FailedWorkdays++;e.LastFailedDay=day;}
                if(!e.Watch && CountWatches()<WatchCapacity && now<=DateTime.MaxValue.Ticks-WatchTicks)
                {e.Watch=true;e.WatchUntil=now+WatchTicks;}
            }
            return true;
        }
        internal static void Success(Entry e,int day,long now)
        {
            if(!e.Working)e.FirstWorkingTicks=now;
            e.Working=true;e.FailedWorkdays=0;e.LastSuccessDay=day;
        }
        internal int CountWatches(){int n=0;foreach(var e in Entries)if(e!=null&&e.Watch)n++;return n;}
        internal void Release(Entry entry)
        {for(int i=0;i<Entries.Length;i++)if(ReferenceEquals(Entries[i],entry)){Entries[i]=null;return;}}
        internal void Reset(){Array.Clear(Entries,0,Entries.Length);Rejected=0;}
    }
}
