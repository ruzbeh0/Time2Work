# Final assembly and installed-game night-cost contracts

Run against the official post-processed Release build:

```powershell
dotnet run --project tests/ParkNightCostContracts/ParkNightCostContracts.csproj --configuration Release -- C:/path/to/Time2Work.dll
```

An optional second argument supplies the installed game's Managed directory. Mono.Cecil reads the final mod and installed game/Unity assemblies without loading or executing them.

Checks cover actual Harmony target signatures and named arguments; cached accessor contracts; the single shared-buffer writer; read-only component, prefab, employee and usage inputs; writes restricted to collected monetary costs and land upkeep; a disposed temporary scratch list and no retained native containers; native expense-array dependencies reaching actual city cash application; production 100% setting defaults; valid native phase anchors; and restoration after Harmony removal.

These checks complement the linked production policy/system tests in ParkNightCostRegression and actual pinned-Harmony accessor binding in NightPresentationMetadata. They establish compiled contracts and mutation boundaries, not live Unity job safety, Burst runtime execution, mod ordering or rendered results.
