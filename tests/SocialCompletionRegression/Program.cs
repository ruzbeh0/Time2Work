using Policy = Time2Work.Utils.SocialTripCompletionPolicy;
using Outcome = Time2Work.Utils.SocialTripCompletionPolicy.Outcome;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    checks++;
}
Check(Policy.Evaluate(false, false, 0, .1f, false) == Outcome.Continue, "Travel is not a completed visit");
Check(Policy.Evaluate(false, true, .2f, .1f, false) == Outcome.Arrive, "Travel time cannot replace the required visit dwell");
Check(Policy.Evaluate(true, true, .09f, .1f, false) == Outcome.Continue, "Arrived visitor stays until the required dwell");
Check(Policy.Evaluate(true, true, .1f, .1f, false) == Outcome.Complete, "Full valid visit completes at its duration boundary");
Check(Policy.Evaluate(true, true, .2f, .1f, false) == Outcome.Complete, "Delayed update can complete a full visit");
Check(Policy.Evaluate(true, false, .09f, .1f, false) == Outcome.Cancel, "Early departure cancels without completion");
Check(Policy.Evaluate(true, false, .2f, .1f, false) == Outcome.Cancel, "Being elsewhere never proves a completed visit");
Check(Policy.Evaluate(true, true, .2f, .1f, true) == Outcome.Cancel, "Work or health interruption wins over completion time");
Check(Policy.Evaluate(false, false, 0, .1f, true) == Outcome.Cancel, "Interrupted travel does not count as a visit");
foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
{
    Check(Policy.Evaluate(true, true, invalid, .1f, false) == Outcome.Cancel, "Invalid elapsed time cannot complete");
    Check(Policy.Evaluate(true, true, .2f, invalid, false) == Outcome.Cancel, "Invalid saved duration cannot stall or complete");
    Check(float.IsNaN(Policy.NormalizeDuration(invalid)), "Invalid API duration is rejected");
}
Check(Policy.Evaluate(true, true, 0, 0, false) == Outcome.Cancel, "Empty saved duration cannot award a reward");
Check(Policy.Evaluate(true, true, 0, -.1f, false) == Outcome.Cancel, "Negative saved duration cannot award a reward");
Check(Policy.NormalizeDuration(-1) == 10f / 1440f, "Finite short API duration retains the established minimum");
Check(Policy.NormalizeDuration(60) == 1f / 24f, "Minutes convert into the RT day clock");
Check(Policy.NormalizeDuration(1000) == 480f / 1440f, "API duration retains the established eight-hour maximum");
Check(!Policy.UsesVenueCapacity(1, false) && !Policy.UsesVenueCapacity(2, false), "Home visits never consume the shop below an apartment");
foreach (int type in new[] { 15, 16, 17, 18, 19 })
    Check(!Policy.UsesVenueCapacity(type, false), "Funeral, care and civic visits do not fabricate leisure customers");
Check(Policy.UsesVenueCapacity(3, false), "A birthday at a public venue requires admission");
Check(!Policy.UsesVenueCapacity(3, true), "A birthday at the host's home does not require commercial admission");
Check(!Policy.UsesVenueCapacity(13, true), "A home study group is distinct from a public study venue");
Check(Policy.UsesVenueCapacity(14, true), "Shopping in the same mixed-use building still requires retail eligibility");
Check(Policy.RequiresPartnerPresence(2) && Policy.RequiresPartnerPresence(14), "Social dwell requires a companion for visits and shopping");
Check(!Policy.RequiresPartnerPresence(15) && !Policy.RequiresPartnerPresence(19), "Funerals and voting do not require a living social host");
Check(!Policy.IsFreeScheduledTime(.4f, .3f, .7f, .5f, .55f, false, true), "An ordinary shift blocks social requests");
Check(Policy.IsFreeScheduledTime(.52f, .3f, .7f, .5f, .55f, false, true), "Configured worker lunch permits a social break");
Check(!Policy.IsFreeScheduledTime(.52f, .3f, .7f, .5f, .55f, false, false), "Worker lunch does not excuse a student's lessons");
Check(Policy.IsFreeScheduledTime(.4f, .3f, .7f, -1, -1, true, true), "Scheduled days off remain available");
Check(!Policy.IsFreeScheduledTime(.95f, .9f, .2f, -1, -1, false, true), "Overnight shifts retain their commitment");
Check(Policy.IsFreeScheduledTime(.5f, .9f, .2f, -1, -1, false, true), "Free time outside an overnight shift remains available");
Check(!Policy.IsFreeScheduledTime(.5f, float.NaN, .7f, -1, -1, false, true), "Malformed schedules do not grant unbounded free time");
Check(Policy.Evaluate(false, true, 0, .1f, false, false) == Outcome.Continue,
    "Already at the venue still waits for the companion before starting dwell");
Check(Policy.Evaluate(false, true, .2f, .1f, false, true) == Outcome.Arrive,
    "Waiting alone cannot substitute for shared visit time");
Check(Policy.Evaluate(true, true, .2f, .1f, false, false) == Outcome.Cancel,
    "A companion leaving before completion cancels the shared visit");
foreach (int kind in Enumerable.Range(1, 21))
    Check(Policy.IsSupportedTripType(kind), "Existing social and additive election intents remain supported: " + kind);
foreach (int invalid in new[] { -1, 0, 22, 1001, 1002, 1003 })
    Check(!Policy.IsSupportedTripType(invalid), "Unmapped/unknown intent cannot acquire incidental leisure semantics");
Check(!Policy.UsesVenueCapacity(20, false, true), "Civic victory gatherings do not require commercial admission at city hall");
Check(Policy.UsesVenueCapacity(20, false), "Victory gatherings at public parks retain venue admission");
Check(Policy.UsesVenueCapacity(21, false), "Bribe meetings at public leisure venues retain admission");
Check(!Policy.RequiresPartnerPresence(20), "Victory attendees can arrive independently");
Check(Policy.RequiresPartnerPresence(21), "A bribe rendezvous requires the other participant for dwell");
Console.WriteLine($"PASS: {checks} production social-completion and duration checks using installed Unity mathematics; no ECS jobs.");
