using Time2Work.Utils;

internal static class ArrivalChecks
{
    internal static void Run()
    {
        if (VisitorArrivalPolicy.NeedsCheck(0, false))
            throw new Exception("Skip occupancy lookups when there is no streak or warning");
        if (!VisitorArrivalPolicy.NeedsCheck(0, true) || !VisitorArrivalPolicy.NeedsCheck(128, true))
            throw new Exception("An existing warning must still check for arrivals");

        short counter = 127;
        if (!VisitorArrivalPolicy.NeedsCheck(counter, false))
            throw new Exception("A pending streak must check for arrivals");
        if (VisitorArrivalPolicy.ResetOnArrival(ref counter, 0) || counter != 127)
            throw new Exception("Intermediate empty checks must not change the streak");
        if (!VisitorArrivalPolicy.ResetOnArrival(ref counter, 1) || counter != 0)
            throw new Exception("One brief visit must break the empty streak");
        if (VisitorWarningPolicy.Update(ref counter, 128, 0, true) || counter != 1)
            throw new Exception("The next empty sample must start a new streak");
        Console.WriteLine("PASS: 6 intermediate visitor arrival checks");
    }
}
