using System;
using Time2Work.Utils;
using static Time2Work.Utils.LeisureDistrictDemandPolicy;

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}

static int CountRolls(float percent, float attraction, uint remaining)
{
    float chance = BaseChance(percent, attraction);
    int count = 0;
    for (int i = 0; i < 10000; i++)
        if (WantsDistrict((i + 0.5f) / 10000f, attraction, chance, 100, 100 + remaining, 24000)) count++;
    return count;
}

foreach (var (day, resident, tourist) in new[] { (0,250,1600), (1,200,1500), (2,300,1800), (3,350,1800) })
{
    Check(CountRolls(LeisureDemandPolicy.DailyValue(day, 2, 2.5f, 3, 3.5f), 0, 4000) == resident, "resident");
    Check(CountRolls(LeisureDemandPolicy.DailyValue(day, 15, 16, 18, 18), 0.30f, 4000) == tourist, "tourist");
}
Check(CountRolls(100, 0.30f, 4000) == 7000, "preserve tourist attractions");
Check(CountRolls(100, 0.30f, 1000) == 1750, "cap before time factor");
Check(CountRolls(100, 1, 4000) == 0, "all attractions");
foreach (float disabled in new[] { 0, -1, float.NaN, float.PositiveInfinity })
    Check(CountRolls(disabled, 0, 4000) == 0, "disabled");
foreach (var (ticks, expected) in new[] { (999u,0), (1000u,2500), (2000u,6000), (3000u,8500), (4000u,10000) })
    Check(CountRolls(100, 0, ticks) == expected, "time band");
Check(TimeFactor(10, 9, 24000) == 0 && TimeFactor(0, 2, 0) == 0, "expired or invalid budget");
Check(TimeFactor(0, 32768, 262144) == 0.85f, "scaled day");
var random = new Unity.Mathematics.Random(12345);
Check(ChooseIndex(0, ref random) == -1, "empty city falls back");
for (int mask = 1; mask < 16; mask++)
{
    int seen = 0;
    for (int i = 0; i < 256; i++)
        seen |= 1 << ChooseIndex(mask, ref random);
    Check(seen == mask, "available district types");
}
int sum = 0;
long bytes = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 1000000; i++)
    if (WantsDistrict(random.NextFloat(), 0.3f, 0.7f, 100, 5200, 24000))
        sum += ChooseIndex(13, ref random);
Check(GC.GetAllocatedBytesForCurrentThread() == bytes && sum > 0, "hot loop allocations");
Console.WriteLine("District demand checks passed, including 1,000,000 allocation-free rolls.");
