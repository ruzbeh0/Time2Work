# Nighttime park costs and visitor warnings

The new **Park Night Cost Reduction** setting is under Other → Service Expenses. It defaults to 100%, ranges from 0–100%, and applies from 23:00 until 06:00 using RT's clock. The existing general service reduction remains the minimum reduction for building costs; percentages do not stack. Setting park relief to zero retains the existing general service discount and normal park land upkeep.

Eligible buildings are public city-service roots with ParkData, including standalone parks, and public park-service buildings inside a leisure district. Private businesses and unrelated public services inside the same polygon are excluded. Installed upgrades are accounted for once through the root's native upkeep aggregation.

## Day length

**Scale Park District Costs to Day Length** is enabled by default under Other → Service Expenses. For a slow time factor above 1, eligible public park buildings inside leisure districts and district land upkeep use a rate of 1 divided by the factor. The native budget runs once per fixed number of frames. This adjustment holds eligible costs per calendar day approximately constant when the day is longer. For example, a 4.5× day uses 22.22% of the previous expense rate before nighttime relief. The adjustment does not guarantee a profit.

Standalone parks retain their existing rates. Admission decisions, tickets, employee counts, wages paid to households, and physical inputs are unchanged. The district profit readout and related review effects can change. Disable the option to retain only the previous nighttime policy. No save migration is required.

## Actual charges and forecasts

After the native city-service collector, one serial Burst job removes eligible park contributions from the per-service collected cost fields. It reproduces native upkeep, usage, staff, budget, modifier, inactive-state and rounding calculations. At 100%, operating expense contributions, including the accounting cost of materials, are waived. Resource quantities, inventories, consumption, deliveries and household wages continue normally.

District land upkeep is adjusted after its native writer. Managed park economy and building expense calculations apply the same policy. A boundary system refreshes raw native land/staff/maintenance calculations at opening, closing and setting changes instead of waiting for the native 8192-frame interval. Building cash charges retain the game's normal one-budget-generation pipeline latency.

The general service discount now schedules its array adjustment after the native expense producer and registers the resulting job dependency. It no longer writes into an array while the native producer can still be running or repeatedly discounts a published previous total.

Park closures, efficiency budgets, prefab upkeeps, physical maintenance, tickets and visitor accounting are unchanged. Expense changes intentionally affect park profitability and therefore the profitability bonus on actual completed visits. They do not generate passive experience. Historical ticket revenue is retained, as agreed; no daily-average profitability correction is introduced.

## Visitor warning presentation

The configured No Visitors warning is hidden from 23:00–06:00 on the map and in the selected-building panel. This presentation filter leaves the flags and counters intact. Valid warnings reappear after reopening and arrivals still resolve them. Crowding and other warnings remain available. Commercial notification suppression retains its existing 00:00–06:00 window.

RT replaces the game's visitor notification pass when the original system is enabled. It measures the configured empty-location delay in RT days for all locations. Only empty samples during the game's active hours count toward a warning. At 4.5× day length, the default six hours require 576 full samples. The crowding and arrival checks keep their original frequency.

Standalone public CityPark buildings use effective capacity including upgrades. Capacity 1–15 disables the ordinary empty warning, 16–25 requires at least 48 active hours and 26–50 requires at least 24 active hours. Larger parks, unknown capacities, leisure districts, rides and other provider types use the time-corrected game delay. An active event can apply that shorter delay only after the event itself has lasted that many active hours and the location has been empty for at least that long. Ordinary warnings remain valid. Event selection and attendance are unchanged.

Intermediate checks every 64 simulation ticks reset pending counters on observed arrivals. Full samples every 512 ticks advance counters and recheck warnings. RT saves one day length per city so the next full sample can rescale counters after a time-factor change. Pending counts round down and existing warnings round up. Older saves lack that day length, so RT retains their counts and assumes the current time factor on first load.

Map suppression owns only Hidden flags it added, restores them on window changes, preload and disposal, and excludes deleted/temporary icons. The building panel filters only the matching prefab in its completed native results, preserving other warnings, targets and priorities.

## Memory, scheduling and performance review

The new cost systems retain no native containers. Queries belong to their systems. A temporary upkeep list is allocated only for chunks containing eligible parks and is explicitly disposed. The collected-cost writer is serial because multiple park buildings can share one service buffer. Array, component and resource-prefab dependencies are registered with their native owners. The land adjustment chains directly to its native writer.

The additional building scan runs only overnight when park relief exceeds general relief. It scans public service buildings in Burst, never citizens or paths. Boundary checks allocate nothing and recalculate only when the policy changes. Selected-building filtering is in place; map suppression avoids already hidden icons and its daytime path allocates no entity snapshot. No runtime performance measurement or leak profiling was performed because the game was not launched.

## Offline verification and manual test

The official Release pipeline, including Entities post-processing, Burst native libraries and UI bundling, was used. Offline checks cover production notification systems, percentage composition and eligibility, installed-game accessors and IL contracts in the final processed assembly. Related travel, social, event, shopping and work-time regression suites were also run. Tests with engine contract doubles do not execute a Unity simulation.

For the in-game test, compare a standalone park and a new park district before 23:00, overnight and after 06:00. Check actual city expenses and park financial rows, both visitor-warning surfaces, late visit completions, partial/zero relief, changing the option overnight, save/load, physical maintenance and material deliveries. Private amenities and unrelated city services should retain their normal accounting. The general service discount continues through 06:59 under its existing behavior.
