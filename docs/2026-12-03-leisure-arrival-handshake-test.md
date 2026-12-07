# Arrived leisure actors and work-query eligibility

The December3 run identified13 fully covered Monday/Tuesday shift records (12citizens) with lane ActivityDone/noDivert/noCannotIgnore across logged open-departure-window samples. Longer traces show local bench/area cycling, not continuous immobility. Lane ActivityDone is navigation/action state and does not establish that a visit itself is finished.

RT GoToWork excludes TravelPurpose, while its leisure manager requires Leisure. These examples retain TravelPurpose.Leisure but lack Leisure, so neither dispatch nor the leisure-management query can advance them. The citizen arrival handler can remove the retained purpose after a valid native arrival, but it requires CurrentBuilding/TripNeeded and enabled citizen Arrived. Creature ResidentFlags.Arrived and citizen Arrived are separate signals. Native ReachTarget does not repeat the arrival reset while its resident Arrived flag remains set.

The prior probe omitted those citizen signals and incorrectly checked LeisureState on the citizen. LeisureState belongs to AreaVisitor.m_VisitorEntity; the presence of permanent AreaVisitor does not establish its enabled state. Group membership also was not recorded, so absence of CannotIgnore alone did not establish an unprotected solo visit. These omissions prevent concluding that forced cleanup is safe.

The diagnostic-only extension records actual native query membership for GoToWork/leisure/arrival, plus hypothetical GoToWork membership without the purpose veto. It does not change those queries or remove anything. Logs include citizen CurrentBuilding/Arrived/TripNeeded, household/buyer/car-keeper context, enabled AreaVisitor, linked visitor identity/existence/LeisureState/visited count, actual leisure deadline presence, round guard, actor groups and raw event fields. Special-event windows are deliberately not evaluated from the calendar date, since event policy uses the internal simulation-day clock.

All added readers and query accesses are read-only and precede producer completion. Existing bounded sampling/log cadence is retained; no additional population snapshots or Burst jobs were added. Existing gameplay, shift-end correction, departure cutoff, RPF and TDV are unchanged. Default ordinary Release still excludes the observer.

## Short next test

Load the same comparison save and run roughly2–3 in-game hours initially, then request a log check. The game may remain running for that read-only check. There is no need for another multi-day comparison merely to inspect the arrival handshake. Confirm `Arrival-handshake diagnostics v2 enabled` and `Probe arrival handshake` lines in Time2Work.WorkDepartureProbe.log. If the relevant cases are not captured, follow-up can target a longer window.

The next analysis should distinguish missing building/arrival/buffer evidence, query membership blocked only by retained purpose, and enabled visitor/group context requiring normal native leave/retarget handling. No actor-backed recovery should clear purpose or delete actors solely because lane ActivityDone is present.

Relevant native classes were re-extracted from the actual installed1.7.0f1 build1452.d68f. All six match the older recorded build1444.a691 class text after whitespace normalization. Extraction/comparison evidence, baseline installed build, build log and compiled tests are in Repos/.tmp/rt-leisure-exit-investigation-20261203. No game was launched or remote publication performed during preparation.
