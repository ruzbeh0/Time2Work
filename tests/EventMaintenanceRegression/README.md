# Event calendar and maintenance cadence

Run `dotnet run --project tests/EventMaintenanceRegression/EventMaintenanceRegression.csproj -c Release` from the RT repository root. The 70 checks link the production calendar/cadence helper: all30 allowed year lengths, boundaries, repeat passes, missed-window catch-up, provider changes and completed empty preparations. Actual ECS preparation wiring is inspected by the matching Elections `SocialTripContracts` harness. No Unity world or event generation is executed.
