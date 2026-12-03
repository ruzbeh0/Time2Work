# Leisure demand and event attendance policies

Run from the RealisticTrips repository root:

```powershell
dotnet run --project tests/LeisurePoliciesRegression/LeisurePoliciesRegression.csproj --configuration Release
```

The 77 checks link the production `SpecialEventAttendancePolicy`, `LeisureDemandPolicy` and `LeisureCrowdForecastPolicy` helpers and use the installed Unity.Mathematics assembly. Only the three `SpecialEventData` fields read by the event policy are doubled. They test event-day/window boundaries, overnight demand/attendance/departure, unlimited/bounded/native admission, unchanged physical-ride capacity, reservation versus present occupancy, RT day-type settings, safe frequency/dwell values, invalid/stale claims, bounded arrival weighting, invalid/overdue arrival timestamps, conservative departures and separation of forecast costs from actual admission limits.

The selector uses these tested capacity/forecast decisions. Unlimited mode skips its attendance hard rejection and occupancy/reservation pathfind penalties only for the active event venue instance (or a provider renting that venue). It retains real occupancy/inbound counts and does not change shared prefab capacities, global pathfind settings, physical ride capacity, service stock, fees, trip budgets or visit cleanup. Ordinary requests now use the same rebased selector so the lightweight crowd forecast applies outside events too. Arrival snapshots are transient and are refreshed at each accepted destination; unknown, mismatched, replanning and overdue estimates retain full claims.

These tests do not execute the complete selector, ECS jobs, Harmony or a game save. The new selector/state-machine code is rebased on locally decompiled 1.6.5f1; the root migration's official Release build passed Unity/Burst processing. Live lifecycle, attendance and performance validation remain pending. The separate migration notes list retained RT deviations, the native debug panel's stale inbound-cache limitation, and live test scenarios.
