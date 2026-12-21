using Game.Areas;
using Game.Buildings;
using Game.Prefabs;
using Time2Work;
using Time2Work.Systems;
using Time2Work.Utils;
using Unity.Entities;

int checks = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
Check(Enumerable.Range(0, 24).All(hour => ParkNightCostPolicy.ShouldWaive(hour) == (hour == 23 || hour < 6)),
    "Park relief covers exactly 23:00–05:59 for every hour");
Check(!ParkNightCostPolicy.ShouldWaive(-1) && !ParkNightCostPolicy.ShouldWaive(24), "Invalid hours never activate park relief");
Check(Enumerable.Range(0, 24).All(hour => ParkNightCostPolicy.GlobalReduction(hour, 30) == (hour == 23 || hour <= 6 ? 30 : 0)),
    "Legacy general relief retains 06:00–06:59 as well as 23:00–05:59");
Check(ParkNightCostPolicy.GlobalReduction(1, -10) == 0 && ParkNightCostPolicy.GlobalReduction(1, 110) == 100,
    "General percentage clamps to zero and one hundred");
Check(ParkNightCostPolicy.RelativeParkFactor(30, 100) == 0f && ParkNightCostPolicy.RelativeParkFactor(30, 0) == 1f,
    "Full park relief waives monetary costs; disabled relief preserves the general discount");
Check(Math.Abs(ParkNightCostPolicy.RelativeParkFactor(30, 50) * 70f - 50f) < .0001f,
    "Fifty percent total park relief is not stacked with the existing thirty percent discount");
Check(ParkNightCostPolicy.RelativeParkFactor(-10, 150) == 0f && ParkNightCostPolicy.RelativeParkFactor(150, -10) == 1f,
    "Out-of-range percentages clamp without negative or infinite factors");
bool gridValid = true;
for (int general = 0; general <= 100; general++)
for (int park = 0; park <= 100; park++)
{
    float factor = ParkNightCostPolicy.RelativeParkFactor(general, park);
    gridValid &= float.IsFinite(factor) && factor >= 0f && factor <= 1f &&
        Math.Abs((100 - general) * factor - (100 - Math.Max(general, park))) < .0001f;
}
Check(gridValid, "All 10,201 percentage pairs preserve the stronger relief without stacking");

var world = new World(); var clock = new Time2WorkTimeSystem { Hour = 23 }; world.Add(clock);
Check(ParkNightCostPolicy.TryGetReductions(world, out int global, out int specific) && global == 30 && specific == 100,
    "Nighttime settings are read through the production policy");
clock.Hour = 6;
Check(!ParkNightCostPolicy.TryGetReductions(world, out global, out specific) && global == 30 && specific == 0,
    "At 06:00 park relief ends while general relief remains available");
clock.Hour = 12;
Check(!ParkNightCostPolicy.TryGetReductions(world, out global, out specific) && global == 0 && specific == 0,
    "Midday relief is disabled");
clock.Hour = 23; Mod.m_Setting.park_expenses_night_reduction = -5;
Check(ParkNightCostPolicy.TryGetReductions(world, out global, out specific) && specific == 0, "Park setting clamps below zero");
Mod.m_Setting.park_expenses_night_reduction = 105;
Check(ParkNightCostPolicy.TryGetReductions(world, out global, out specific) && specific == 100, "Park setting clamps above one hundred");
Mod.m_Setting = null;
Check(!ParkNightCostPolicy.TryGetReductions(world, out global, out specific) && global == 0 && specific == 0,
    "Missing settings disable both reductions");
Mod.m_Setting = new(); world.IsCreated = false;
Check(!ParkNightCostPolicy.TryGetReductions(world, out global, out specific), "Disposed world is safe");
world.IsCreated = true;
Check(!ParkNightCostPolicy.TryGetReductions(null, out global, out specific) &&
    !ParkNightCostPolicy.TryGetReductions(new World(), out global, out specific), "Absent world or clock is safe");

var manager = new EntityManager(world);
var building = new Entity(1); var prefab = new Entity(2); var parkService = new Entity(3); var district = new Entity(4);
manager.Set(prefab, new ParkData());
Check(!ParkNightCostPolicy.IsEligible(building, prefab, manager), "Park prefab without public city-service upkeep is excluded");
manager.Set(building, new CityServiceUpkeep());
Check(ParkNightCostPolicy.IsEligible(building, prefab, manager), "Public park prefab is eligible outside a park district");
var amenity = new Entity(5); var amenityPrefab = new Entity(6);
manager.Set(amenity, new CityServiceUpkeep()); manager.Set(amenityPrefab, new ServiceObjectData { m_Service = parkService });
manager.Set(amenity, new CurrentOverlayDistrict { m_District = district }); manager.Set(district, new LeisureDistrict());
Check(!ParkNightCostPolicy.IsEligible(amenity, amenityPrefab, manager), "Missing park service singleton is safe");
world.Add(new ParkNightCostCollectionSystem { ParkServicePrefab = parkService });
Check(ParkNightCostPolicy.IsEligible(amenity, amenityPrefab, manager), "Public park-service amenity in a park district is eligible");
var otherAmenity = new Entity(7); manager.Set(otherAmenity, new CityServiceUpkeep());
Check(!ParkNightCostPolicy.IsEligible(otherAmenity, amenityPrefab, manager), "Park-service facility outside a park district is excluded");
manager.Set(otherAmenity, new CurrentOverlayDistrict { m_District = new Entity(8) });
Check(!ParkNightCostPolicy.IsEligible(otherAmenity, amenityPrefab, manager), "Non-park overlay district is excluded");
var privateVenue = new Entity(9); manager.Set(privateVenue, new CurrentOverlayDistrict { m_District = district });
Check(!ParkNightCostPolicy.IsEligible(privateVenue, amenityPrefab, manager), "Private venue in park district is excluded");
var otherServicePrefab = new Entity(10); manager.Set(otherServicePrefab, new ServiceObjectData { m_Service = new Entity(11) });
Check(!ParkNightCostPolicy.IsEligible(amenity, otherServicePrefab, manager), "Unrelated public city service in park district is excluded");
int writes = manager.WriteCount;
ParkNightCostPolicy.IsEligible(amenity, amenityPrefab, manager);
Check(manager.WriteCount == writes, "Eligibility does not mutate entity state or prefabs");

Check(ParkNightCostPolicy.DayFactor(0.5f) == 1 && ParkNightCostPolicy.DayFactor(1) == 1 &&
    ParkNightCostPolicy.DayFactor(float.NaN) == 1 && ParkNightCostPolicy.DayFactor(float.PositiveInfinity) == 1,
    "Invalid or faster clocks do not inflate or zero district costs");
Mod.m_Setting = new() { slow_time_factor = 4.5f };
clock.Hour = 12;
Check(Math.Abs(ParkNightCostPolicy.LandFactor(world) * 4.5f - 1f) < .00001f, "Long day land rate");
clock.Hour = 23;
Check(ParkNightCostPolicy.LandFactor(world) == 0, "Full night waiver survives normalization");
Mod.m_Setting.park_expenses_night_reduction = 40;
Check(Math.Abs(ParkNightCostPolicy.LandFactor(world) * 4.5f - .6f) < .00001f, "Partial relief composed once");
Mod.m_Setting.scale_park_district_costs = false;
Check(ParkNightCostPolicy.DistrictFactor == 1f, "Opt-out restores prior rates");
var boundaryWorld = new World(); var boundaryClock = new Time2WorkTimeSystem { Hour = 12 }; boundaryWorld.Add(boundaryClock);
var boundary = new ParkNightLandBoundarySystem(); boundary.Initialize(boundaryWorld);
var nativeLand = boundaryWorld.GetExistingSystemManaged<Game.Simulation.DistrictUpkeepSystem>();
var nativeEconomy = boundaryWorld.GetExistingSystemManaged<Game.Simulation.LeisureDistrictEconomySystem>();
Mod.m_Setting = new(); boundary.Tick();
Check(nativeLand.Updates == 1 && nativeEconomy.Updates == 1, "Initial boundary pass refreshes native land and forecast writers");
boundary.Tick(); boundary.Tick();
Check(nativeLand.Updates == 1 && nativeEconomy.Updates == 1, "Stable daytime policy performs no repeated native updates");
boundaryClock.Hour = 23; boundary.Tick();
Check(nativeLand.Updates == 2 && nativeEconomy.Updates == 2, "23:00 closing refreshes both native writers immediately");
boundary.Tick();
Check(nativeLand.Updates == 2 && nativeEconomy.Updates == 2, "Stable overnight policy performs no repeated native updates");
Mod.m_Setting.park_expenses_night_reduction = 50; boundary.Tick();
Check(nativeLand.Updates == 3 && nativeEconomy.Updates == 3, "Changing park relief refreshes both writers once");
Mod.m_Setting.service_expenses_night_reduction = 40; boundary.Tick();
Check(nativeLand.Updates == 3 && nativeEconomy.Updates == 4, "Changing only general relief refreshes forecasts without recomputing land");
boundaryClock.Hour = 6; boundary.Tick();
Check(nativeLand.Updates == 4 && nativeEconomy.Updates == 5, "06:00 reopening restores raw land and forecasts immediately");
boundaryClock.Hour = 7; boundary.Tick();
Check(nativeLand.Updates == 4 && nativeEconomy.Updates == 6, "07:00 general relief end refreshes forecasts without recomputing unchanged land");
boundaryClock.Hour = 23; nativeLand.Enabled = false; boundary.Tick();
Check(nativeLand.Updates == 4 && nativeEconomy.Updates == 6, "Disabled native land owner is respected");
nativeLand.Enabled = true; nativeEconomy.Enabled = false; boundary.Tick();
Check(nativeLand.Updates == 4 && nativeEconomy.Updates == 6, "Disabled native economy owner is respected");
nativeEconomy.Enabled = true; boundary.Tick();
Check(nativeLand.Updates == 5 && nativeEconomy.Updates == 7, "Deferred boundary change refreshes after both native owners are enabled");
boundary.Restore();
Check(nativeLand.Updates == 6 && nativeEconomy.Updates == 8, "Teardown rebuilds both raw native values once after patch removal");
boundary.Restore();
Check(nativeLand.Updates == 6 && nativeEconomy.Updates == 8, "Repeated teardown is idempotent");
boundary.Tick(); boundary.Preload(); boundary.Restore();
Check(nativeLand.Updates == 7 && nativeEconomy.Updates == 9, "Preload clears previous-city restoration state");
boundary.Tick(); boundaryWorld.QueriesEmpty = true; boundary.Restore();
Check(nativeLand.Updates == 8 && nativeEconomy.Updates == 10, "Teardown skips unavailable city data");
boundaryWorld.QueriesEmpty = false; boundaryWorld.IsCreated = false; boundary.Restore();
Check(nativeLand.Updates == 8 && nativeEconomy.Updates == 10, "Teardown skips a disposed world");
boundaryWorld.IsCreated = true;
Mod.m_Setting.slow_time_factor = 4.5f;
boundary.Tick(); boundary.Tick();
Check(nativeLand.Updates == 9 && nativeEconomy.Updates == 11, "Changing scale refreshes once");
Mod.m_Setting.scale_park_district_costs = false;
boundary.Tick(); boundary.Tick();
Check(nativeLand.Updates == 10 && nativeEconomy.Updates == 12, "Disabling normalization refreshes once");
Console.WriteLine($"PASS: {checks} production park-night policy checks, including every hour and all 10,201 percentage pairs (engine contract doubles).");
