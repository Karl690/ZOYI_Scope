using System;
using System.Collections.Generic;

namespace ZoyiScope
{
    internal static class ScaleLadder
    {
        // Displayed volts/div for a 1x probe. Same steps as zoyi_gui.
        private static readonly double[] VoltsPerDivision = { 0.02, 0.04, 0.05, 0.1, 0.2, 0.5, 1, 2, 2.5, 5, 10 };

        private static readonly double[] SecondsPerDivision = BuildTimeLadder();

        public static double StepVolts(double current, int direction)
        {
            return Step(VoltsPerDivision, current, direction);
        }

        // For labels: the ladder value within 3 percent (500.625 mV reads as 500 mV), else the value itself.
        public static double SnapVolts(double volts)
        {
            if (volts <= 0) return volts;
            double nearest = Step(VoltsPerDivision, volts, 0);
            return Math.Abs(nearest - volts) <= nearest * 0.03 ? nearest : volts;
        }

        public static double StepTime(double current, int direction)
        {
            return Step(SecondsPerDivision, current, direction);
        }

        private static double Step(double[] ladder, double current, int direction)
        {
            int nearest = 0;
            double bestDistance = double.MaxValue;
            double basis = current > 0 ? current : ladder[0];
            for (int index = 0; index < ladder.Length; index++)
            {
                double ratio = ladder[index] / basis;
                double distance = ratio > 1.0 ? ratio : 1.0 / ratio;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    nearest = index;
                }
            }
            int nextIndex = nearest + direction;
            if (nextIndex < 0) nextIndex = 0;
            if (nextIndex >= ladder.Length) nextIndex = ladder.Length - 1;
            return ladder[nextIndex];
        }

        private static double[] BuildTimeLadder()
        {
            var steps = new List<double>();
            for (int exponent = -8; exponent <= 1; exponent++)
            {
                double baseSeconds = Math.Pow(10.0, exponent);
                steps.Add(baseSeconds);
                steps.Add(baseSeconds * 2.0);
                if (exponent < 1) steps.Add(baseSeconds * 5.0); /* 10 ns through 20 s, no 50 s step */
            }
            return steps.ToArray();
        }
    }
}
