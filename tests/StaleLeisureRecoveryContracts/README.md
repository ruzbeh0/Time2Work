# Compiled recovery contracts

Run with baseline and recovery Time2Work DLL paths. Cecil inspection executes no game/world/jobs. It verifies read-only readers before dependency completion, two candidate validations, snapshot/batch finally disposal, only one ECS write site (TravelPurpose removal), no cached ECS access after removal, protected-context checks, and one native GameSimulation registration before the actual WorkerSystem.

Every original gameplay method/local signature and field/job layout is compared strictly against the actual pre-recovery installed test build. Only Mod.OnLoad's new registration and generated ECS type metadata are excluded from equality. The new system owns no jobs and performs no actor, arrival, transport or visitor writes. Runtime safety/behavior still needs the user's city test.
