# Leisure crash diagnostics removed

The temporary investigation observer, native trace records, trace jobs and command-buffer playback hook were removed at the user’s request on November 27, 2026. Production writers now enqueue directly into the game’s native event queue. This build produces no leisure diagnostic journal.

The gameplay repairs remain: RT’s event producers run before the native consumer, the permanent leisure cooldown component is retained and repaired, and native producer dependency registrations are preserved. Normal error reporting remains available.

Investigation source, dedicated diagnostic tests and prior logs are archived under the rebuild case recorded in `Repos/.tmp/suite-no-debug-latest.txt`. `LeisureSchedulingRegression` validates the compiled production scheduling, permanent cooldown guard and absence of the temporary observer, playback hook and journal messages.
