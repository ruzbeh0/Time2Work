using System;
using System.Collections.Generic;

namespace Time2Work.Utils
{
    internal static class StaleLeisureWorkPolicy
    {
        internal const int Capacity = 128;
        internal const int BatchCapacity = 32;
        internal static bool InitialWindow(float time, float departure, float end, int ticksPerDay)
        {
            if (!WorkScheduleTimePolicy.IsClock(time) || !WorkScheduleTimePolicy.IsClock(departure) ||
                !WorkScheduleTimePolicy.IsClock(end) || departure == end || ticksPerDay <= 0) return false;
            bool work = departure >= end ? time >= departure || time <= end : time >= departure && time <= end;
            double elapsed = time - (double)departure;
            if (elapsed < 0) elapsed++;
            // Preserve the native 0.03 gate, allowing at least a full worker
            // chunk cycle (16*16 frames) plus slack before it closes.
            double margin = Math.Max(1d / 1440d, 512d / ticksPerDay);
            return work && elapsed <= .03 - margin;
        }
    }

    // Session-only bounded evidence. Every guarded observation must remain
    // eligible; a missed bucket or a changed arrival/schedule breaks stability.
    internal sealed class StaleLeisureWorkTracker
    {
        internal readonly struct Identity : IEquatable<Identity>
        {
            internal readonly long Citizen, Actor, Building, Target, Lane, Employer, Workplace;
            internal readonly int Day, Level, Shift, Version, WorkType;
            internal readonly float Departure, Start, End, LunchStart, LunchEnd;
            internal readonly bool Remote;
            internal Identity(long citizen, long actor, long building, long target, long lane, long employer,
                int day, int level, int shift, float departure, float start, float end, long workplace=0,
                int version=0, int workType=0, float lunchStart=0, float lunchEnd=0, bool remote=false)
            { Citizen=citizen; Actor=actor; Building=building; Target=target; Lane=lane; Employer=employer;
                Day=day; Level=level; Shift=shift; Departure=departure; Start=start; End=end;
                Workplace=workplace;Version=version;WorkType=workType;LunchStart=lunchStart;LunchEnd=lunchEnd;Remote=remote; }
            public bool Equals(Identity x) => Citizen==x.Citizen&&Actor==x.Actor&&Building==x.Building&&Target==x.Target&&Lane==x.Lane&&Employer==x.Employer&&
                Day==x.Day&&Level==x.Level&&Shift==x.Shift&&Departure==x.Departure&&Start==x.Start&&End==x.End&&
                Workplace==x.Workplace&&Version==x.Version&&WorkType==x.WorkType&&LunchStart==x.LunchStart&&LunchEnd==x.LunchEnd&&Remote==x.Remote;
        }
        private struct Observation { internal Identity Value; internal long Ticks; internal bool Used; }
        private Dictionary<long,Observation> m_Previous = new Dictionary<long,Observation>(StaleLeisureWorkPolicy.Capacity);
        private Dictionary<long,Observation> m_Current = new Dictionary<long,Observation>(StaleLeisureWorkPolicy.Capacity);
        private readonly Dictionary<long,Observation> m_Recovered = new Dictionary<long,Observation>(StaleLeisureWorkPolicy.Capacity);
        private readonly List<long> m_Expired = new List<long>(StaleLeisureWorkPolicy.Capacity);
        private long m_Last = -1, m_Now;
        private int m_ReservedNew;
        internal int Count => m_Current.Count;
        internal void Begin(long now)
        {
            m_ReservedNew=0;
            if (now <= m_Last) m_Recovered.Clear();
            m_Expired.Clear();
            foreach (var entry in m_Recovered) if (now-entry.Value.Ticks>TimeSpan.FromHours(26).Ticks) m_Expired.Add(entry.Key);
            foreach (long key in m_Expired) m_Recovered.Remove(key);
            if (m_Last >= 0 && now > m_Last && now-m_Last <= TimeSpan.FromMinutes(7).Ticks)
            { var old=m_Previous; m_Previous=m_Current; m_Current=old; }
            else m_Previous.Clear();
            m_Current.Clear(); m_Now=m_Last=now;
        }
        internal bool Observe(in Identity identity)
        {
            if (m_Recovered.TryGetValue(identity.Citizen,out var used) && used.Value.Day==identity.Day &&
                used.Value.Employer==identity.Employer && used.Value.Departure==identity.Departure) return false;
            bool newKey=!m_Recovered.ContainsKey(identity.Citizen);
            if (m_Recovered.Count+m_ReservedNew>=StaleLeisureWorkPolicy.Capacity && newKey) return false;
            if (m_Current.ContainsKey(identity.Citizen) || m_Current.Count>=StaleLeisureWorkPolicy.Capacity) return false;
            bool ready=m_Previous.TryGetValue(identity.Citizen,out var previous) && previous.Value.Equals(identity) &&
                !previous.Used && m_Now-previous.Ticks>=TimeSpan.FromMinutes(4).Ticks;
            if(ready&&newKey)m_ReservedNew++;
            m_Current.Add(identity.Citizen,new Observation{Value=identity,Ticks=m_Now,Used=false});
            return ready;
        }
        internal void Commit(in Identity identity)
        {
            if(!m_Recovered.ContainsKey(identity.Citizen)&&m_ReservedNew>0)m_ReservedNew--;
            m_Recovered[identity.Citizen]=new Observation {Value=identity,Ticks=m_Now,Used=true};
        }
        internal void Reset() { m_Previous.Clear();m_Current.Clear();m_Recovered.Clear();m_ReservedNew=0;m_Last=-1; }
    }
}
