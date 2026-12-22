using System;
using System.Linq;
using System.Reflection;

namespace SampleNetFramework
{
    internal static class Program
    {
        private static int Main()
        {
            Console.WriteLine("NET48 selftest starting");
            string message = "NET48" + "-PASS";
            string reflected = Secret.HiddenValue();
            int total = Enumerable.Range(1, 5).Sum();

            if (message == "NET48-PASS" && reflected == "hidden48" && total == 15)
            {
                Console.WriteLine("SELFTEST PASS");
                return 0;
            }

            Console.WriteLine("SELFTEST FAIL");
            return 1;
        }
    }

    internal static class Secret
    {
        public static string HiddenValue()
        {
            return "hidden" + "48";
        }
    }
}
