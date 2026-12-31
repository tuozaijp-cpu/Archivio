using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Archivio.CompatibilityTests;

/// <summary>
/// Adapts the legacy compatibility catalog to the .NET test platform so that
/// the existing integration checks run under `dotnet test` and CI.
/// </summary>
[TestClass]
public sealed class CompatibilitySuiteTests
{
    [TestMethod]
    public void CompatibilityCatalogPasses()
    {
        var ffmpegAvailable = TestProcessRunner.DetectFfmpeg();
        TestFixture.Initialize(ffmpegAvailable);
        var failures = new List<string>();
        var skipped = 0;

        try
        {
            foreach (var test in CompatibilityTestCatalog.All)
            {
                if (test.RequiresFfmpeg && !ffmpegAvailable)
                {
                    skipped++;
                    continue;
                }

                try
                {
                    test.Action();
                }
                catch (Exception ex)
                {
                    failures.Add($"{test.DisplayName}: {ex.GetBaseException().Message}");
                }
            }
        }
        finally
        {
            if (!TestFixture.Cleanup())
            {
                failures.Add("Test fixture cleanup left a temporary directory behind.");
            }
        }

        if (skipped > 0)
        {
            TestContext.WriteLine($"Skipped {skipped} FFmpeg-dependent compatibility checks.");
        }

        Assert.IsTrue(
            failures.Count == 0,
            string.Join(Environment.NewLine, failures));
    }

    public TestContext TestContext { get; set; } = null!;
}
