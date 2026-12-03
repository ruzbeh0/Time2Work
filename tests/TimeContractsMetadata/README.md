# Installed-game metadata and happiness IL checks

Run from the RealisticTrips repository root:

```powershell
dotnet run --project tests/TimeContractsMetadata/TimeContractsMetadata.csproj --configuration Release
```

The .NET 11 harness references the actual installed 1.6.5f1 Game/Unity assemblies and links production GameApiCompatibility and HappinessTimeDataPatchContract. Dependency assemblies resolve from the installed Managed folder; no Unity systems or objects are constructed.

Four checks pass: the current visitor/leisure metadata/private time-budget fields and native happiness OnUpdate's exactly-one m_TimeData store pass preflight; the production insertion helper adds one correction call for the validated field; missing/duplicate target sequences fail explicitly. Actual native method bytes are parsed without initializing Harmony detours. The insertion checks use a synthetic instruction sequence containing the actual validated field, and do not execute a patched method.

At game startup GameApiCompatibility also walks the mod assembly's declarative HarmonyPatch targets before RT disables native systems. The standalone harness contains only the validator and contract helper, so it does not establish all final mod patch targets or dynamic TargetMethod callbacks. Those remain game-startup/integration validation. The transpiler checks its actual incoming instruction list again before insertion, including when other mods have transpiled it.

The harness does not install Harmony or run game simulation. The game uses the existing pinned Harmony 2.2.2 on Unity Mono; its detour runtime is not assumed compatible with .NET 11, which is why this smoke reads metadata/IL without initializing detours.
