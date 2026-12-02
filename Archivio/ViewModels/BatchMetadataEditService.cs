using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Archivio.Models;

namespace Archivio.ViewModels;

internal sealed record BatchMetadataFieldEdit(string FieldId, string Value);

internal sealed record BatchMetadataEditPlanItem(MetadataFieldDefinition Definition, object? Value);

internal static class BatchMetadataEditService
{
    public static IReadOnlyList<MetadataFieldDefinition> EditableFields
        => MetadataFieldCatalog.All
            .Where(definition => definition.IsEditable
                && (definition.IsCustom
                    || definition.Category is not (MetadataFieldCategory.File or MetadataFieldCategory.Artwork or MetadataFieldCategory.Technical)
                    && !string.IsNullOrWhiteSpace(definition.DetailsBindingPath)))
            .ToArray();

    public static bool TryCreatePlan(
        IEnumerable<BatchMetadataFieldEdit> edits,
        out IReadOnlyList<BatchMetadataEditPlanItem> plan,
        out string invalidFieldId)
    {
        var parsedEdits = new List<BatchMetadataEditPlanItem>();
        foreach (var edit in edits)
        {
            var definition = MetadataFieldCatalog.FindById(edit.FieldId);
            if (definition is null || !EditableFields.Contains(definition))
            {
                plan = Array.Empty<BatchMetadataEditPlanItem>();
                invalidFieldId = edit.FieldId;
                return false;
            }

            if (definition.IsCustom)
            {
                if (!TryCreateCustomValue(definition.ValueType, edit.Value, out var customValue))
                {
                    plan = Array.Empty<BatchMetadataEditPlanItem>();
                    invalidFieldId = definition.Id;
                    return false;
                }

                parsedEdits.Add(new BatchMetadataEditPlanItem(definition, customValue));
                continue;
            }

            if (string.IsNullOrWhiteSpace(definition.DetailsBindingPath)
                || !TryGetPropertyType(definition.DetailsBindingPath, out var propertyType)
                || !TryConvertValue(definition.ValueType, edit.Value, propertyType, out var value))
            {
                plan = Array.Empty<BatchMetadataEditPlanItem>();
                invalidFieldId = definition.Id;
                return false;
            }

            parsedEdits.Add(new BatchMetadataEditPlanItem(definition, value));
        }

        plan = parsedEdits;
        invalidFieldId = string.Empty;
        return true;
    }

    public static void Apply(VideoFileItem item, IReadOnlyList<BatchMetadataEditPlanItem> plan)
    {
        item.StructuredMetadata.EnsureInitialized();
        foreach (var edit in plan)
        {
            var definition = edit.Definition;
            if (definition.IsCustom)
            {
                item.StructuredMetadata.CustomFields[definition.CustomFieldId ?? definition.Id] =
                    CloneMetadataValue((MetadataValue)edit.Value!);
            }
            else
            {
                SetPropertyPath(item, definition.DetailsBindingPath!, CloneValue(edit.Value));
            }

            item.MarkCustomMetadataFieldChanged(definition.Id);
        }
    }

    private static bool TryCreateCustomValue(MetadataFieldValueType valueType, string rawValue, out MetadataValue value)
    {
        value = new MetadataValue();
        var isEmpty = string.IsNullOrWhiteSpace(rawValue);
        value.Kind = valueType switch
        {
            MetadataFieldValueType.MultipleText => MetadataValueKind.MultipleText,
            MetadataFieldValueType.Date => MetadataValueKind.Date,
            MetadataFieldValueType.Integer => MetadataValueKind.Integer,
            MetadataFieldValueType.Decimal => MetadataValueKind.Decimal,
            MetadataFieldValueType.Boolean => MetadataValueKind.Boolean,
            MetadataFieldValueType.Rating => MetadataValueKind.Rating,
            _ => MetadataValueKind.Text
        };
        value.Text = rawValue.Length == 0 ? null : rawValue;

        switch (valueType)
        {
            case MetadataFieldValueType.Text:
                return true;
            case MetadataFieldValueType.MultipleText:
                value.TextValues = SplitMultipleText(rawValue);
                return true;
            case MetadataFieldValueType.Date:
                if (isEmpty) return true;
                if (!DateTimeOffset.TryParse(rawValue, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    return false;
                }
                value.Date = date;
                return true;
            case MetadataFieldValueType.Integer:
                if (isEmpty) return true;
                if (!long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
                {
                    return false;
                }
                value.Integer = integer;
                return true;
            case MetadataFieldValueType.Decimal:
            case MetadataFieldValueType.Rating:
                if (isEmpty) return true;
                if (!decimal.TryParse(rawValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var decimalValue))
                {
                    return false;
                }
                if (valueType == MetadataFieldValueType.Rating) value.Rating = decimalValue;
                else value.Decimal = decimalValue;
                return true;
            case MetadataFieldValueType.Boolean:
                if (isEmpty) return true;
                if (!bool.TryParse(rawValue, out var boolean))
                {
                    return false;
                }
                value.Boolean = boolean;
                return true;
            default:
                return false;
        }
    }

    private static bool TryConvertValue(
        MetadataFieldValueType valueType,
        string rawValue,
        Type propertyType,
        out object? convertedValue)
    {
        var nullableType = Nullable.GetUnderlyingType(propertyType);
        var targetType = nullableType ?? propertyType;
        if (targetType == typeof(string))
        {
            convertedValue = rawValue;
            return true;
        }

        if (targetType == typeof(List<string>))
        {
            convertedValue = SplitMultipleText(rawValue);
            return true;
        }

        if (string.IsNullOrWhiteSpace(rawValue))
        {
            if (nullableType is not null)
            {
                convertedValue = null;
                return true;
            }

            if (targetType == typeof(DateTimeOffset))
            {
                convertedValue = new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
                return true;
            }

            if (targetType.IsValueType)
            {
                convertedValue = Activator.CreateInstance(targetType);
                return true;
            }

            convertedValue = null;
            return true;
        }

        if (valueType == MetadataFieldValueType.Rating)
        {
            if (!int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stars)
                || stars is < 0 or > 5)
            {
                convertedValue = null;
                return false;
            }
            convertedValue = stars;
            return true;
        }

        if (targetType == typeof(DateTimeOffset))
        {
            if (DateTimeOffset.TryParse(rawValue, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOffset))
            {
                convertedValue = dateOffset;
                return true;
            }
            return SetFailure(out convertedValue);
        }

        if (targetType == typeof(DateTime))
        {
            if (DateTime.TryParse(rawValue, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime))
            {
                convertedValue = dateTime;
                return true;
            }
            return SetFailure(out convertedValue);
        }

        if (targetType == typeof(int))
        {
            if (int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
            {
                convertedValue = integer;
                return true;
            }
            return SetFailure(out convertedValue);
        }

        if (targetType == typeof(long))
        {
            if (long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longInteger))
            {
                convertedValue = longInteger;
                return true;
            }
            return SetFailure(out convertedValue);
        }

        if (targetType == typeof(decimal))
        {
            if (decimal.TryParse(rawValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            {
                convertedValue = number;
                return true;
            }
            return SetFailure(out convertedValue);
        }

        if (targetType == typeof(bool))
        {
            if (bool.TryParse(rawValue, out var boolean))
            {
                convertedValue = boolean;
                return true;
            }
            return SetFailure(out convertedValue);
        }

        convertedValue = null;
        return false;
    }

    private static bool SetFailure(out object? value)
    {
        value = null;
        return false;
    }

    private static bool TryGetPropertyType(string propertyPath, out Type propertyType)
    {
        var currentType = typeof(VideoFileItem);
        var segments = propertyPath.Split('.', StringSplitOptions.RemoveEmptyEntries);
        PropertyInfo? finalProperty = null;
        foreach (var segment in segments)
        {
            finalProperty = currentType.GetProperty(segment, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
            if (finalProperty is null)
            {
                propertyType = typeof(void);
                return false;
            }

            currentType = finalProperty.PropertyType;
        }

        propertyType = currentType;
        return finalProperty?.CanWrite == true;
    }

    private static void SetPropertyPath(VideoFileItem item, string propertyPath, object? value)
    {
        var segments = propertyPath.Split('.', StringSplitOptions.RemoveEmptyEntries);
        object parent = item;
        for (var index = 0; index < segments.Length - 1; index++)
        {
            var property = parent.GetType().GetProperty(segments[index], BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)
                ?? throw new InvalidOperationException($"Metadata property '{segments[index]}' was not found.");
            parent = property.GetValue(parent)
                ?? throw new InvalidOperationException($"Metadata property '{segments[index]}' is unavailable.");
        }

        var targetProperty = parent.GetType().GetProperty(segments[^1], BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)
            ?? throw new InvalidOperationException($"Metadata property '{segments[^1]}' was not found.");
        if (!targetProperty.CanWrite)
        {
            throw new InvalidOperationException($"Metadata property '{segments[^1]}' is read-only.");
        }

        targetProperty.SetValue(parent, value);
    }

    private static List<string> SplitMultipleText(string value)
        => value.Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Trim())
            .Where(entry => entry.Length > 0)
            .ToList();

    private static object? CloneValue(object? value)
        => value switch
        {
            MetadataValue metadataValue => CloneMetadataValue(metadataValue),
            List<string> textValues => textValues.ToList(),
            _ => value
        };

    private static MetadataValue CloneMetadataValue(MetadataValue value)
        => new()
        {
            Kind = value.Kind,
            Text = value.Text,
            TextValues = value.TextValues.ToList(),
            Date = value.Date,
            Integer = value.Integer,
            Decimal = value.Decimal,
            Rating = value.Rating,
            Boolean = value.Boolean,
            Images = value.Images.ToList()
        };
}
