# Travel lifecycle regression checks

```powershell
dotnet run --project tests/TravelLifecycleRegression/TravelLifecycleRegression.csproj --configuration Release
```

The 25 checks link the production LocationVisitLifecycle and AttractionMath helpers. ECS and native queue contracts are doubled; the installed Unity.Mathematics assembly supplies math operations. No Unity jobs, full Worker/Student/TravelPurpose jobs, native visit consumer or game session are executed.

Coverage includes visitor arrival deduplication and native park counters, CurrentVisit activation, missing optional components, departure identity before a stuck-citizen relocation, before/at/after RT obligation deadlines, and event-attraction contribution across the former integer overflow boundary. Caller system wiring and native queue dependencies are reviewed separately and must be exercised in game.

Worker and Student use the same tested round/deadline helper. RT deliberately permits a district round to continue only while its normal obligation deadline remains; an expired leisure round cannot suppress work or school dispatch. This preserves RT's scheduled obligations rather than automatically adopting vanilla's ability to skip work during a district round.
