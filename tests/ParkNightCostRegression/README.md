# Park night-cost policy and boundary regression checks

```powershell
dotnet run --project tests/ParkNightCostRegression/ParkNightCostRegression.csproj --configuration Release
```

The harness links production ParkNightCostPolicy and ParkNightLandBoundarySystem against small engine contract doubles. It exercises every hour, invalid hours, all 10,201 percentage combinations, clamp limits, non-stacking relief, the general discount's legacy 06:00–06:59 window, eligibility for public parks and park-service amenities, exclusion of private/unrelated venues, and missing settings/world/clock.

Boundary tests execute the actual production OnUpdate and Restore methods. They verify immediate 23:00, 06:00 and 07:00 recalculation, no repeated native updates while policy is stable, setting changes, disabled native owners and deferred retry, idempotent restoration, preload reset, and safe restoration with missing city data or a disposed world. They count native-writer calls through doubles; they do not run Unity systems or simulate city finances.

ParkNightCostContracts independently checks the actual post-processed mod and installed game assemblies, including production setting defaults and the native job/cash contracts.
