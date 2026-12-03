using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace WhatIfGa.Tests;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class UnitTestAttribute : Attribute;

internal static class TestAssert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition) throw new InvalidOperationException(message ?? "Expected true, got false.");
    }

    public static void False(bool condition, string? message = null) =>
        True(!condition, message ?? "Expected false, got true.");

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message ?? "Values differ"}: expected <{expected}>, got <{actual}>.");
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string? message = null)
    {
        if (!expected.SequenceEqual(actual))
            throw new InvalidOperationException(message ?? "Sequences differ in values or order.");
    }

    public static T Throws<T>(Action action, string? message = null) where T : Exception
    {
        try { action(); }
        catch (T exception) { return exception; }
        catch (Exception exception)
        {
            throw new InvalidOperationException($"{message ?? "Wrong exception"}: expected {typeof(T).Name}, got {exception.GetType().Name}.", exception);
        }
        throw new InvalidOperationException($"{message ?? "Missing exception"}: expected {typeof(T).Name}.");
    }

    public static async Task<T> ThrowsAsync<T>(Func<Task> action, string? message = null) where T : Exception
    {
        try { await action(); }
        catch (T exception) { return exception; }
        catch (Exception exception)
        {
            throw new InvalidOperationException($"{message ?? "Wrong exception"}: expected {typeof(T).Name}, got {exception.GetType().Name}.", exception);
        }
        throw new InvalidOperationException($"{message ?? "Missing exception"}: expected {typeof(T).Name}.");
    }
}

/// <summary>Each test gets disposable synthetic files, never the application's user-data directory.</summary>
internal sealed class TestDirectory : IDisposable
{
    private readonly string _parent = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".build", "tests"));
    public string Root { get; }
    public string StorageDirectory => Path.Combine(Root, "storage");

    public TestDirectory()
    {
        Root = Path.Combine(_parent, "WhatIfGa-unit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string File(string name, string contents)
    {
        var path = Path.GetFullPath(Path.Combine(Root, name));
        if (!path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Test files must stay inside this test's directory.", nameof(name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose()
    {
        var root = Path.GetFullPath(Root);
        if (root.StartsWith(_parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(root).StartsWith("WhatIfGa-unit-", StringComparison.Ordinal))
            Directory.Delete(root, recursive: true);
    }
}

internal static class TestRunner
{
    private sealed record TestCase(string Name, string Suite, Func<Task> Run);
    private sealed record TestResult(string Name, string Suite, bool Passed, double DurationMilliseconds, string? Error);

    public static async Task<int> RunAsync(IEnumerable<(string Name, Func<Task> Run)> regressions, string[] args)
    {
        var tests = regressions.Select(test => new TestCase(test.Name, "regression", test.Run)).ToList();
        tests.AddRange(DiscoverUnitTests());
        string? filter = null;
        string? resultsPath = null;
        var suite = "all";
        var list = false;
        try
        {
            for (var index = 0; index < args.Length; index++)
            {
                switch (args[index])
                {
                    case "--help" or "-h": PrintUsage(); return 0;
                    case "--list": list = true; break;
                    case "--filter": filter = Next(); break;
                    case "--results": resultsPath = Next(); break;
                    case "--suite":
                        suite = Next().ToLowerInvariant();
                        if (suite is not ("all" or "unit" or "regression"))
                            throw new ArgumentException("--suite must be all, unit, or regression.");
                        break;
                    case "--verify-georgia-power":
                        var csv = Next();
                        var xlsx = Next();
                        tests.Add(new("Supplied Georgia Power CSV/XLSX parity", "external",
                            () => ImportRegressionTests.VerifySuppliedFiles(csv, xlsx)));
                        break;
                    case "--verify-bill-history":
                        var path = Next();
                        tests.Add(new("Supplied bill history", "external", () =>
                        {
                            BillHistoryRegressionTests.VerifySuppliedFile(path);
                            return Task.CompletedTask;
                        }));
                        break;
                    default: throw new ArgumentException($"Unknown option: {args[index]}");
                }

                string Next()
                {
                    if (++index >= args.Length) throw new ArgumentException("Missing option value.");
                    return args[index];
                }
            }
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            PrintUsage();
            return 2;
        }

        var selected = tests.Where(test => (suite == "all" || test.Suite == suite) &&
            (filter is null || test.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (selected.Length == 0)
        {
            Console.Error.WriteLine("No tests matched. Use --list to see available names.");
            return 2;
        }
        if (list)
        {
            foreach (var test in selected) Console.WriteLine($"[{test.Suite}] {test.Name}");
            Console.WriteLine($"{selected.Length} tests selected.");
            return 0;
        }

        var started = DateTimeOffset.UtcNow;
        var results = new List<TestResult>();
        foreach (var test in selected)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                await test.Run();
                results.Add(new(test.Name, test.Suite, true, watch.Elapsed.TotalMilliseconds, null));
                Console.WriteLine($"PASS  [{test.Suite}] {test.Name}");
            }
            catch (Exception exception)
            {
                results.Add(new(test.Name, test.Suite, false, watch.Elapsed.TotalMilliseconds, exception.ToString()));
                Console.Error.WriteLine($"FAIL  [{test.Suite}] {test.Name}: {exception}");
            }
        }

        var failed = results.Count(result => !result.Passed);
        Console.WriteLine($"\n{results.Count - failed}/{results.Count} tests passed; {failed} failed.");
        if (failed > 0)
        {
            Console.WriteLine("\nFailing tests (application issues are left unchanged):");
            foreach (var result in results.Where(result => !result.Passed)) Console.WriteLine("  " + result.Name);
        }
        if (resultsPath is not null)
        {
            try
            {
                var fullPath = Path.GetFullPath(resultsPath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                var report = new { StartedUtc = started, Total = results.Count, Passed = results.Count - failed, Failed = failed, Results = results };
                await System.IO.File.WriteAllTextAsync(fullPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"Results saved to {fullPath}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine($"Could not write results: {exception.Message}");
                return 2;
            }
        }
        return failed == 0 ? 0 : 1;
    }

    private static IEnumerable<TestCase> DiscoverUnitTests()
    {
        foreach (var method in typeof(TestRunner).Assembly.GetTypes().OrderBy(type => type.FullName, StringComparer.Ordinal)
                     .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                         .OrderBy(method => method.Name, StringComparer.Ordinal))
                     .Where(method => method.GetCustomAttribute<UnitTestAttribute>() is not null))
        {
            if (method.GetParameters().Length != 0 || (method.ReturnType != typeof(void) && method.ReturnType != typeof(Task)))
                throw new InvalidOperationException($"Unit test {method.Name} must be parameterless and return void or Task.");
            yield return new($"{method.DeclaringType!.Name}.{method.Name}", "unit", async () =>
            {
                object? returned;
                try { returned = method.Invoke(null, null); }
                catch (TargetInvocationException exception) when (exception.InnerException is not null)
                {
                    ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                    throw;
                }
                if (returned is Task task) await task;
            });
        }
    }

    private static void PrintUsage() => Console.WriteLine("""
        Run from the repository root:
          dotnet run --project WhatIfGa.Tests -- [options]
        Options:
          --list                       List selected tests without running them.
          --suite all|unit|regression   Select a suite (default: all).
          --filter <text>               Match part of a test name, ignoring case.
          --results <path.json>         Save each result and failure details as JSON.
          --verify-georgia-power <csv> <xlsx>  Also check supplied export parity.
          --verify-bill-history <path>  Also check a supplied bill-history export.
        Exit codes: 0 = passed; 1 = test failures; 2 = invalid arguments/report error.
        """);
}
