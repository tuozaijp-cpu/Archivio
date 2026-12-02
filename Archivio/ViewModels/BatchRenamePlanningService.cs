using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Archivio.Models;

namespace Archivio.ViewModels;

internal enum BatchRenameDisposition
{
    Ready,
    InvalidTemplate,
    Collision,
    Unchanged
}

internal sealed record BatchRenameCandidate(
    VideoFileItem Video,
    string? NewName,
    BatchRenameDisposition Disposition,
    IReadOnlyList<string> InvalidFieldIds);

internal sealed class BatchRenamePlanningService
{
    public IReadOnlyList<BatchRenameCandidate> Build(IReadOnlyList<VideoFileItem> videos, string template)
    {
        var templateService = new MetadataFileNameTemplateService();
        var candidates = videos
            .Select(video => (Video: video, Result: templateService.Build(video, template)))
            .ToArray();
        var duplicateTargets = candidates
            .Where(candidate => candidate.Result.Succeeded)
            .GroupBy(candidate => GetTargetPath(candidate.Video, candidate.Result.FileName), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return candidates.Select(candidate =>
        {
            if (!candidate.Result.Succeeded)
            {
                return new BatchRenameCandidate(
                    candidate.Video,
                    null,
                    BatchRenameDisposition.InvalidTemplate,
                    candidate.Result.InvalidIds);
            }

            var targetPath = GetTargetPath(candidate.Video, candidate.Result.FileName);
            if (duplicateTargets.Contains(targetPath)
                || !string.Equals(
                    Path.GetFullPath(candidate.Video.FullPath),
                    targetPath,
                    StringComparison.OrdinalIgnoreCase)
                    && (File.Exists(targetPath) || Directory.Exists(targetPath)))
            {
                return new BatchRenameCandidate(
                    candidate.Video,
                    candidate.Result.FileName,
                    BatchRenameDisposition.Collision,
                    Array.Empty<string>());
            }

            var disposition = string.Equals(
                Path.GetFullPath(candidate.Video.FullPath),
                targetPath,
                StringComparison.OrdinalIgnoreCase)
                ? BatchRenameDisposition.Unchanged
                : BatchRenameDisposition.Ready;
            return new BatchRenameCandidate(
                candidate.Video,
                candidate.Result.FileName,
                disposition,
                Array.Empty<string>());
        }).ToArray();
    }

    private static string GetTargetPath(VideoFileItem video, string newName)
    {
        var directory = Path.GetDirectoryName(video.FullPath) ?? string.Empty;
        return Path.GetFullPath(Path.Combine(directory, newName));
    }
}
