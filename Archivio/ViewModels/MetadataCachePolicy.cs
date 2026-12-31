using System;
using System.IO;

namespace Archivio.ViewModels;

/// <summary>永続化・メモリキャッシュを再利用できるか判定する共通ルール。</summary>
internal static class MetadataCachePolicy
{
    // 定期的な再検証を行い、更新日時を変更しない外部ツールにも追随できるようにする。
    internal static readonly TimeSpan MaxFolderCacheAge = TimeSpan.FromHours(24);

    internal static bool IsFolderCacheFresh(FolderCacheData? cache, DateTime utcNow)
    {
        if (cache is null)
        {
            return false;
        }

        var lastUpdated = cache.LastUpdated.Kind == DateTimeKind.Utc
            ? cache.LastUpdated
            : cache.LastUpdated.ToUniversalTime();
        var age = utcNow - lastUpdated;
        return age >= TimeSpan.Zero && age <= MaxFolderCacheAge;
    }

    internal static bool IsCurrent(CacheEntry? entry, FileInfo fileInfo)
    {
        return entry is not null
            && fileInfo.Exists
            && entry.FileSize == (ulong)fileInfo.Length
            && entry.LastWriteTime == new DateTimeOffset(fileInfo.LastWriteTimeUtc);
    }

    internal static bool IsCurrent(
        ulong cachedSize,
        DateTimeOffset cachedLastWriteTime,
        FileInfo fileInfo)
    {
        return fileInfo.Exists
            && cachedSize == (ulong)fileInfo.Length
            && cachedLastWriteTime == new DateTimeOffset(fileInfo.LastWriteTimeUtc);
    }
}
