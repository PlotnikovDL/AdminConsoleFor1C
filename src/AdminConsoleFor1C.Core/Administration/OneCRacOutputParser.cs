using System.Text;

namespace AdminConsoleFor1C.Core.Administration;

public static class OneCRacOutputParser
{
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> ParseObjects(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var objects = new List<IReadOnlyDictionary<string, string>>();
        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? openKey = null;
        StringBuilder? openValue = null;

        foreach (var rawLine in output.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (openKey is not null && openValue is not null)
            {
                var trimmedEnd = rawLine.TrimEnd();
                if (!AdvanceQuoteState(trimmedEnd, startIndex: 0))
                {
                    openValue.Append('\n').Append(trimmedEnd);
                    current[openKey] = openValue.ToString();
                    openKey = null;
                    openValue = null;
                }
                else
                {
                    openValue.Append('\n').Append(rawLine);
                }

                continue;
            }

            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                AddCurrentObject(objects, current);
                current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }

            var rawSeparatorIndex = rawLine.IndexOf(':', StringComparison.Ordinal);
            if (rawSeparatorIndex <= 0)
            {
                continue;
            }

            var key = rawLine[..rawSeparatorIndex].Trim();
            if (key.Length == 0)
            {
                continue;
            }

            var rawValue = rawSeparatorIndex + 1 < rawLine.Length
                ? rawLine[(rawSeparatorIndex + 1)..].TrimStart()
                : string.Empty;
            var trimmedValue = rawValue.TrimEnd();

            if (rawValue.StartsWith('"') && AdvanceQuoteState(trimmedValue, startIndex: 1))
            {
                openKey = key;
                openValue = new StringBuilder(rawValue);
                continue;
            }

            current[key] = trimmedValue;
        }

        if (openKey is not null && openValue is not null)
        {
            current[openKey] = openValue.ToString().TrimEnd();
        }

        AddCurrentObject(objects, current);
        return objects;
    }

    private static bool AdvanceQuoteState(ReadOnlySpan<char> line, int startIndex)
    {
        var inQuotes = true;
        for (var index = startIndex; index < line.Length; index++)
        {
            var current = line[index];
            if (current == '\\' && index + 1 < line.Length && line[index + 1] is '"' or '\\')
            {
                index++;
                continue;
            }

            if (current == '"')
            {
                if (inQuotes && index + 1 < line.Length && line[index + 1] == '"')
                {
                    index++;
                    continue;
                }

                inQuotes = !inQuotes;
            }
        }

        return inQuotes;
    }

    private static void AddCurrentObject(
        List<IReadOnlyDictionary<string, string>> objects,
        Dictionary<string, string> current)
    {
        if (current.Count > 0)
        {
            objects.Add(new Dictionary<string, string>(current, StringComparer.OrdinalIgnoreCase));
        }
    }
}
