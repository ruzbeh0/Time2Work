# Three-weekday work journey test

This build adds managed, read-only diagnostics. It retains the tested stale-leisure recovery, initial departure cutoff, shopping/diversion rules, schedules, routing and employment behavior. RPF, Trips Data View and Realistic Job Search are not changed. Enable the existing RTWorkProbes=true and RTStaleLeisureRecovery=true build options; ordinary Release does not enable these systems.

## Observations

Time2Work.WorkJourneyProbe.log is separate from the existing recovery/departure logs. The same bounded departure cohorts and guarded recoveries supply admissions. Source flags:1arrived-leisure,2other-onsite,4corrected-end,8recovered; flags combine for overlapping citizens. Up to96ordinary entries and32failure watches are retained. Admission overlap is deduplicated by full entity identity and employer; capacity rejections are logged. This remains a targeted sample, not a citywide frequency measure.

A one-shot managed dispatcher registers the observer immediately before the actually loaded RPFTripNeededSystem, or native TripNeededSystem without RPF. Both use interval16; the game inherits the consumer's scheduling offset. Missing/failed registration logs a warning and leaves simulation behavior unchanged. Runtime registration and result capture need confirmation during the user's initial test; standalone checks do not execute a world.

At that boundary, completed citizen path results can be observed before TripNeeded removes them. Logs include path flags/target availability, origin/destination, element count, cost/distance/duration, modes used, current trip priority and live priority cap, origin/home, car keeper/parked-car/household-car and bicycle availability. The diagnostic query mirrors native/RPF citizen consumer membership. Pending searches are not failures. Only a completed empty path in the current scheduled onsite work window contributes to the observed failed-workday count. Result flags remain separate from that count.

Mode and cap values are snapshots: a used-mode mask is not the original full allowed-mode mask, and current settings may differ from enqueue time. Empty results do not by themselves prove cost pruning. Result deduplication and pre-consumer capture avoid repeated counting of a retained result, but unseen fast cycles remain unknown.

The first32eligible empty-path cases can remain under a four-calendar-day watch, even after their normal shift follow-up expires. Several retries in one workday count once. Exact Working at the currently resolved employer on a current onsite schedule clears the failure count. Employer/entity loss/change censors the record; city load/clock rewind clears all history. There is no quitting or rehiring action. The count is distinct observed failed workdays since an observed success, not proof of consecutive fully observed workdays or absence from work. Watch expiry is explicit and never grows indefinitely.

Five-game-minute progress samples include current purpose/resource/amount, Shopper start/end and effective planned stay, elapsed stay, queued work continuation, observed diversion intents and store stops, planned work start/end and sampled exact-employer arrival/lateness. Pre-work stop counters stop at the first exact Working observation. Short visits can escape sampling; a disappearance is logged as a transition bracket, not a confirmed purchase-completion event. First/last sample times and schedule changes expose partial records. Original schedules are copied, never shifted. Current and cumulative fields are labelled separately.

The observer adds no population scan and no Burst jobs, job fields, logger calls in Burst, ECS writes, component changes or simulation RNG. Its readonly lookups register before producer dependencies are completed. Between progress samples it skips when no followed entity has path-information components. Hourly heartbeats report followed/watch/rejection counts and mean/max measured execution time, including dependency waits, so the initial check can assess overhead. This is not a complete game performance profile.

## User-run procedure

Load the same comparison save and keep settings unchanged. Run through three complete weekdays and the following morning for overnight shifts. If starting from the same Sunday17:49save, this means Monday–Wednesday and Thursday morning. Request a live log check after the first morning; the game can remain running. We should confirm registration before the active consumer, some Work path result records, Work journey sample records with Shopper fields when applicable, and reasonable heartbeat timings before committing to the full run.

Keep the same session running: failure watches are session-only and intentionally do not add save data. Preserve Time2Work.WorkJourneyProbe.log, Time2Work.WorkDepartureProbe.log, Time2Work.StaleLeisureRecovery.log, Player/SceneFlow and TDV exports. Existing retention can leave old-run files in the export folder, so modification times and coverage must be checked.

Analyze observed diversion starts/stops and dwell/lateness for comparable complete records, and separate censored, partial and still-travelling outcomes. Determine whether failed routes have missing start/end targets, stable no-route results or a possible cost/mode restriction, and whether the same employer fails on different workdays. Do not infer citywide attendance or a need to suppress shopping/quit jobs from the raw count alone.

Build backups, standalone/compiled checks and deployment manifest are under Repos/.tmp/rt-work-journey-test-20261204. No game launch is part of preparation.
