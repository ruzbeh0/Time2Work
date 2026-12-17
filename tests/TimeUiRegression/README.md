# Time UI and nighttime notification checks

The harness runs the production simulation clock and calls the ticks subscription directly. It checks startup without settings, disposal during an extended day, fractional time factors, and restoration of live settings.

Run from the RealisticTrips repository root:

```powershell
dotnet run --project tests/TimeUiRegression/TimeUiRegression.csproj --configuration Release
```

All 20 checks pass against the production Time2WorkTimeUISystem and CompanyDisableNightNotificationSystem using engine contract doubles. They cover the new speed-mode binding and Navigation barrier, forced-pause speed restoration and explicit pause intent, app focus, controller disconnect with/without the menu, RT's extended calendar/speed mapping, event cleanup, owned icon hiding/restoration, native unhide refresh, and deleted/temp/unrelated/pre-hidden icons.

The native 1.6.5 TimeUISystem is the reference for speed-mode, navigation and disconnect behavior. RT's date/tick scaling remains its existing implementation. The notification system no longer changes the Enabled state of ServiceCompanySystem or RentAdjustSystem. Those passes can replenish services and perform current rent/tax/overlay behavior at night.

Required registration: run CompanyDisableNightNotificationSystem before Game.Rendering.NotificationIconBufferSystem in the Rendering phase. It hides only NoCustomers and HighRent icon presentation during the old effective 00:00–05:59 window, marks flags it owns, and restores them by day/preload/destruction. Pre-hidden icons stay untouched. Call RestoreOwnedHidden before mod teardown when keeping the world alive. Hidden state and its ownership marker are runtime components, so no save-format migration is introduced. Concurrent writers of the same Hidden component remain a shared-writer integration scenario.

The harness does not execute Unity ECS, rendering, notification clustering, actual controller devices or Gameface. Native in-game ordering, presentation/performance with large icon counts, cross-city behavior and interactions with other icon writers require live validation. The separate StatisticsUI change only prevents its preexisting zero-first-frame division; full statistics data/sampling rendering is not exercised here.
