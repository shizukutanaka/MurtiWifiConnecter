using System.Collections.Generic;
using System.Text.Json;

namespace MWC.Core.Services;

internal static class JsonListLoadHelper
{
    internal static List<T?>? DeserializeEntries<T>(string json, out int invalidEntryCount)
    {
        invalidEntryCount = 0;
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind == JsonValueKind.Null) return null;
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("Expected a JSON array.");

        var entries = new List<T?>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.Null)
            {
                entries.Add(default);
                continue;
            }

            try
            {
                entries.Add(JsonSerializer.Deserialize<T>(element.GetRawText()));
            }
            catch (JsonException)
            {
                invalidEntryCount++;
            }
        }
        return entries;
    }
}
