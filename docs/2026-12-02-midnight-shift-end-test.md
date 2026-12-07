# Midnight shift-end correction and focused test

`GetTimeToWork` now wraps the final shift end after evening/night shortening and commute peak spread. Its generated departure time, random draws and all other instructions are unchanged. Finite adjusted ends are normalized to [0,1), including tiny negative values that could round to1 in single precision; nonfinite values remain visibly invalid.

Initialized saved worker schedules receive one synchronized cache pass per startup/city preload. The dedicated Citizen/Worker/CitizenSchedule query excludes Deleted/Temp. It repairs only out-of-range finite `end_work` when departure/start are valid. It changes no schedule date/version, departure/start, lunch, day-off, remote or sector fields and adds no structural writes or jobs. Producer dependencies are completed before writes, and normal job handles are refreshed afterward. Future schedule generation uses the corrected final end directly.

The opt-in `-p:RTWorkProbes=true` Release build keeps the broad DEBUG observers disabled and writes to `Time2Work.WorkDepartureProbe`. It follows at most64 citizens:16 arrived-leisure,16 other onsite and32 corrected-end examples. The last cohort retains the raw end and immediately follows loaded schedules, even if already in/past the shift. Such windows are marked partial rather than reconstructed as observed. Corrected cases receive at least an hour of follow-up; ordinary deadlines and the existing departure cutoff remain unchanged. All logging is managed and outside Burst.

## Next city run

Use a copy of the same comparison save and keep the mod set/settings unchanged. Allow the initial correction/settling period, then include two complete weekdays. Prefer a normal exit after03:00 on the following morning; incomplete overnight shifts remain partial until their actual logged end is observed. No logging switch needs enabling. Confirm the focused observer and cache-normalization header appear in its log.

Preserve the normal logs, new probe log and TDV exports. The new `work_trip_directions_` file separates home→work, work→home and other→work, marks sampled travel purposes versus activity-inferred trips, and counts citizen-specific unknown-purpose gaps. Those are estimates, not confirmed physical journeys or unique commuters. The existing chart/CSV totals retain their definitions.

Compare corrected raw/normalized shift endings, working/purpose transitions around intended ends and midnight, directional return counts, and uncertainty subsets. Do not treat the loaded partial day, censored employer/schedule changes or missing samples as confirmed missed shifts.

The coordinating task preserved pre-test installed builds in `.tmp/rt-tdv-midnight-fix-20261202/installed-before` under Repos. No game was launched or mod published during preparation. RPF gameplay/build is unchanged. Standalone/compiled checks and installed-file hashes are archived with that case; actual runtime safety, logging delivery and performance await the user's run.
