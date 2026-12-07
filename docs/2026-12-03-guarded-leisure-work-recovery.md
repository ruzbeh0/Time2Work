# Guarded stale leisure recovery test

The v2 run identified worker actors already arrived at the valid current building, without active leisure/visitor state, but retaining TravelPurpose.Leisure. That excludes the worker from normal GoToWork processing. Recovery now has its own managed system registered before Time2WorkWorkerSystem in GameSimulation, enabled only with `-p:RTStaleLeisureRecovery=true`. The test build also uses `-p:RTWorkProbes=true`. Ordinary publishing builds do not silently enable this experimental recovery.

Only the stale purpose is removed. The unchanged worker job must still pass its existing initial departure cutoff and create the normal trip. RPF can reuse/retarget the existing actor via the native reset path. No work trip, actor deletion, CurrentTransport removal, citizen Arrived change, arrival replay or visitor reward/accounting write is introduced.

## Guards and timing

Candidates must be resident onsite workers with initialized current-workday schedules, valid clocks and an open initial work window excluding lunch. A margin of at least one game minute/512 simulation ticks is retained before the original0.03 window closes. The worker must still have a valid employer/provider and an offsite current building different from its resolved workplace.

The actor must belong to that citizen, be Arrived+Hangaround at the same resolved target building, have a valid completed lane/path and no queue/pending/failed/obsolete/transport/waiting state. Skip CannotIgnore, groups, vehicles, diversions, active citizen arrival/visit, enabled or linked area visitor, any Leisure/Shopper/HospitalStay/health/buyer/social/meeting/engaged activity, citizen target/path updates, event venues, household moving away or any queued trip.

Two consecutive eligible observations four-to-seven minutes apart must retain the full citizen/actor/target/lane/building/employer/workplace identity and cached schedule fingerprint. Guard failure, missing pass, changed identity/schedule, clock rewind or city load breaks continuity. Every batch candidate is revalidated before removal. Candidate snapshots are disposed and dependencies completed before the structural batch; no cached ECS data is read afterward.

The pass runs at five-minute game-clock cadence, tracks at most128 candidate/recovered identities, removes at most32 purposes/pass, and retains a bounded26-hour assignment ledger to prevent repeated recovery for the same citizen/workday/employer/departure. Capacity reservations account for all pending batch commits. Rejections are logged as exclusive first-match reason counts, including Shopper/HospitalStay presence.

## Follow-up and next run

`Time2Work.StaleLeisureRecovery.log` reports startup, each guarded removal, skip counts, and a bounded32-citizen follow-up cohort. Follow-up separately records matching work queues, actor targets, GoingToWork and actual Working at the recorded employer, including employer loss/change, clock gaps and expiry. Queues can be consumed before the next snapshot, so an unseen queue is unknown; actor replacement alone is not a successful work arrival.

Load the same comparison save/settings. Initially run2–3 gamehours and request a log check; the game may remain running. If recovery events are present, continue through a complete weekday to compare broader patterns. Followed successful work is the desired outcome, not a count of removed purposes. Some guards may intentionally produce no recovery; inspect skip reasons before broadening anything.

Tests link production gate/tracker/follow-up helpers. Compiled contracts enforce the single purpose-removal write, read-only dependency registration, scheduling, disposal, no post-removal cached access, and unchanged original job layouts/methods except the new Mod registration. The game has not been launched during preparation; runtime behavior remains the user's test. Previous installed binaries and all build/check/deployment evidence are in Repos/.tmp/rt-stale-leisure-recovery-20261203. RPF and TDV are unchanged.
