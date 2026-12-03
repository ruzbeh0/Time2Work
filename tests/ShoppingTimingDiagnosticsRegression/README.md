Run from the repository root after building the mod:

```powershell
dotnet run --project tests/ShoppingTimingDiagnosticsRegression/ShoppingTimingDiagnosticsRegression.csproj -- "C:\absolute\path\to\newly\built\Time2Work.dll"
```

The program links the actual production duration policy and diagnostic watchlist and uses installed Unity.Mathematics. PEReader checks the compiled shopping-arrival caller clamps after Gaussian sampling and before constructing Shopper. Reflection-only IL inspection checks diagnostic methods remain managed, retain no native collection fields, contain no direct ECS mutation, register all25 optional lookups read-only, and register them before dependency completion. It loads game metadata for those checks but executes no game methods. Passing `--policies-only` instead of the assembly path deliberately skips all compiled caller/observer checks and prints the limitation.

Coverage includes the former negative-duration/full-day-wrap reproduction; zero, positive, nonfinite and oversized samples; midnight crossing; diagnostic time-bound validity; fixed storage and category quotas; duplicate identities; distinct entity versions; original observation preservation; and reset/reuse. No ECS world, job, native Unity call or game launch is involved. These checks do not claim to validate actual trip arrival or work attendance in a running city.

The saved-duration regression also exercises the production circular expiry policy on two complete days of the 16-tick update grid. It verifies that an old near-day deadline receives a usable expiry window only for shopping at a building without a transport component. Compiled checks cover the completion caller, one chunk-level transport-presence check with no added job lookup, all 31 observer lookups, and reading/comparing the internal simulation-day index after producer jobs complete.

For the diagnostic isolation control, append `--stable-shopping-control` after the DLL path. That mode requires the stable completion job (no candidate policy call or added transport lookup), while still checking the new observer. Linked helper tests exercise the candidate policy but do not imply it is active in that control build. The default mode still requires the actual repair caller.
