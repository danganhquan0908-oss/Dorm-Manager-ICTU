using System;
using System.Reflection;
using System.Threading.Tasks;

Console.WriteLine("=== Running DormFix Unit & Integration Tests in-process ===");

var assemblies = new[]
{
    Assembly.Load("DormFix.UnitTests"),
    Assembly.Load("DormFix.IntegrationTests")
};

int totalPassed = 0;
int totalFailed = 0;

foreach (var assembly in assemblies)
{
    Console.WriteLine($"\n==========================================");
    Console.WriteLine($"Assembly: {assembly.GetName().Name}");
    Console.WriteLine($"==========================================");

    var testClasses = assembly.GetTypes()
        .Where(t => t.IsClass && !t.IsAbstract && t.Name.EndsWith("Tests"))
        .OrderBy(t => t.Name)
        .ToList();

    foreach (var type in testClasses)
    {
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.GetCustomAttributes().Any(a => a.GetType().Name == "FactAttribute"))
            .OrderBy(m => m.Name)
            .ToList();

        if (!methods.Any()) continue;

        Console.WriteLine($"\nClass: {type.Name} ({methods.Count} facts)");

        foreach (var method in methods)
        {
            var testName = $"{type.Name}.{method.Name}";
            object? instance = null;
            try
            {
                instance = Activator.CreateInstance(type);
                var result = method.Invoke(instance, null);
                if (result is Task t)
                {
                    await t;
                }
                else if (result is ValueTask vt)
                {
                    await vt;
                }

                Console.WriteLine($"  [PASS] {method.Name}");
                totalPassed++;
            }
            catch (Exception ex)
            {
                var realEx = ex is TargetInvocationException tie ? tie.InnerException ?? tie : ex;
                Console.WriteLine($"  [FAIL] {method.Name}");
                Console.WriteLine($"         Error: {realEx.Message}");
                Console.WriteLine($"         {realEx.StackTrace}");
                totalFailed++;
            }
            finally
            {
                if (instance is IAsyncDisposable ad)
                {
                    try { await ad.DisposeAsync(); } catch { }
                }
                else if (instance is IDisposable d)
                {
                    try { d.Dispose(); } catch { }
                }
            }
        }
    }
}

Console.WriteLine($"\n==========================================");
Console.WriteLine($"TOTAL RESULTS: {totalPassed} passed, {totalFailed} failed");
Console.WriteLine($"==========================================");

if (totalFailed > 0) Environment.Exit(1);
