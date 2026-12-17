# Installed-game metadata and happiness IL checks

Run from the RealisticTrips repository root:

```powershell
dotnet run --project tests/TimeContractsMetadata/TimeContractsMetadata.csproj --configuration Release
```

The .NET 11 harness references the installed Game/Unity assemblies and links production GameApiCompatibility and HappinessTimeDataPatchContract. Dependency assemblies resolve from the installed Managed folder. The harness constructs no Unity systems or objects.

The harness checks the required game contracts and separately verifies the original happiness method's single m_TimeData store. It exercises the production transpiler helper with the installed vanilla field and synthetic MapExt2 job structs for modes A through D. A successful insertion moves branch labels to the correction call. Missing, duplicate, mixed, or unrecognized targets must leave the instruction stream intact and issue one warning.

At game startup GameApiCompatibility also walks the mod assembly's declarative HarmonyPatch targets before RT disables native systems. The standalone harness contains only the validator and contract helper, so it does not establish all final mod patch targets or dynamic TargetMethod callbacks. Those remain game-startup/integration validation. The transpiler checks its actual incoming instruction list again before insertion, including when other mods have transpiled it.

The harness does not install Harmony or run game simulation. The game uses the existing pinned Harmony 2.2.2 on Unity Mono; its detour runtime is not assumed compatible with .NET 11, which is why this smoke reads metadata/IL without initializing detours.
