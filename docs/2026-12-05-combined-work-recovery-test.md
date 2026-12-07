# Combined work-route and persistent-failure recovery test

This experimental build replaces the diagnostic-only test from December 4. It combines a work-route search adjustment with a guarded employment recovery pilot, and fixes the observer's multi-day date projection. It has been built and checked standalone; runtime behavior still needs the user's game test.

## Changes

- RPF doubles the maximum path-search cost allowance for GoingToWork requests only. The previously observed native allowance of 6000 becomes 12000. Existing route cost weights, available modes, job-search requests and other trip purposes retain their behavior. This tests whether a search allowance contributes to empty routes; an empty route alone does not establish that cause.
- RT projects watched schedules onto the correct current workday, including overnight shifts. The old observer could attach a later day's route result to the previous calendar date and miss progress samples. This correction changes diagnostic dates, not citizen schedules.
- A tracked worker can quit after three distinct, completed, fully observed shifts with an unusable work route and no observed work arrival. Multiple failures in one day count once. A successful or uncertain Working observation, incomplete coverage, protected activity, or changed employer/site/role clears qualification. Work still in progress prevents qualification. The earlier raw diagnostic failed-day counter is not used to authorize a quit.
- After a pilot quit, that citizen's former employer at the same property is excluded from job-search candidates for 48 game hours. Other applicants, employers and relocated workplaces remain eligible. Normal job search supplies a replacement; no new job is guaranteed.

Shopping detours and the initial work-departure cutoff remain in place. The existing guarded stale-leisure recovery also remains enabled. Trips Data View and Realistic Job Search are unchanged.

## Guards and scope

The sample remains bounded to 96 ordinary entries and 32 failure watches, with a four-calendar-day watch. It is not a citywide failure-rate measurement. Qualification requires observation from before departure through shift end without a gap exceeding ten game minutes. Health, meetings, hospital stays and engaged activities protect the worker.

The employment system rechecks current identity, employer, site, role and onsite schedule. It only acts while the citizen is in a building with no current transport, path-information component, queued work trip or active travel purpose beyond None/Sleeping. It schedules at most four quits per pass using deferred Worker removal and the native unemployment event. Native workplace processing cleans the employee list. It does not rewrite citizen intent, schedules, actors, visitors or trip buffers.

The cooldown registry holds at most 64 citizens and fails closed when full. Filtering completes candidate producers before compacting only JobSeekerTo target buffers, before Realistic Job Search ranks candidates. All logging and recovery decisions run outside Burst. Existing gameplay job layouts remain unchanged.

Watch history and employer exclusions are session-only and reset on city load. Job changes themselves follow normal simulation and save behavior. Keep the comparison save available and use the same settings as the previous test.

## User-run test

1. Load the same comparison save and keep the session running. Request a live log check after the first full morning; the game need not stop. Confirm observer registration, work-path records with multiplier 2 / effective cap 12000 where the native cap is 6000, and reasonable heartbeat timings.
2. Continue through three complete weekdays and the following morning, allowing overnight shifts to finish plus one game hour. Starting from the Sunday comparison save, this means Monday through Wednesday and Thursday morning. Cohort admission, protected days and overnight schedules may delay qualification.
3. Preserve the logs and Trips Data View exports. We can assess route outcomes, arrivals, shopping continuations and employment recovery together. No pilot quits can also mean routes improved or workers did not meet the strict guards; the logged outcomes distinguish these cases.

Useful logs:

- `RealisticPathFinding.WorkRouteTrial.log`: startup confirmation of the work-only search trial.
- `Time2Work.WorkJourneyProbe.log`: work-path results, effective work cap, projected dates, progress samples, heartbeat timings and `Work recovery day` qualification outcomes.
- `Time2Work.PersistentWorkRecovery.log`: quit scheduled, unemployment observed, excluded employer candidates, replacement employer observed and exact replacement-work arrival. Monitoring is limited to the cooldown period. A missed rehire filter emits a warning and does not repeatedly force another quit.
- Existing departure, stale-leisure recovery and Player/SceneFlow logs for comparison and error checks.

## Build and verification

RT was built with `RTWorkProbes=true`, `RTStaleLeisureRecovery=true` and `RTPersistentWorkRecovery=true`. RPF was built with `RPFWorkRouteTrial=true`. Ordinary Release builds omit these experimental flags.

Both Release builds completed and deployed managed and native artifacts to the local CS2 Mods directory. There were 2,733 standalone assertions across date/qualification/cooldown policy, diagnostic ledger, compiled recovery guards, unchanged gameplay job comparisons, RPF work-budget on/off policy and migration contracts. These checks do not execute a game world or establish live performance. No game was launched for this build.

The local evidence directory `.tmp/rt-combined-work-recovery-20261205` contains previous installed binaries, build/test logs and a deployment hash manifest. This is a test build, not a publication or GitHub push.
