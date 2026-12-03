# Recovery follow-up regression checks

Run from the repository root:

```powershell
dotnet run --project tests/RecoveryFollowupRegression/RecoveryFollowupRegression.csproj
```

This standalone project links the actual managed production helper. It checks
the four-entry bound, full entity identity, repeated recoveries without extending
the original 24-hour window, preservation of observer-owned outcomes, explicit
expiry/removal ownership, midnight persistence, clock rewind, and load reset.
It neither loads the game assembly nor changes simulation state.

The caller must call `AdvanceClock` before recording/observing. The caller also
owns worker filtering, observations, outcome logging, and removal at expiry.
