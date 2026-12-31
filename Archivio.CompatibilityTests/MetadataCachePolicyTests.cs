using System;
using System.IO;
using Archivio.ViewModels;
using static Archivio.CompatibilityTests.TestAssertions;
using static Archivio.CompatibilityTests.TestFixture;

namespace Archivio.CompatibilityTests;

internal static class MetadataCachePolicyTests
{
    internal static void TestCacheRejectsExternalChangesAndExpiry()
    {
        var path = Path.Combine(TestFixture.Root, $"cache-policy-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, "initial bytes"u8.ToArray());
        var fileInfo = new FileInfo(path);
        var entry = new CacheEntry
        {
            FileSize = (ulong)fileInfo.Length,
            LastWriteTime = new DateTimeOffset(fileInfo.LastWriteTimeUtc),
            Metadata = new VideoMetadataSnapshot()
        };

        Assert(MetadataCachePolicy.IsCurrent(entry, fileInfo),
            "an unchanged file was rejected by the cache policy");

        File.AppendAllText(path, "external change");
        Assert(!MetadataCachePolicy.IsCurrent(entry, new FileInfo(path)),
            "an externally changed file was accepted by the cache policy");

        var fresh = new FolderCacheData { LastUpdated = DateTime.UtcNow.AddHours(-23) };
        var expired = new FolderCacheData { LastUpdated = DateTime.UtcNow.AddHours(-25) };
        Assert(MetadataCachePolicy.IsFolderCacheFresh(fresh, DateTime.UtcNow),
            "a recent folder cache was treated as expired");
        Assert(!MetadataCachePolicy.IsFolderCacheFresh(expired, DateTime.UtcNow),
            "an expired folder cache was treated as fresh");
    }
}
