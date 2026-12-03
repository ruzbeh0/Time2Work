using Game.Citizens;
using Time2Work.Utils;
using Unity.Entities;

int checks = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
var store = new Store();
var writer = new EntityCommandBuffer.ParallelWriter { Store = store };
var citizen = new Entity(17);
void Write(uint end) => LeisureCooldownLifecycle.Write(writer, 2, citizen, new LeisureSeekerCooldown { m_EndFrame = end });

Write(0);
Check(!store.Cooldowns.ContainsKey(citizen), "Repair remains deferred until playback.");
store.Playback();
Check(store.Cooldowns.ContainsKey(citizen), "Clearing a legacy citizen restores the permanent component.");
Check(store.Cooldowns[citizen].m_EndFrame == 0, "Clearing does not impose a new waiting period.");
Write(400); store.Playback();
Check(store.Cooldowns[citizen].m_EndFrame == 400, "Rejection sets the intended deadline.");
Write(0); store.Playback();
Check(store.Cooldowns.ContainsKey(citizen), "Starting a trip retains the native component.");
Check(store.Cooldowns[citizen].m_EndFrame == 0, "Starting a trip clears its old cooldown value.");
store.Cooldowns.Clear(); Write(800); store.Playback();
Check(store.Cooldowns[citizen].m_EndFrame == 800, "Failed trip repairs a missing component before writing.");
Write(0); Write(1200); store.Playback();
Check(store.Cooldowns[citizen].m_EndFrame == 1200, "Clear then rejection in one buffer retains the last deadline.");
Write(uint.MaxValue); store.Playback();
Check(store.Cooldowns[citizen].m_EndFrame == uint.MaxValue, "Frame values are not truncated or rescaled.");
var other = new Entity(18);
LeisureCooldownLifecycle.Write(writer, 3, other, default); store.Playback();
Check(store.Cooldowns.ContainsKey(other) && store.Cooldowns[citizen].m_EndFrame == uint.MaxValue, "Repairs are per citizen.");
Console.WriteLine($"PASS {checks} leisure-cooldown lifecycle checks using the production writer and deferred ECS contract doubles (no Unity world).");
