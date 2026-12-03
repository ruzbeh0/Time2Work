using System;

namespace Time2Work.Utils
{
    internal static class SpecialEventSchedulePolicy
    {
        internal static bool IsNewYearsEve(DateTime date, int daysPerYear)
            => daysPerYear > 0 && date.DayOfYear == daysPerYear;

        internal static bool IsPreparationDue(bool initialized, int preparedDay, int currentDay,
            int hour, int minute, bool providersChanged)
            => !initialized || providersChanged || (preparedDay != currentDay && (hour > 3 || hour == 3 && minute >= 4));
    }
}
