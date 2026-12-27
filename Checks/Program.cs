using System.Reflection;

namespace Nrtk;

static class Check
{
    public static void That(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    static void Main()
    {
        foreach (var suite in Assembly.GetExecutingAssembly().GetTypes()
                     .Where(t => t.Name.EndsWith("Checks", StringComparison.Ordinal))
                     .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            suite.GetMethod("Run")!.CreateDelegate<Action>()();
            Console.WriteLine($"{suite.Name} OK");
        }
    }
}
