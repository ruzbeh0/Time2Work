using System;

namespace Time2Work.Utils
{
    internal static class WorkJourneyWindowPolicy
    {
        // RT refreshes workdays at03:00. A new watch's01:00 departure belongs
        // to the following calendar date;07:00/22:00 belong to this workday.
        // Unlike a late-admission window, this can project more than1hour ahead.
        internal static bool TryProject(DateTime now,float departure,float start,float end,
            out DateTime departs,out DateTime starts,out DateTime finishes)
        {
            departs=starts=finishes=default;
            if(!Clock(departure)||!Clock(start)||!Clock(end))return false;
            double untilStart=Forward(departure,start),untilEnd=Forward(departure,end);
            if(untilEnd<=1e-6||untilEnd>=1-1e-6||untilStart>untilEnd)return false;
            try
            {
                DateTime anchor=now.Date.AddDays(now.Hour<3?-1:0);
                departs=anchor.AddDays(departure+(departure<3d/24d?1:0));
                starts=departs.AddDays(untilStart);finishes=departs.AddDays(untilEnd);
                return finishes.Ticks<=DateTime.MaxValue.Ticks-TimeSpan.TicksPerHour;
            }
            catch(ArgumentOutOfRangeException){departs=starts=finishes=default;return false;}
        }
        private static bool Clock(float x)=>!float.IsNaN(x)&&!float.IsInfinity(x)&&x>=0&&x<1;
        private static double Forward(float a,float b){double d=(double)b-a;return d<0?d+1:d;}
    }
}
