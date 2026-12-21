namespace Time2Work.Utils
{
    internal static class VisitorArrivalPolicy
    {
        // A brief visit between full samples also breaks a pending empty streak.
        internal static bool NeedsCheck(short counter, bool warned) => counter != 0 || warned;

        internal static bool ResetOnArrival(ref short counter, int present)
        {
            if (present <= 0) return false;
            counter = 0;
            return true;
        }
    }
}
