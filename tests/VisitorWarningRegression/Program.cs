using Time2Work.Utils;

int checks = 0;
ArrivalChecks.Run();
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    checks++;
}

foreach (float factor in new[] { 1f, 2f, 3.5f, 4.5f, 10f })
{
    var policy = new VisitorWarningPolicy(0.25f, factor, 512);
    Check(policy.Normal == 128 * factor, "Six RT hours");
    foreach (int capacity in new[] { -1, 0, 1, 10, 11, 15, 16, 25, 26, 50, 51, 100, 101 })
    {
        int hours = capacity switch { <= 0 => 6, <= 15 => 0, <= 25 => 48, <= 50 => 24, _ => 6 };
        short delay = policy.Delay(true, capacity);
        Check(delay == hours * 512 * factor / 24, $"Capacity {capacity}, factor {factor}");
        Check(policy.Delay(false, capacity) == policy.Normal, "Non-park keeps normal delay");
        short counter = 128;
        if (delay == 0)
        {
            Check(!VisitorWarningPolicy.Update(ref counter, delay, 0, true) && counter == 0, "Tiny park clears old warning");
            continue;
        }
        counter = (short)(delay - 1);
        Check(!VisitorWarningPolicy.Update(ref counter, delay, 0, false) && counter == delay - 1, "Night pauses counter");
        Check(VisitorWarningPolicy.Update(ref counter, delay, 0, true), "Threshold reached");
        Check(VisitorWarningPolicy.Update(ref counter, delay, 0, false), "Warning retained until arrival");
        Check(!VisitorWarningPolicy.Update(ref counter, delay, 1, false) && counter == 0, "One visitor clears warning");
    }
}
var rt = new VisitorWarningPolicy(0.25f, 4.5f, 512);
foreach (int capacity in new[] { 11, 15, 16, 25, 26, 50 })
{
    short prior = capacity <= 25 ? (short)2304 : (short)1152;
    short stored = prior;
    Check(!VisitorWarningPolicy.Update(ref stored, rt.Delay(true, capacity), 0, false),
        $"Old threshold clears on load for capacity {capacity}");
    Check(stored == (capacity <= 15 ? 0 : prior), $"Preserve eligible history at capacity {capacity}");
}
short old = 128;
Check(!VisitorWarningPolicy.Update(ref old, rt.Normal, 0, true) && old == 129, "Re-evaluate saved warning");
Check(new VisitorWarningPolicy(1.5f, 1f, 512).Medium == 768, "Respect longer prefab delays");
Check(new VisitorWarningPolicy(0.25f, 100f, 512).Small == short.MaxValue, "Bound serialized counter");

const int vanillaTicks = 262144, slowTicks = vanillaTicks * 9 / 2;
short shorter = VisitorWarningPolicy.Rescale(288, slowTicks, vanillaTicks);
Check(shorter == 64, "Three active hours retained on switching from 4.5x to 1x");
Check(!VisitorWarningPolicy.Update(ref shorter, 128, 0, true) && shorter == 65, "No premature warning on a shorter day");
short longer = VisitorWarningPolicy.Rescale(64, vanillaTicks, slowTicks);
Check(longer == 288, "Three active hours retained on switching from 1x to 4.5x");
for (int sample = 1; sample <= 288; sample++)
    Check(VisitorWarningPolicy.Update(ref longer, rt.Normal, 0, true) == (sample == 288),
        "Switching to 4.5x still warns after six total active hours");
Check(VisitorWarningPolicy.Rescale(575, slowTicks, vanillaTicks) == 127, "Partial sample never triggers early");
Check(VisitorWarningPolicy.Rescale(576, slowTicks, vanillaTicks) == 128, "Completed warning survives rescaling");
Check(VisitorWarningPolicy.Rescale(5120, 10 * vanillaTicks, slowTicks) == 2304, "Scale one day of history without integer overflow");
Check(VisitorWarningPolicy.Rescale(0, vanillaTicks, slowTicks) == 0, "Empty history stays empty");
Check(VisitorWarningPolicy.Rescale(-1, vanillaTicks, slowTicks) == 0, "Reject negative history");
Check(VisitorWarningPolicy.Rescale(7, 0, slowTicks) == 7 && VisitorWarningPolicy.Rescale(7, vanillaTicks, -1) == 7,
    "Unknown day length preserves history");
Check(VisitorWarningPolicy.Rescale(42, slowTicks, slowTicks) == 42, "Unchanged day length preserves history");
Check(VisitorWarningPolicy.Rescale(short.MaxValue, 1, int.MaxValue) == short.MaxValue, "Saturate scaled counts safely");
int fractionalTicks = (int)(vanillaTicks * 1.1f);
var fractional = new VisitorWarningPolicy(.25f, (float)fractionalTicks / vanillaTicks, 512);
short warned = VisitorWarningPolicy.Rescale(rt.Normal, slowTicks, fractionalTicks, true);
Check(VisitorWarningPolicy.Update(ref warned, fractional.Normal, 0, false), "Existing warning survives fractional change overnight");
short pending = rt.Normal;
Check(!rt.UpdateDuringEvent(ref pending, rt.Small, 0, true, .25f, .25f, 6, 23),
    "Six pre-event hours cannot trigger a warning at the event start");
Check(!rt.UpdateDuringEvent(ref pending, rt.Small, 0, true, .25f, .49f, 6, 23),
    "Keep the event grace period through its first six active hours");
Check(rt.UpdateDuringEvent(ref pending, rt.Small, 0, true, .25f, .5f, 6, 23),
    "A long empty event can warn once its full delay expires");
Check(!rt.UpdateDuringEvent(ref pending, rt.Small, 1, true, .25f, .51f, 6, 23) && pending == 0,
    "Arrival during an event resets both conditions");
Check(!rt.UpdateDuringEvent(ref pending, rt.Small, 0, true, .25f, .52f, 6, 23),
    "A long-running event still needs an uninterrupted empty streak");
pending = rt.Normal;
Check(!rt.UpdateDuringEvent(ref pending, rt.Medium, 0, true, .875f, 1.25f, 6, 23),
    "The overnight closure does not count toward event grace");
Check(rt.UpdateDuringEvent(ref pending, rt.Medium, 0, true, .875f, 1.5f, 6, 23),
    "Active hours accumulate on both sides of the closure");
pending = rt.Normal;
Check(rt.UpdateDuringEvent(ref pending, 0, 0, true, .875f, 1.125f, 20, 6),
    "Overnight opening hours can span midnight at a tiny event venue");
Check(!VisitorWarningPolicy.Update(ref pending, 0, 0, true) && pending == 0,
    "Tiny park clears the event warning after the event ends");
pending = rt.Small;
Check(rt.UpdateDuringEvent(ref pending, rt.Small, 0, true, .25f, .25f, 6, 23),
    "A valid ordinary warning survives the event start");
pending = rt.Normal;
Check(!rt.UpdateDuringEvent(ref pending, rt.Small, 0, false, 0, 2, 6, 6),
    "Equal opening and closing hours have no active time");
Console.WriteLine($"PASS: {checks} visitor warning checks");
