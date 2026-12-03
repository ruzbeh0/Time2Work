using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Time2Work.Utils;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    checks++;
}
void Near(float actual, float expected, string name)
    => Check(float.IsFinite(actual) && MathF.Abs(actual - expected) < .005f, name);

// These call the real linked production policies; no replacement math implementation.
float mean = 30f / 1440f;
float sampled = mean + -2f * .8f * mean;
Near(sampled * 1440f, -18f, "Reproduce negative shopping sample from existing mean and Gaussian variation");
Near(WorkDiagnosticWatchlist.CircularMinutes(9f / 24f, 9f / 24f + sampled), 1422f,
    "Unclamped negative endpoint reproduces the former nearly full-day dwell");
Near(LeisureDemandPolicy.StayDuration(sampled), 0f, "Negative sampled shopping time becomes zero");
Near(LeisureDemandPolicy.StayDuration(0), 0, "Configured zero stay remains zero");
Near(LeisureDemandPolicy.StayDuration(mean), mean, "Normal positive shopping duration is preserved");
foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
    Near(LeisureDemandPolicy.StayDuration(invalid), 0f, "Nonfinite sample cannot create an indefinite shopping stay");
Near(LeisureDemandPolicy.StayDuration(2f) * 1440f, 1439f, "Oversized sample stays below a full circular day");
float start = (23f * 60f + 50f) / 1440f;
float end = start + LeisureDemandPolicy.StayDuration(mean);
if (end > 1f) end -= 1f;
Near(end * 1440f, 20f, "A normal thirty-minute shop beginning at 23:50 ends at 00:20");
Near(WorkDiagnosticWatchlist.CircularMinutes(start, end), 30f, "Midnight crossing preserves positive dwell length");
Near(WorkDiagnosticWatchlist.CircularMinutes(9f / 24f, 9f / 24f + LeisureDemandPolicy.StayDuration(sampled)), 0f,
    "Clamped negative sample does not wrap into a nearly full-day wait");
foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
{
    Check(float.IsNaN(WorkDiagnosticWatchlist.CircularMinutes(invalid, .5f)), "Invalid diagnostic start is unknown");
    Check(float.IsNaN(WorkDiagnosticWatchlist.CircularMinutes(.5f, invalid)), "Invalid diagnostic end is unknown");
    Check(!WorkDiagnosticWatchlist.HasUsableWorkBounds(invalid, .5f), "Invalid work departure cannot support lateness conclusions");
    Check(!WorkDiagnosticWatchlist.HasUsableWorkBounds(.5f, invalid), "Invalid work end cannot support lateness conclusions");
}
Check(WorkDiagnosticWatchlist.HasUsableWorkBounds(.9f, .2f), "Overnight work bounds remain usable");
Check(!WorkDiagnosticWatchlist.HasUsableWorkBounds(.5f, .5f), "Equal work endpoints do not imply a full-day shift");
Check(!WorkDiagnosticWatchlist.HasUsableWorkBounds(-1, .5f), "Negative sentinel departure is unknown");
Check(!WorkDiagnosticWatchlist.HasUsableWorkBounds(.5f, 1f), "Out-of-range end is unknown");

// Reproduce the saved near-day deadline on the actual simulation update grid.
// The linked production expiry math must clear it even though the old raw
// circular comparison never sees its tiny expiry window over two full days.
const int ticksPerDay = 1179648, updateTicks = 16;
float savedStart = .390625f, savedEnd = savedStart - 1f / ticksPerDay;
float rawPlanned = ShoppingDwellPolicy.ElapsedDays(savedStart, savedEnd);
float repairedPlanned = ShoppingDwellPolicy.CompletionDuration(savedStart, savedEnd, true, true, false);
int rawHits = 0, repairedHits = 0;
for (int tick = 0; tick < 2 * ticksPerDay; tick += updateTicks)
{
    float now = (float)(tick % ticksPerDay) / ticksPerDay;
    float age = ShoppingDwellPolicy.ElapsedDays(savedStart, now);
    if (age >= rawPlanned) rawHits++;
    if (age >= repairedPlanned) repairedHits++;
}
Check(rawHits == 0, "Former circular near-day deadline is missed for two full days at the real update interval");
Check(repairedHits > 0, "Saved near-day shopping dwell now reaches expiry on the same update grid");
Near(repairedPlanned * 1440f, 1439f, "Stored near-day duration reuses RT's one-minute expiry margin");
foreach (bool shopping in new[] { false, true })
foreach (bool building in new[] { false, true })
foreach (bool transport in new[] { false, true })
{
    float result = ShoppingDwellPolicy.CompletionDuration(savedStart, savedEnd, shopping, building, transport);
    Check(result == (shopping && building && !transport ? repairedPlanned : rawPlanned),
        "Repair is restricted to shopping at a building without a transport component");
}
Near(ShoppingDwellPolicy.CompletionDuration(start, end, true, true, false) * 1440f, 30f,
    "Ordinary shopping across midnight retains the configured thirty-minute dwell");
Near(ShoppingDwellPolicy.CompletionDuration(.5f, .5f, true, true, false), 0f,
    "Zero-length arrived shopping stays still complete immediately");
Near(ShoppingDwellPolicy.CompletionDuration(.2f, .3f, true, true, false),
    ShoppingDwellPolicy.ElapsedDays(.2f, .3f), "Normal positive stored duration remains unchanged");
Near(ShoppingDwellPolicy.CompletionDuration(.9f, .1f, false, true, false),
    ShoppingDwellPolicy.ElapsedDays(.9f, .1f), "Leisure/other overnight activities retain their original timer");

// Real diagnostic helper: a long key must retain the entity version and never grow unbounded.
long Key(int index, int version) => ((long)version << 32) | (uint)index;
var watches = new WorkDiagnosticWatchlist();
Check(watches.Entries.Length == WorkDiagnosticWatchlist.Capacity, "Watchlist storage has fixed capacity");
Check(!watches.TryAdd(Key(1, 1), -1, 4) && !watches.TryAdd(Key(1, 1), 4, 4), "Unknown categories do not consume watch slots");
Check(watches.TryAdd(Key(7, 1), 0, 100), "First shopping traveller is retained");
Check(!watches.TryAdd(Key(7, 1), 1, 101), "Same citizen cannot occupy a second category");
Check(watches.TryAdd(Key(7, 2), 0, 101), "Reused entity index with another version is a distinct citizen");
Check(!watches.TryAdd(Key(8, 1), 0, 102), "Third shopping traveller cannot crowd out other categories");
for (int i = 0; i < 2; i++) Check(watches.TryAdd(Key(20 + i, 1), 1, 110 + i), "Idle workers receive reserved watch slots");
Check(!watches.TryAdd(Key(22, 1), 1, 115), "Third idle worker exceeds category quota");
for (int i = 0; i < 2; i++) Check(watches.TryAdd(Key(30 + i, 1), 2, 120 + i), "Leisure stays receive reserved watch slots");
Check(!watches.TryAdd(Key(32, 1), 2, 125), "Third leisure stay exceeds category quota");
for (int i = 0; i < 2; i++) Check(watches.TryAdd(Key(40 + i, 1), 3, 130 + i), "Suspicious shopping dwells receive reserved watch slots");
Check(!watches.TryAdd(Key(42, 1), 3, 135), "Third suspicious shopping dwell exceeds category quota");
Check(watches.Entries.All(e => e != null) && watches.Entries.Length == 8, "Full watchlist retains exactly eight entries");
Check(watches.Entries.Single(e => e.Citizen == Key(7, 1)).FirstHour == 100, "Repeated/overflow candidates preserve original observation time");
for (int i = 0; i < 10000; i++)
    if (watches.TryAdd(Key(1000 + i, 4), i % 4, 200 + i)) throw new InvalidOperationException("Full watchlist unexpectedly grew");
Check(watches.Entries.Length == 8, "Ten thousand additional candidates cannot grow bounded storage");
watches.Reset();
Check(watches.Entries.All(e => e == null), "World reset releases all retained watch entries");
Check(watches.TryAdd(Key(7, 1), 2, 300) && watches.Entries.Single(e => e != null).FirstHour == 300,
    "World reset permits a fresh observation of a prior identity");

bool stableShoppingControl = args.Length == 2 && args[1] == "--stable-shopping-control";
if (args.Length != 1 && !stableShoppingControl) throw new ArgumentException("Pass Time2Work.dll, optionally followed by --stable-shopping-control for the diagnostic isolation build; or --policies-only.");
if (args[0] != "--policies-only")
{
    using var file = File.OpenRead(args[0]);
    using var pe = new PEReader(file);
    var metadata = pe.GetMetadataReader();
    var owner = metadata.TypeDefinitions.Single(h => metadata.GetString(metadata.GetTypeDefinition(h).Name) == "CitizenArriveJob");
    var method = metadata.GetTypeDefinition(owner).GetMethods().Single(h => metadata.GetString(metadata.GetMethodDefinition(h).Name) == "shoppingTime");
    var body = pe.GetMethodBody(metadata.GetMethodDefinition(method).RelativeVirtualAddress);
    var calls = IlCalls(body.GetILBytes(), metadata).ToArray();
    var clamps = calls.Where(c => c.Name == "LeisureDemandPolicy.StayDuration").ToArray();
    Check(clamps.Length == 1, "Compiled active shoppingTime contains exactly one production duration clamp");
    var gaussian = calls.Single(c => c.Name == "GaussianRandom.NextGaussianDouble");
    var shopper = calls.Single(c => c.Name == "Shopper..ctor");
    Check(gaussian.Offset < clamps[0].Offset && clamps[0].Offset < shopper.Offset,
        "Compiled shopping duration is clamped after Gaussian sampling and before constructing Shopper");
    var stopOwner = metadata.TypeDefinitions.Single(h => metadata.GetString(metadata.GetTypeDefinition(h).Name) == "CitizenStopShoppingJob");
    var stopMethod = metadata.GetTypeDefinition(stopOwner).GetMethods().Single(h => metadata.GetString(metadata.GetMethodDefinition(h).Name) == "Execute");
    var stopBody = pe.GetMethodBody(metadata.GetMethodDefinition(stopMethod).RelativeVirtualAddress);
    var stopCalls = IlCalls(stopBody.GetILBytes(), metadata).ToArray();
    if (stableShoppingControl)
    {
        Check(!stopCalls.Any(c => c.Name.StartsWith("ShoppingDwellPolicy.")), "Isolation build does not execute the candidate legacy-timer repair");
        Check(stopCalls.Count(c => c.Name == "CitizenStopShoppingJob.GetElapsed") == 2,
            "Isolation build retains the stable completion job's two circular-clock calls");
    }
    else
    {
        Check(stopCalls.Count(c => c.Name == "ShoppingDwellPolicy.CompletionDuration") == 1,
            "Compiled shopping completion uses the tested saved-duration repair policy");
        Check(stopCalls.Any(c => c.Name == "CitizenStopShoppingJob.GetElapsed"),
            "Compiled shopping expiry retains the stable circular elapsed calculation");
    }
    checks += ObserverContracts.Check(args[0], !stableShoppingControl);
    if (stableShoppingControl) Console.WriteLine("ISOLATION CONTROL: stable shopping job + new diagnostics. Linked repair-policy checks do not mean the repair is deployed.");
    Console.WriteLine($"Compiled caller checked: {Path.GetFullPath(args[0])}");
}
else Console.WriteLine("Compiled caller NOT checked (--policies-only).");
Console.WriteLine($"PASS: {checks} shopping timing, bounded watchlist and requested caller IL checks; no ECS world, jobs, game launch or simulation writes.");

static IEnumerable<(int Offset, string Name)> IlCalls(byte[] il, MetadataReader metadata)
{
    var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)).ToDictionary(op => unchecked((ushort)op.Value));
    for (int offset = 0; offset < il.Length;)
    {
        int start = offset;
        ushort code = il[offset++];
        if (code == 0xfe) code = (ushort)(0xfe00 | il[offset++]);
        var opcode = opcodes[code];
        int size = opcode.OperandType switch
        {
            OperandType.InlineNone => 0,
            OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
            OperandType.InlineVar => 2,
            OperandType.InlineI8 or OperandType.InlineR => 8,
            OperandType.InlineSwitch => 4 + BitConverter.ToInt32(il, offset) * 4,
            _ => 4
        };
        if (opcode == OpCodes.Call || opcode == OpCodes.Callvirt || opcode == OpCodes.Newobj)
        {
            var handle = MetadataTokens.EntityHandle(BitConverter.ToInt32(il, offset));
            if (handle.Kind == HandleKind.MethodSpecification) handle = metadata.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
            string name = "", typeName = "";
            if (handle.Kind == HandleKind.MethodDefinition)
            {
                var definition = metadata.GetMethodDefinition((MethodDefinitionHandle)handle);
                name = metadata.GetString(definition.Name);
                typeName = metadata.GetString(metadata.GetTypeDefinition(definition.GetDeclaringType()).Name);
            }
            else if (handle.Kind == HandleKind.MemberReference)
            {
                var reference = metadata.GetMemberReference((MemberReferenceHandle)handle);
                name = metadata.GetString(reference.Name);
                if (reference.Parent.Kind == HandleKind.TypeReference)
                    typeName = metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)reference.Parent).Name);
                else if (reference.Parent.Kind == HandleKind.TypeDefinition)
                    typeName = metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)reference.Parent).Name);
            }
            yield return (start, typeName + "." + name);
        }
        offset += size;
    }
}
