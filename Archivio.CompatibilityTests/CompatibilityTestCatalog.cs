namespace Archivio.CompatibilityTests;

internal sealed record CompatibilityTestCase(
    string Category,
    string Name,
    Action Action,
    bool RequiresFfmpeg = false)
{
    public string DisplayName => $"{Category} / {Name}";
}

/// <summary>
/// テストの分類と実行順だけを管理するカタログ。
/// 既存の単一プロセス互換性チェックを、テストランナーから実行できる形で管理する。
/// </summary>
internal static class CompatibilityTestCatalog
{
    internal static IReadOnlyList<CompatibilityTestCase> All { get; } = new List<CompatibilityTestCase>
    {
        new("Metadata unit", "metadata text sanitizer", MetadataUnitTests.TestMetadataTextSanitizer),
        new("Metadata unit", "FFprobe malformed JSON strings", MetadataUnitTests.TestFfprobeMalformedJsonStrings),
        new("Metadata unit", "cached technical metadata refresh", MetadataUnitTests.TestCachedItemWithoutTechnicalInfoNeedsRefresh),
        new("Metadata unit", "filename template service", MetadataUnitTests.TestMetadataFileNameTemplateService),
        new("Metadata unit", "batch metadata edit service", MetadataUnitTests.TestBatchMetadataEditService),
        new("Metadata unit", "stale metadata load preserves edits", MetadataUnitTests.TestStaleMetadataLoadDoesNotOverwriteEdits),
        new("Metadata unit", "batch rename planning service", MetadataUnitTests.TestBatchRenamePlanningService),
        new("Metadata unit", "custom editor value conversion", MetadataUnitTests.TestCustomMetadataEditorValueConversion),
        new("Metadata unit", "field format capabilities", MetadataUnitTests.TestMetadataFieldFormatCapabilities),
        new("Metadata unit", "file save operation state", MetadataUnitTests.TestFileSaveOperationState),
        new("Metadata unit", "video state compatibility facade", MetadataUnitTests.TestVideoFileStateBoundaries),
        new("Metadata unit", "save button notifications after image deletion", MetadataUnitTests.TestSaveButtonChangeNotificationsAfterImageDelete),
        new("Metadata unit", "selection generation guard", MetadataUnitTests.TestSelectionGenerationGuard),
        new("Metadata unit", "operation coordinator lifecycle", MetadataUnitTests.TestOperationCoordinatorLifecycle),

        new("MP4/MKV integration", "create isolated media fixtures", Mp4MkvIntegrationTests.CreateFixtures, true),
        new("MP4/MKV integration", "verification preserves technical information", Mp4MkvIntegrationTests.TestVerificationPreservesTechnicalInformation, true),
        new("MP4/MKV integration", "MP4 standard/custom metadata roundtrip", Mp4MkvIntegrationTests.TestMp4RoundTrip, true),
        new("MP4/MKV integration", "MKV standard/custom metadata roundtrip", Mp4MkvIntegrationTests.TestMkvRoundTrip, true),
        new("MP4/MKV integration", "direct and backup save modes", Mp4MkvIntegrationTests.TestMetadataSaveModes, true),
        new("MP4/MKV integration", "standard-only save preserves payload", Mp4MkvIntegrationTests.TestStandardOnlySaveKeepsPayload, true),
        new("MP4/MKV integration", "multiple cover images roundtrip", Mp4MkvIntegrationTests.TestMultipleImages, true),
        new("MP4/MKV integration", "metadata and images commit together", Mp4MkvIntegrationTests.TestMetadataAndImagesCommitTogether, true),
        new("MP4/MKV integration", "cover art image export preserves bytes", Mp4MkvIntegrationTests.TestCoverArtExport),
        new("MP4/MKV integration", "corrupt custom payload keeps standard tags", Mp4MkvIntegrationTests.TestCorruptCustomPayload, true),
        new("MP4/MKV integration", "typed metadata save errors", Mp4MkvIntegrationTests.TestTypedMetadataSaveErrors, true),
        new("MP4/MKV integration", "technical streams", Mp4MkvIntegrationTests.TestTechnicalStreams, true),
        new("MP4/MKV integration", "FFprobe timeout falls back to Windows properties", Mp4MkvIntegrationTests.TestProbeTimeoutFallsBackToWindows, true),

        new("Read-only formats", "other format refuses writes", ReadOnlyFormatTests.TestOtherFormatReadOnly, true),

        new("FFmpeg integration", "command construction and discovery", FfmpegIntegrationTests.TestFfmpegMediaService, true),
        new("FFmpeg integration", "process runner lifecycle", TestProcessRunner.RunProcessRunnerLifecycle),
        new("FFmpeg integration", "frame capture and thumbnail sheet", FfmpegIntegrationTests.TestFfmpegMediaProcessing, true),

        new("Cache/settings migration", "thumbnail cache capacity and LRU", CacheMigrationTests.TestThumbnailCacheCapacityAndLru),
        new("Cache/settings migration", "thumbnail cache mutations", CacheMigrationTests.TestThumbnailCacheMutation),
        new("Cache/settings migration", "metadata loading retries and cancellation", CacheMigrationTests.TestMetadataLoadCoordinator),
        new("Cache/settings migration", "direct file write requires opt-in", CacheMigrationTests.TestDirectFileWriteDefault),
        new("Cache/settings migration", "cache deletion failures are reported", CacheMigrationTests.TestClearCacheFailureIsReported),
        new("Cache/settings migration", "embedded tags survive technical timeout", CacheMigrationTests.TestEmbeddedTagsSurviveTechnicalLoadTimeout),
        new("Cache/settings migration", "legacy settings and snapshot migration", CacheMigrationTests.TestLegacyMigration),
        new("Cache/settings migration", "display visibility and order settings", CacheMigrationTests.TestDisplaySettings),
        new("Cache/settings migration", "unknown field IDs", CacheMigrationTests.TestUnknownFieldIds),
        new("Cache/settings migration", "cache freshness and external change detection", MetadataCachePolicyTests.TestCacheRejectsExternalChangesAndExpiry),

        new("File commit/external changes", "file operation naming rules", FileCommitTests.TestVideoFileOperationNamingRules),
        new("File commit/external changes", "metadata file commit modes", FileCommitTests.TestMetadataFileCommitModes, true),
        new("File commit/external changes", "external modifications detected", FileCommitTests.TestExternalModificationDetection, true),
        new("File commit/external changes", "failed save preserves original bytes", FileCommitTests.TestFailedSavePreservesOriginal, true),
        new("File commit/external changes", "direct-write does not create a backup", FileCommitTests.TestDirectWriteDoesNotCreateBackup),
        new("File commit/external changes", "CSV row formatting", FileCommitTests.TestVideoCsvRowFormatting)
    };
}
