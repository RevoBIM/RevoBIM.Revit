using System;
using System.Collections.Generic;

namespace RevoBIM.Tests
{
    internal static class Check
    {
        private static readonly List<string> Failed = new List<string>();
        private static int count;

        public static void That(string what, bool ok)
        {
            count++;
            if (!ok) Failed.Add(what);
        }

        public static void Near(string what, double expected, double actual, double tolerance = 1e-6)
        {
            That(what + ": expected " + expected.ToString("R") + ", got " + actual.ToString("R"), Math.Abs(expected - actual) <= tolerance);
        }

        public static void Same<T>(string what, T expected, T actual)
        {
            That(what + ": expected " + expected + ", got " + actual, Equals(expected, actual));
        }

        public static int Report()
        {
            foreach (string failure in Failed) Console.WriteLine("FAILED  " + failure);
            Console.WriteLine(count + " checks, " + Failed.Count + " failed");
            return Failed.Count == 0 ? 0 : 1;
        }
    }

    internal static class Program
    {
        private static int Main()
        {
            LegendScalerTests.Run();
            EngineTests.Run();
            return Check.Report();
        }
    }
}
