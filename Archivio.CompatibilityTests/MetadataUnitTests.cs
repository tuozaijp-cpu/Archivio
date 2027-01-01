using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Archivio.Models;
using Archivio.ViewModels;
using TagLib;
using Windows.Storage;
using IoFile = System.IO.File;
using static Archivio.CompatibilityTests.TestAssertions;
using static Archivio.CompatibilityTests.TestFixture;
using static Archivio.CompatibilityTests.TestProcessRunner;

namespace Archivio.CompatibilityTests;

internal static class MetadataUnitTests
{
    internal static void TestMetadataTextSanitizer()
    {
        var document = new MetadataDocument();
        document.Work.Title = "Title\0\u001f\u007f\u0085text";
        document.Work.Genres.Add("Genre\u000bvalue");
        document.PeopleAndStaff.Cast.Add(new CastCredit { PersonName = "Actor\u0001Name" });
        document.CustomFields["custom.text"] = new MetadataValue
        {
            Text = "Custom\u0002Text",
            TextValues = ["First\u0003Value", "Second"]
        };

        MetadataTextSanitizer.Sanitize(document);

        Assert(document.Work.Title == "Titletext", "control characters remained in a standard tag");
        Assert(document.Work.Genres.Single() == "Genrevalue", "control characters remained in a list tag");
        Assert(document.PeopleAndStaff.Cast.Single().PersonName == "ActorName", "control characters remained in a nested tag");
        Assert(document.CustomFields["custom.text"].Text == "CustomText"
            && document.CustomFields["custom.text"].TextValues.SequenceEqual(new[] { "FirstValue", "Second" }),
            "control characters remained in a custom tag");
        Assert(MetadataTextSanitizer.Sanitize("normal text") == "normal text", "ordinary text was changed");
    }

    internal static void TestFfprobeMalformedJsonStrings()
    {
        const string validJson = """
            {"format":{"duration":"1.0","bit_rate":"1000000"},"streams":[
            {"codec_type":"video","codec_name":"h264","codec_long_name":"H.264","avg_frame_rate":"24/1","bit_rate":"800000","tags":{"title":"Bad [tag]"}},
            {"codec_type":"audio","codec_name":"aac","codec_long_name":"AAC"}
            ]}
            """;
        var malformedJson = validJson.Replace("Bad [tag]", "Bad \\[tag]\rtitle", StringComparison.Ordinal);

        var result = MediaProbeService.ParseFfprobeJson(malformedJson);

        Assert(result.UsedFfprobe, "repaired FFprobe result was not marked as FFprobe data");
        Assert(result.FrameRate == 24 && result.VideoBitrate == 800000, "video technical fields were lost while repairing FFprobe JSON");
        Assert(result.VideoCodec == "H.264" && result.AudioCodec == "AAC", "codec fields were lost while repairing FFprobe JSON");
        Assert(result.Technical.PrimaryVideo?.TrackName == "Bad \\[tag]\rtitle", "malformed tag characters were not preserved");
    }

    internal static void TestCachedItemWithoutTechnicalInfoNeedsRefresh()
    {
        var item = new VideoFileItem("cached-video.mp4") { IsLoaded = true };
        Assert(MainPageViewModel.NeedsTechnicalMetadataRefresh(item),
            "cached item with no technical streams was treated as complete");

        item.FrameRate = "24";
        item.VideoBitrate = "800 kbps";
        item.VideoCompression = "H.264";
        item.SetTechnicalInfo(new VideoTechnicalInfo
        {
            VideoStreams = [new VideoStreamInfo { Codec = "h264" }],
            AudioStreams = [new AudioStreamInfo { Codec = "aac" }]
        });
        Assert(MainPageViewModel.NeedsTechnicalMetadataRefresh(item),
            "cached item with an audio stream but no audio codec was treated as complete");

        item.AudioFormat = "AAC";
        Assert(!MainPageViewModel.NeedsTechnicalMetadataRefresh(item),
            "item with complete displayed technical metadata was scheduled for another refresh");
    }

internal static void TestMetadataFieldFormatCapabilities()
    {
        Assert(!MetadataFieldCatalog.ListFields.Any(field => field.Id == "file.status"), "status column is still available");
        var mp4 = EmbeddedMetadataFormatAdapterSelector.Select("sample.mp4");
        var mkv = EmbeddedMetadataFormatAdapterSelector.Select("sample.mkv");
        var other = EmbeddedMetadataFormatAdapterSelector.Select("sample.mp3");

        Assert(mp4.GetFieldCapability("work.title") == MetadataFieldCapability.Native, "MP4 standard capability changed");
        Assert(mkv.GetFieldCapability("work.title") == MetadataFieldCapability.Native, "MKV standard capability changed");
        Assert(mp4.GetFieldCapability("work.subtitle") == MetadataFieldCapability.ArchivioCustom, "MP4 Archivio capability missing");
        Assert(mkv.GetFieldCapability("work.subtitle") == MetadataFieldCapability.ArchivioCustom, "MKV Archivio capability missing");
        Assert(mp4.GetFieldCapability("technical.duration") == MetadataFieldCapability.ReadOnly, "technical field became writable");
        Assert(other.GetFieldSupport("work.title").CanRead && !other.GetFieldSupport("work.title").CanWrite, "other format write policy changed");
        Assert(other.GetFieldSupport("work.subtitle").Capability == MetadataFieldCapability.Unsupported, "other format accepted Archivio field");
        Assert(other.GetFieldCapability("unknown.future-id") == MetadataFieldCapability.Unsupported, "unknown ID was not rejected");
    }

internal static void TestMetadataFileNameTemplateService()
    {
        var item = new VideoFileItem("video.mp4");
        item.Title = "Title:/ one";
        item.CatalogNumber = "CAT-01";
        item.StructuredMetadata.Work.Subtitle = "Subtitle";
        item.StructuredMetadata.Work.AlternateTitles = ["Alternate one", "Alternate two"];
        item.StructuredMetadata.PeopleAndStaff.Cast = new()
        {
            new CastCredit { PersonName = "Actor", CharacterName = "Role", IsLead = true, Order = 0 },
            new CastCredit { PersonName = "Second", Order = 1 }
        };
        item.ReleaseDate = new DateTimeOffset(2024, 2, 3, 0, 0, 0, TimeSpan.Zero);
        MetadataFieldCatalog.RefreshCustomFields(new[]
        {
            new CustomMetadataFieldDefinition { Id = "custom.filename-test", DisplayName = "Filename test", ValueType = "Text", Category = "Work", IsEditable = true }
        });
        item.StructuredMetadata.CustomFields["custom.filename-test"] = new MetadataValue { Text = "custom value" };

        var service = new MetadataFileNameTemplateService();
        Assert(service.Build(item, @"\work.title").FileName == "Title__ one.mp4", "basic filename value was not sanitized");
        Assert(service.Build(item, @"[\credits.cast.0][\credits.cast.1]").FileName == "[Actor][Second].mp4", "multiple cast values failed");
        Assert(service.Build(item, @"{work.subtitle}-[{\credits.cast.0.character}]").FileName == "Subtitle-[{Role}].mp4", "brace syntax or role failed");
        Assert(service.Build(item, @"[\work.alternate-titles.1]").FileName == "[Alternate two].mp4", "indexed metadata value failed");
        Assert(service.Build(item, @"[\custom.filename-test]-\dates.release").FileName == "[custom value]-2024-02-03.mp4", "custom/date value failed");
        Assert(service.Build(item, @"\credits.cast.0.lead").FileName == "true.mp4", "cast role flag failed");
        Assert(service.Build(item, @"\出演者0").FileName == "Actor.mp4", "Japanese cast alias failed");
        var unknownToken = service.Build(item, @"\unknown.id");
        Assert(!unknownToken.Succeeded && unknownToken.InvalidIds.Contains("unknown.id"), "unknown ID was not rejected and reported");
        var unknownBraceToken = service.Build(item, "{missing.field}");
        Assert(!unknownBraceToken.Succeeded && unknownBraceToken.InvalidIds.Contains("missing.field"), "unknown brace token was not rejected and reported");
        Assert(service.Build(item, @"[\タイトル]-[\品番]").FileName == "[Title__ one]-[CAT-01].mp4", "compatibility aliases failed");
        Assert(service.Build(item, @"literal{").FileName == "literal{.mp4", "unclosed brace was not preserved as literal text");
    }

internal static void TestBatchMetadataEditService()
{
    MetadataFieldCatalog.RefreshCustomFields(new[]
    {
        new CustomMetadataFieldDefinition
        {
            Id = "custom.batch-integer",
            DisplayName = "Batch integer",
            ValueType = "Integer",
            Category = "Technical",
            IsEditable = true
        }
    });

    try
    {
        var first = new VideoFileItem("first.mp4");
        var second = new VideoFileItem("second.mp4");
        first.Title = "Unselected field";
        second.Title = "Unselected field";
        first.StructuredMetadata.Work.Subtitle = "Original";
        second.StructuredMetadata.Work.Subtitle = "Original";

        var edits = new[]
        {
            new BatchMetadataFieldEdit("work.subtitle", string.Empty),
            new BatchMetadataFieldEdit("work.alternate-titles", "Alternate A; Alternate B"),
            new BatchMetadataFieldEdit("custom.batch-integer", "42")
        };
        Assert(BatchMetadataEditService.TryCreatePlan(edits, out var plan, out _),
            "valid standard and custom batch values were rejected");

        BatchMetadataEditService.Apply(first, plan);
        BatchMetadataEditService.Apply(second, plan);

        Assert(first.StructuredMetadata.Work.Subtitle == string.Empty
            && second.StructuredMetadata.Work.Subtitle == string.Empty,
            "checked blank standard value did not clear the field for all videos");
        Assert(first.StructuredMetadata.Work.AlternateTitles.SequenceEqual(new[] { "Alternate A", "Alternate B" })
            && second.StructuredMetadata.Work.AlternateTitles.SequenceEqual(new[] { "Alternate A", "Alternate B" })
            && !ReferenceEquals(first.StructuredMetadata.Work.AlternateTitles, second.StructuredMetadata.Work.AlternateTitles),
            "standard multi-text values were not independently applied to each video");
        Assert(first.StructuredMetadata.CustomFields["custom.batch-integer"].Integer == 42
            && second.StructuredMetadata.CustomFields["custom.batch-integer"].Integer == 42,
            "custom integer value was not applied to all videos");
        Assert(!ReferenceEquals(
                first.StructuredMetadata.CustomFields["custom.batch-integer"],
                second.StructuredMetadata.CustomFields["custom.batch-integer"]),
            "batch-applied custom values were shared between videos");
        Assert(first.Title == "Unselected field" && second.Title == "Unselected field",
            "an unchecked metadata field was modified");
        Assert(first.DirtyCustomMetadataFieldIds.Contains("work.subtitle")
            && first.DirtyCustomMetadataFieldIds.Contains("custom.batch-integer"),
            "batch edits did not mark the stable metadata IDs as changed");

        Assert(BatchMetadataEditService.TryCreatePlan(
            new[] { new BatchMetadataFieldEdit("custom.batch-integer", string.Empty) },
            out var clearPlan,
            out _),
            "an empty custom value was rejected");
        BatchMetadataEditService.Apply(second, clearPlan);
        Assert(second.StructuredMetadata.CustomFields["custom.batch-integer"].Integer is null,
            "checked blank custom value did not clear the field");

        var invalidEdit = new[]
        {
            new BatchMetadataFieldEdit("custom.batch-integer", "not-an-integer")
        };
        Assert(!BatchMetadataEditService.TryCreatePlan(invalidEdit, out _, out var invalidId)
            && invalidId == "custom.batch-integer",
            "invalid custom numeric input was not rejected before application");
        Assert(first.StructuredMetadata.CustomFields["custom.batch-integer"].Integer == 42,
            "invalid input changed the existing value");
        Assert(!BatchMetadataEditService.TryCreatePlan(
            new[] { new BatchMetadataFieldEdit("evaluation.rating", "6") },
            out _,
            out _),
            "out-of-range standard rating was accepted");
        Assert(BatchMetadataEditService.EditableFields.Any(field => field.Id == "custom.batch-integer"),
            "an editable custom field was excluded because of its category");
        Assert(!BatchMetadataEditService.EditableFields.Any(field =>
            !field.IsCustom
                && field.Category is MetadataFieldCategory.File or MetadataFieldCategory.Artwork or MetadataFieldCategory.Technical),
            "read-only standard fields were included in batch editing");
    }
    finally
    {
        MetadataFieldCatalog.RefreshCustomFields(null);
    }
}

internal static void TestStaleMetadataLoadDoesNotOverwriteEdits()
{
    var item = new VideoFileItem("metadata-load-race.mp4") { Title = "Original" };
    item.ResetChangeTracking();
    var loadRevision = item.MetadataRevision;

    item.Title = "Batch value";
    item.MarkCustomMetadataFieldChanged("work.title");
    var staleMetadata = new VideoMetadataSnapshot { Title = "Old disk value" };

    Assert(!MainPageViewModel.TryApplyLoadedMetadataToItem(item, staleMetadata, loadRevision),
        "a background metadata load overwrote an unsaved batch edit");
    Assert(item.Title == "Batch value" && item.DirtyCustomMetadataFieldIds.Contains("work.title"),
        "the batch edit or its dirty state was lost during a concurrent load");

    item.ResetChangeTracking();
    loadRevision = item.MetadataRevision;
    item.AdvanceMetadataRevision();
    Assert(!MainPageViewModel.TryApplyLoadedMetadataToItem(item, staleMetadata, loadRevision),
        "a metadata load started before a successful save overwrote the saved value");

    Assert(MainPageViewModel.TryApplyLoadedMetadataToItem(
            item,
            new VideoMetadataSnapshot { Title = "Fresh disk value" },
            item.MetadataRevision),
        "a current metadata load was not applied");
    Assert(item.Title == "Fresh disk value", "the current metadata snapshot was not applied");

    item.BeginFileSaveOperation();
    try
    {
        Assert(!MainPageViewModel.TryApplyLoadedMetadataToItem(
                item,
                staleMetadata,
                item.MetadataRevision),
            "a metadata load overwrote values while the file was being saved");
    }
    finally
    {
        item.EndFileSaveOperation();
    }
}

internal static void TestBatchRenamePlanningService()
{
    var directory = Path.Combine(TestFixture.Root, "batch-rename-planning");
    Directory.CreateDirectory(directory);
    IoFile.WriteAllText(Path.Combine(directory, "reserved.mp4"), string.Empty);

    var duplicateOne = new VideoFileItem(Path.Combine(directory, "one.mp4")) { Title = "duplicate" };
    var duplicateTwo = new VideoFileItem(Path.Combine(directory, "two.mp4")) { Title = "duplicate" };
    var unchanged = new VideoFileItem(Path.Combine(directory, "unchanged.mp4")) { Title = "unchanged" };
    var occupied = new VideoFileItem(Path.Combine(directory, "occupied-source.mp4")) { Title = "reserved" };
    var ready = new VideoFileItem(Path.Combine(directory, "ready-source.mp4")) { Title = "fresh" };

    var candidates = new BatchRenamePlanningService().Build(
        new[] { duplicateOne, duplicateTwo, unchanged, occupied, ready },
        @"\work.title");

    Assert(candidates[0].Disposition == BatchRenameDisposition.Collision
        && candidates[1].Disposition == BatchRenameDisposition.Collision,
        "duplicate batch targets were not both marked as collisions");
    Assert(candidates[2].Disposition == BatchRenameDisposition.Unchanged,
        "a file already matching its generated name was not skipped");
    Assert(candidates[3].Disposition == BatchRenameDisposition.Collision,
        "an existing file collision was not detected");
    Assert(candidates[4].Disposition == BatchRenameDisposition.Ready
        && candidates[4].NewName == "fresh.mp4",
        "a non-conflicting generated name was not available");

    var invalid = new BatchRenamePlanningService().Build(new[] { ready }, @"\unknown.field");
    Assert(invalid[0].Disposition == BatchRenameDisposition.InvalidTemplate
        && invalid[0].InvalidFieldIds.Contains("unknown.field"),
        "invalid filename template was not reported");
}

internal static void TestFileSaveOperationState()
    {
        var item = new VideoFileItem("video.mp4");
        var stateNotifications = 0;
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(VideoFileItem.IsFileSaveInProgress))
            {
                stateNotifications++;
            }
        };
        Assert(!item.IsFileSaveInProgress, "file save state should start inactive");

        item.BeginFileSaveOperation();
        item.BeginFileSaveOperation();
        Assert(item.IsFileSaveInProgress, "file save state was not activated");
        Assert(stateNotifications == 1, "starting overlapping saves emitted an unexpected state notification");

        item.EndFileSaveOperation();
        Assert(item.IsFileSaveInProgress, "file save state ended while another save was active");
        Assert(stateNotifications == 1, "ending one of overlapping saves emitted an unexpected state notification");

        item.EndFileSaveOperation();
        Assert(!item.IsFileSaveInProgress, "file save state did not return to inactive");
        Assert(stateNotifications == 2, "ending the final save did not notify state change");
    }

internal static void TestVideoFileStateBoundaries()
    {
        var item = new VideoFileItem("state-test.mp4");
        var titleNotification = false;
        item.PropertyChanged += (_, args) => titleNotification |= args.PropertyName == nameof(VideoFileItem.Title);
        Assert(item.FileInfoState.FullPath == "state-test.mp4" && item.FileInfoState.FileName == "state-test.mp4",
            "file information state was not initialized without StorageFile");

        item.FileSizeBytes = 123;
        item.Title = "State title";
        item.CoverArtImages = new List<CoverArtImageData>
        {
            new() { Data = [1, 2, 3], MimeType = "image/jpeg" }
        };
        item.IsCoverArtDirty = true;
        item.MarkCustomMetadataFieldChanged("custom.stable-id");

        Assert(item.FileInfoState.FileSizeBytes == 123, "file information state did not track the compatibility property");
        Assert(item.MetadataState.Title == "State title" && titleNotification,
            "metadata state and compatibility notification were not synchronized");
        Assert(item.CoverArtState.Images.Count == 1 && item.CoverArtState.IsDirty,
            "cover art state did not track binary image state");
        Assert(item.ChangeTrackingState.DirtyCustomFieldIds.Contains("custom.stable-id"),
            "change tracking state did not retain the stable field ID");
        Assert(item.CoverArtState.Images.All(image => image.Data is not null),
            "cover art state contains invalid image data");
    }

internal static void TestSaveButtonChangeNotificationsAfterImageDelete()
    {
        var item = new VideoFileItem("change-notification.mp4");
        item.CoverArtImages = new List<CoverArtImageData>
        {
            new() { Data = [1, 2, 3], MimeType = "image/jpeg" }
        };
        item.HasCoverArt = true;
        item.ResetCoverArtChangeTracking();
        item.ResetMetadataChangeTracking();

        var coverArtNotification = false;
        var metadataNotification = false;
        item.PropertyChanged += (_, args) =>
        {
            coverArtNotification |= args.PropertyName == nameof(VideoFileItem.HasCoverArtChangesNotify);
            metadataNotification |= args.PropertyName == nameof(VideoFileItem.HasMetadataChangesNotify);
        };

        item.CoverArtImages.Clear();
        item.CoverArts.Clear();
        item.HasCoverArt = false;
        item.SelectedCoverArtIndex = -1;
        item.NotifyCoverArtPropertiesChanged();
        item.ResetCoverArtChangeTracking();

        item.CoverArtImages.Add(new CoverArtImageData { Data = [4, 5, 6], MimeType = "image/png" });
        item.CoverArts.Add(null!);
        item.HasCoverArt = true;
        item.IsCoverArtDirty = true;
        item.NotifyCoverArtPropertiesChanged();
        item.Title = "changed after image save";

        Assert(item.HasCoverArtChangesNotify && coverArtNotification,
            "adding a new image after deletion did not notify the cover-art save state");
        Assert(item.HasMetadataChangesNotify && metadataNotification,
            "editing metadata did not notify the metadata save state");
    }

internal static void TestSelectionGenerationGuard()
    {
        var guard = new SelectionGenerationGuard();
        var first = guard.Begin();
        var second = guard.Begin();
        Assert(!guard.IsCurrent(first) && guard.IsCurrent(second),
            "a previous selection generation was still considered current");
    }

internal static void TestOperationCoordinatorLifecycle()
    {
        using var coordinator = new OperationCoordinator();
        var busyChanges = new List<bool>();
        coordinator.BusyChanged += busy => busyChanges.Add(busy);

        var first = coordinator.Start();
        using var firstBusy = coordinator.EnterBusy();
        using var secondBusy = coordinator.EnterBusy();
        var second = coordinator.Start();

        Assert(first.Token.IsCancellationRequested, "starting a newer operation did not cancel the previous operation");
        Assert(!first.IsCurrent && second.IsCurrent, "operation generation did not reject stale work");
        Assert(busyChanges.Count == 1 && busyChanges[0], "busy scope was not reference counted on entry");

        firstBusy.Dispose();
        Assert(busyChanges.Count == 1, "busy state ended while a nested operation was still active");
        secondBusy.Dispose();
        Assert(busyChanges.Count == 2 && !busyChanges[1], "busy state did not end after the final scope");

        coordinator.Cancel();
        Assert(second.Token.IsCancellationRequested, "explicit cancellation did not cancel the active operation");

        using var closingCoordinator = new OperationCoordinator();
        var closingOperation = closingCoordinator.Start();
        closingCoordinator.Dispose();
        Assert(closingOperation.Token.IsCancellationRequested && !closingOperation.IsCurrent,
            "disposing the coordinator did not cancel and invalidate screen-scoped work");
    }

internal static void TestCustomMetadataEditorValueConversion()
    {
        var multipleText = new MetadataValue();
        multipleText.SetEditorValue(MetadataFieldValueType.MultipleText, "First; Second\r\nThird");
        Assert(multipleText.Kind == MetadataValueKind.MultipleText, "multiple text value kind was not set");
        Assert(multipleText.TextValues.SequenceEqual(new[] { "First", "Second", "Third" }), "multiple text values were not parsed");
        Assert(multipleText.ToEditorText() == "First; Second\r\nThird", "multiple text editor value did not roundtrip");

        var decimalValue = new MetadataValue();
        decimalValue.SetEditorValue(MetadataFieldValueType.Decimal, "12.5");
        Assert(decimalValue.Kind == MetadataValueKind.Decimal && decimalValue.Decimal == 12.5m, "decimal value was not parsed invariantly");
        Assert(decimalValue.ToEditorText() == "12.5", "decimal editor value was not formatted invariantly");

        var dateValue = new MetadataValue();
        dateValue.SetEditorValue(MetadataFieldValueType.Date, "2024-02-03");
        Assert(dateValue.Kind == MetadataValueKind.Date && dateValue.Date?.Date == new DateTimeOffset(2024, 2, 3, 0, 0, 0, TimeSpan.Zero).Date, "date value was not parsed");
        Assert(dateValue.ToEditorText() == "2024-02-03", "date editor value was not formatted");
    }
}

