using System;

namespace Time2Work.Utils
{
    internal readonly struct VisitorWarningPolicy
    {
        internal readonly short Normal, Small, Medium;
        private readonly double samplesPerDay;

        // The simulation still samples every 512 ticks, even on longer RT days.
        internal VisitorWarningPolicy(float delayDays, float factor, int updatesPerDay)
        {
            double samples = updatesPerDay * (factor > 0f ? (double)factor : 1d);
            samplesPerDay = samples;
            Normal = Count(samples * delayDays);
            Small = Math.Max(Normal, Count(samples * 2));
            Medium = Math.Max(Normal, Count(samples));
        }

        private static short Count(double value) =>
            (short)Math.Min(short.MaxValue, Math.Max(1d, Math.Ceiling(value)));

        // Samples represent fractions of the RT day. Keep only completed samples
        // at the new rate so a shorter day cannot round a pending warning up.
        // Existing warnings round up like the threshold, including outside active hours.
        internal static short Rescale(short counter, int oldTicks, int newTicks, bool warned = false)
        {
            if (counter <= 0) return 0;
            if (oldTicks <= 0 || newTicks <= 0 || oldTicks == newTicks) return counter;
            long samples = ((long)counter * newTicks + (warned ? oldTicks - 1 : 0)) / oldTicks;
            return samples >= short.MaxValue ? short.MaxValue : (short)samples;
        }

        internal short Delay(bool ordinaryPark, int capacity)
        {
            if (!ordinaryPark || capacity <= 0 || capacity > 50) return Normal;
            if (capacity <= 15) return 0;
            return capacity <= 25 ? Small : Medium;
        }

        // Preserve ordinary history across a short event. An event can accelerate a
        // warning only after a full normal delay of active hours within the event.
        internal bool UpdateDuringEvent(ref short counter, short ordinaryDelay, int present, bool active,
            float eventStart, float now, float openHour, float closeHour)
        {
            bool reached = Update(ref counter, ordinaryDelay == 0 ? Normal : ordinaryDelay, present, active);
            if (ordinaryDelay != 0 && reached) return true;
            if (counter < Normal) return false;
            double elapsed = ActiveDays(now, openHour, closeHour) - ActiveDays(eventStart, openHour, closeHour);
            return elapsed * samplesPerDay >= Normal;
        }

        // Integral of the daily opening window, including windows that wrap midnight.
        private static double ActiveDays(double time, double openHour, double closeHour)
        {
            double start = openHour / 24d, end = closeHour / 24d;
            if (end < start) end++;
            double offset = time - start;
            double days = Math.Floor(offset);
            return days * (end - start) + Math.Min(offset - days, end - start);
        }

        // Re-evaluate saved flags as well as new warnings after a policy or capacity change.
        internal static bool Update(ref short counter, short delay, int present, bool activeHours)
        {
            if (present > 0 || delay == 0)
            {
                counter = 0;
                return false;
            }
            if (activeHours && counter < delay) counter++;
            return counter >= delay;
        }
    }
}
