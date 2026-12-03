Run from the Repos workspace after building RT:

```powershell
dotnet run --project RealisticTrips/tests/OrphanLeisureRecoveryRegression/OrphanLeisureRecoveryRegression.csproj -c Release -- "C:\absolute\path\to\Time2Work.dll"
```

Links the actual managed recovery policy/tracker. Tests all visit/arrival/event/migration/queue guard combinations; elapsed time and consecutive samples; citizen/building entity versions; gaps, rewind, reset, disappearance and fresh activities after recovery; duplicate observations and 10,000-candidate bounded storage/recovery.

Compiled checks inspect the installed system without executing it: query exclusions and enableable-mask safety, read-only reader registration before completion, only TravelPurpose removal, disposed chunk views before the structural batch, no later cached lookup use, no fabricated arrival/visitor/trip/entity state, load reset and simulation registration before citizen behavior. No Unity world, jobs or game launch are involved. Live correctness remains subject to the user's city test.
