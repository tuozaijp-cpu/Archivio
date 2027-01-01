using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Archivio.Models;

namespace Archivio.ViewModels;

/// <summary>タグへ書き込めない文字を、保存直前に取り除く。</summary>
internal static class MetadataTextSanitizer
{
    internal static void Sanitize(MetadataDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.EnsureInitialized();
        SanitizeObject(document, new HashSet<object>(ReferenceEqualityComparer.Instance));
    }

    internal static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? string.Empty;
        }

        StringBuilder? sanitized = null;
        for (var index = 0; index < value.Length; index++)
        {
            if (!char.IsControl(value[index]))
            {
                sanitized?.Append(value[index]);
                continue;
            }

            sanitized ??= new StringBuilder(value.Length);
            if (index > 0)
            {
                sanitized.Append(value, 0, index);
            }
        }

        return sanitized?.ToString() ?? value;
    }

    private static void SanitizeObject(object? value, HashSet<object> visited)
    {
        if (value is null || value is string || value.GetType().IsValueType || !visited.Add(value))
        {
            return;
        }

        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                SanitizeObject(entry.Value, visited);
            }
            return;
        }

        if (value is IList list)
        {
            for (var index = 0; index < list.Count; index++)
            {
                if (list[index] is string text)
                {
                    list[index] = Sanitize(text);
                }
                else
                {
                    SanitizeObject(list[index], visited);
                }
            }
            return;
        }

        if (value is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                SanitizeObject(item, visited);
            }
            return;
        }

        foreach (var property in value.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            var propertyValue = property.GetValue(value);
            if (property.PropertyType == typeof(string) && property.CanWrite)
            {
                property.SetValue(value, Sanitize((string?)propertyValue));
            }
            else
            {
                SanitizeObject(propertyValue, visited);
            }
        }
    }
}
