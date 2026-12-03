namespace Time2Work.Utils
{
    internal static class AttractionMath
    {
        // RT event attraction can exceed the range whose square fits an int.
        internal static float TourismContribution(int attractiveness)
        {
            float value = attractiveness;
            return value * value / 10000f;
        }
    }
}
