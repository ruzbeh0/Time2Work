# Abandoned work-trip recovery test

The preceding run ended normally after 7h45m, reaching logical January6,2028 05:00. RT's displayed weekday sequence labels January5Tuesday, so the complete displayed days were Sunday, Monday and Tuesday. The earlier Gregorian weekday labels in the chat were one day ahead.

This build retains the work-only RPF search allowance x2, initial worker departure cutoff, shopping behavior, existing stale-leisure recovery and guarded persistent-job pilot. RPF, Realistic Job Search and Trips Data View binaries are unchanged. The earlier native crash's producer remains unidentified; these changes address observed abandoned work intent, not a proven native-crash root cause.

## Changes

An opt-in managed system examines workers in buildings every five game minutes. Only GoingToWork intent can qualify. It requires a current onsite schedule, valid employer/site/household, and the original initial departure gate with worker-cycle slack. Lunch, days off, remote work, active visitors, health/hospital/meeting/social/leisure/shopping/buying activities, events and moving households veto recovery. Any current actor, vehicle/group context, citizen target/path/path update, nonempty trip queue or pending/unknown arrival also vetoes recovery.

Two consecutive eligible observations must retain the same citizen/version, building, employer/site, role and schedule. Missed buckets or changed identity reset stability. At most four candidates are processed per pass, with bounded evidence and at most32followups. Each is revalidated before immediate batch removal of TravelPurpose, following the tested stale-leisure recovery precedent. No cached ECS lookup/view is read after structural mutation. The normal RT worker and RPF consumer own the replacement journey. No actor, lane, visitor, schedule, trip buffer, Worker component or departure window is rewritten. A citizen/employer/departure assignment is recovered at most once per workday.

The followup distinguishes replacement actor/queued work/work-bound evidence from exact-site Working. It ends on confirmed work, censoring, or shift-end plus an hour, and never fabricates attendance from a missing actor. All new code is managed; existing Burst gameplay job layouts/bodies remain unchanged and no logging runs inside Burst.

The existing journey observer now logs bounded relationship snapshots when a watched onsite worker has Working purpose at a different building. Snapshots include employer, scheduled site, actual building, property/prefab/position and at most four Owner or Attached-parent edges, with cycle/missing checks. Attachment's downward child is logged separately. At most32citizens per workday are logged once each. Hierarchy or proximity does not authorize attendance or weaken uncertainty protection. These seven optional readers register before producer completion and run only on existing five-minute progress passes.

## Evidence and test procedure

The prior case Entity(1347943:1), employer Entity(951351:1), was GoingToWork in building Entity(1290170:1) for73samples, with no actor, path or queued trip. Eligible initial-gate samples were observed at logical January4 12:55 and13:00, displayedMonday. Its departure was12:51. A successful test should show a guarded recovery followed by a newly queued/active journey and preferably exact-site Working. The case may differ under simulation variation; bounded cohort outcomes also matter.

The prior mismatch Entity(1602094:1), employer Entity(829093:1), was Working in Entity(675107:1) for56samples. Relationship evidence should help determine whether a building association or actual wrong-location state explains this. Strict attendance remains unchanged until that evidence is assessed.

Load the same named Ruzpolis comparison save and retain settings. Use the highest normal UI simulation speed. The first short check should verify startup, hourly scan costs and any early recoveries. A targeted next check after displayedMonday afternoon covers the prior abandoned-intent case; a complete displayedTuesday adds another full workday of relationship and recovery evidence. Do not extend another multi-day run merely to seek pilot quits: the previous run had no qualifying fully observed failed shifts, so quit/exclusion/rehire behavior remains unexercised.

Key logs:

- `Time2Work.AbandonedWorkRecovery.log`: startup, hourly/positive recovery passes with measured timing, recovery details, changed-state followups and terminal outcomes.
- `Time2Work.WorkJourneyProbe.log`: source16marks abandoned-work recoveries; other source bits may combine. `Workplace relationship evidence` provides the new diagnostic snapshots.
- Existing departure, stale-leisure, persistent-work, RPF trial, Player and SceneFlow logs remain useful comparisons.

The build uses Release with `RTWorkProbes=true`, `RTStaleLeisureRecovery=true`, `RTPersistentWorkRecovery=true`, and `RTAbandonedWorkRecovery=true`. The new recovery is absent from ordinary Release. Standalone policy and compiled contracts verify guards and unchanged gameplay jobs; they do not execute a city or prove runtime stability. Previous installed RT files and deployment/check evidence are preserved under `.tmp/rt-abandoned-work-test-20261205`. This is a local test, with no publication or GitHub push.

## Initial launch observation

The first December5 launch loaded Ruzpolis successfully with code mods enabled, then crashed just after unpausing at17:22:15 local time. The dump records a native access violation reading0x40 at game `lib_burst_generated.dll+0x79c1ee`. Unwinding reaches export `f349969a70ebe8d0d346ad84c95dc8fd`, previously mapped to `CarNavigationSystem.UpdateNavigationJob`. The same fault location was present in the November29 startup crash, before this change; it differs from the December5 morning chunk-list failure. The new recovery log contains its startup line and no scan or recovery result. This does not prove a root cause or exonerate any mod. Logs, both startup dumps, disassembly and unwind analysis are preserved in the case's `startup-crash` directory. One unchanged retry was started for the requested test; no speculative game-navigation patch was applied.

The unchanged retry loaded at17:27:30 and was left running at the highest normal UI speed (4x), with all three speed arrows lit and the clock advancing from17:48 to17:52. The new system logged its first scan at17:49:648GoingToWork workers in buildings, zero eligible and zero recovered; that initial pass took6.110ms including dependency waits. This is startup evidence only, not a recovery outcome or full-run stability result. Runtime-start metadata and log snapshots are preserved beside the build evidence.
