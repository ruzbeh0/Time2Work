# Recovered work journey follow-up

The December 3–4 guarded-recovery run had 39 recovered citizens: 23 observed Working at the exact currently resolved employer property, seven work-bound without that confirmation, and nine censored (eight citizen/worker unavailable, one employer changed). The seven are not seven proven failed trips.

Two of the seven have detailed probe coverage: 933061:1 and 1641197:1. Both leave the original leisure state, become GoingToWork, then remain Working at a different building entity until approximately their cached shift end. The other five were not sampled by the separate bounded work-departure probe. Four reach other buildings; 279074:1 has no CurrentBuilding throughout its 205-minute follow-up and later retargets. Cumulative progress flags cannot reconstruct their current purposes.

Current native and RT arrival handling can set GoingToWork to Working when the employer still has WorkProvider, without checking that the arrival building equals its property. The native work departure check uses exact building equality after one PropertyRenter hop. Shared Owner ancestry therefore cannot be accepted as successful onsite attendance. The observed building mismatch could reflect a related subbuilding, diversion, relocation or an actual wrong-location arrival; archived logs lack the relationships needed to decide.

## Diagnostic-only update

Retain the tested recovery eligibility, stability checks, capacity, departure cutoff and purpose-only write. Preserve the exact Working-at-current-employer success criterion. No routing, arrival, visitor, worker job, RPF or Trips Data View behavior changes.

Every existing recovery follow-up now also emits a current journey snapshot, rather than relying on whether the separate work probe happened to sample that citizen. Record the originally resolved workplace at recovery, current resolved workplace and whether comparison is available, current purpose, exact current location, bounded entity relationships, queued intent, diversion, actor/vehicle path and position. Existing progress fields remain cumulative and are explicitly labelled as such. Missing data and truncated relationships are unknown, not evidence of failed travel or workplace equivalence.

All ECS reads are managed, read-only and registered before dependency completion. Follow-up happens before candidate removal, and no cached ECS data is read after the structural write. Logging remains outside Burst. The existing 32-entry cap and five-game-minute follow-up cadence apply; no population-wide diagnostic scan is added. Experimental diagnostics and recovery still require the existing build flags and remain absent from ordinary Release builds.

## Next user-run test

Use the same comparison save and settings. Run a complete weekday and allow relevant follow-ups to reach shift end plus one hour, including the next morning for overnight workers. This is an initial checkpoint, not a guarantee of reproducing the seven particular citizens; the previous cases span Sunday through Wednesday. An initial live log check after a few game hours can confirm that recovery and journey records are being written. Save the recovery journal, work-departure probe, Player/SceneFlow logs and TDV exports.

Evaluate whether mismatched Working locations share concrete building relationships, whether the employer property changes, whether a diversion still has a queued work continuation, and whether long work-bound cases are moving, waiting for transport, awaiting a path or have already changed intent. Neither a shared owner nor Working purpose alone will increase the confirmed onsite count. A gameplay adjustment should follow evidence from these observations.

Archived seven-case reconstruction, pre-update installed binaries, build/test logs and deployment manifest are under `Repos/.tmp/rt-unconfirmed-journeys-20261204`. No game launch is part of this preparation; runtime validation remains outstanding.
