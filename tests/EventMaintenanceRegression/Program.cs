using P = Time2Work.Utils.SpecialEventSchedulePolicy;
int checks = 0;
void Check(bool result, string name) { if (!result) throw new Exception(name); checks++; }
foreach (int daysPerMonth in Enumerable.Range(1, 30))
{
    int length = daysPerMonth * 12;
    DateTime end = new DateTime(2026, 1, 1).AddDays(length - 1);
    Check(P.IsNewYearsEve(end, length), "Final custom-year day must be NYE for length " + length);
    Check(!P.IsNewYearsEve(end.AddDays(-1), length), "Previous day is not NYE for length " + length);
}
Check(!P.IsNewYearsEve(new DateTime(2026, 1, 1), 0), "Invalid year length cannot schedule NYE");
Check(P.IsPreparationDue(false, -1, 1, 0, 0, false), "Initial/load preparation is immediate");
Check(!P.IsPreparationDue(true, 1, 1, 3, 5, false), "Repeated passes inside generation window do no preparation");
Check(!P.IsPreparationDue(true, 1, 1, 20, 0, false), "Stable day skips venue materialization all evening");
Check(!P.IsPreparationDue(true, 1, 2, 3, 3, false), "Next day's early window preserves previous schedule");
Check(P.IsPreparationDue(true, 1, 2, 3, 4, false), "New day prepares at opening boundary");
Check(P.IsPreparationDue(true, 1, 2, 3, 10, false), "Missed exact window can catch up");
Check(P.IsPreparationDue(true, 1, 2, 16, 0, false), "Large frame/time jump can catch up");
Check(P.IsPreparationDue(true, 1, 1, 8, 0, true), "New/replaced event providers invalidate same-day snapshot");
Check(!P.IsPreparationDue(true, 2, 2, 8, 0, false), "Completed empty venue preparation does not hot-loop");
Console.WriteLine($"PASS: {checks} production event calendar/cadence checks; no Unity world or event generation executed.");
