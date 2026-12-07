using System;

namespace Time2Work.Utils
{
    internal sealed class FailedEmployerCooldown
    {
        internal const int Capacity=64;
        internal const long Duration=2*TimeSpan.TicksPerDay;
        internal sealed class Record
        {
            internal long Citizen,Employer,Workplace,Expires;
            internal bool UnemploymentObserved,ReemploymentObserved,ArrivalObserved,MissLogged;
            internal long NewEmployer;
        }
        internal readonly Record[] Entries=new Record[Capacity];
        internal bool Add(long citizen,long employer,long workplace,long now)
        {
            if(citizen==0||employer==0||workplace==0||now>DateTime.MaxValue.Ticks-Duration)return false;
            for(int i=0;i<Entries.Length;i++)
            {
                var r=Entries[i];if(r!=null&&now>=r.Expires)Entries[i]=null;
                else if(r!=null&&r.Citizen==citizen)return false;
            }
            for(int i=0;i<Entries.Length;i++)if(Entries[i]==null)
            {Entries[i]=new Record{Citizen=citizen,Employer=employer,Workplace=workplace,Expires=now+Duration};return true;}
            return false;
        }
        internal bool Avoid(long citizen,long employer,long workplace,long now)
        {
            var r=Find(citizen,now);return r!=null&&r.Employer==employer&&r.Workplace==workplace;
        }
        internal Record Find(long citizen,long now)
        {foreach(var r in Entries)if(r!=null&&r.Citizen==citizen&&now<r.Expires)return r;return null;}
        internal bool Prune(long now)
        {
            bool any=false;
            for(int i=0;i<Entries.Length;i++)if(Entries[i]!=null)
            {if(now>=Entries[i].Expires)Entries[i]=null;else any=true;}
            return any;
        }
        internal void Reset()=>Array.Clear(Entries,0,Entries.Length);
    }
}
