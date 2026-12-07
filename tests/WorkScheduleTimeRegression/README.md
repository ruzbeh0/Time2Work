# Shift-end normalization

`dotnet run --project tests/WorkScheduleTimeRegression -c Release -- <baseline RT DLL> <new RT DLL>`

Executes the production normalization/eligibility helper, including the logged negative end, genuine midnight/overnight boundaries, nonfinite/malformed caches, idempotence and small negative floating-point values. Metadata contracts check saved correction eligibility/order, end_work-only writes, producer completion and final generation normalization. The optional baseline comparison confirms the generator's only instruction change is the final end-normalization call. The installed compiled RT IsTimeToWork predicate is called directly with pure clock inputs; no ECS world or jobs are executed.

The actual city-load cache pass and simulation remain runtime validation. Initialization/valid departure/start guards protect incomplete caches; correction retains all other schedule fields and does not redraw random decisions. WorkJob and departure cutoff instructions are checked separately by WorkDepartureProbeRegression.
