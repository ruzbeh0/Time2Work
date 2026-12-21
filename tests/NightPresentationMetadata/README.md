# Installed-game notification metadata and accessor checks

Run from the repository root:

```powershell
dotnet run --project tests/NightPresentationMetadata/NightPresentationMetadata.csproj --configuration Release
```

The .NET 11 harness compiles the production ParkVisitorNotificationsPatch and ParkNightCostsPatch against the actual installed Game/Unity assemblies and pinned Harmony 2.2.2. It initializes the notification field accessor, protected visible setter, district-query accessor, and ECS dependency getter/setter. It verifies installed field/property signatures and parses native NotificationsSection.OnUpdate IL to confirm both producer jobs complete before the managed postfix. No Unity world, system, NativeList, job, or Harmony patch is created or executed.

The harness selects Harmony's managed Cecil dynamic-code generator because its legacy default DynamicMethod generator is incompatible with the standalone .NET 11 host. This validates accessor binding and installed metadata; it does not validate Unity Mono detours, other mods' transpilers/postfix ordering, actual rendering, or simulation. The system reference required to compile the UI postfix is a never-instantiated stub; its behavior is covered by TimeUiRegression instead.

