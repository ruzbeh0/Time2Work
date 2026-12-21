using System;
using System.Diagnostics;
using Time2Work.Utils;

// Native same-district, meeting, service and amenity checks run independently.
static bool Eligible(bool round, bool districtRequest, bool sameType, bool inDistrict, bool closed)
    => LeisureDestinationPolicy.AllowsType(round, districtRequest, sameType)
        && LeisureDestinationPolicy.AllowsLocation(round, districtRequest, inDistrict, closed);

static void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
}

foreach (bool same in new[] { true, false })
{
    Check(Eligible(false, false, same, false, false) == same, "ordinary type");
    Check(!Eligible(false, false, same, true, false), "incidental round");
    Check(!Eligible(false, true, same, false, false), "district request outside");
    Check(Eligible(false, true, same, true, false), "flexible district entry");
    Check(!Eligible(false, true, same, true, true), "closed district entry");
    Check(Eligible(true, false, same, true, false), "internal ordinary retarget");
    Check(Eligible(true, true, same, true, true), "native handling of existing round");
    Check(LeisureDestinationPolicy.BiasEvent(same, true) == same, "event type mismatch");
    Check(!LeisureDestinationPolicy.BiasEvent(same, false), "event outside demand window");
}

static int Filter(int count)
{
    int accepted = 0;
    for (int i = 0; i < count; ++i)
    {
        if (Eligible(false, false, i % 5 == 0, i % 7 == 0, false))
            ++accepted;
    }
    return accepted;
}

Filter(100000);
var timer = Stopwatch.StartNew();
long startBytes = GC.GetAllocatedBytesForCurrentThread();
int kept = Filter(7000000);
long bytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
timer.Stop();
Check(kept == 1200000, "synthetic ordinary candidate count");
Check(bytes == 0, "destination filter allocated");
Console.WriteLine($"PASS. Synthetic managed filter: {kept}/7000000 kept, {bytes} bytes allocated in {timer.Elapsed.TotalMilliseconds:F1} ms.");
