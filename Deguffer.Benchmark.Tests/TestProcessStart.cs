using System.Runtime.CompilerServices;
using Deguffer.Testing;

namespace Deguffer.Benchmark.Tests;

/// <summary>Runs as the test host loads this assembly, before any test can run. See <see cref="TestProcess"/>.</summary>
internal static class TestProcessStart
{
    [ModuleInitializer]
    internal static void Isolate() => TestProcess.Isolate();
}
