using System.Text.RegularExpressions;

namespace Cnet.Tests;

/// <summary>
/// Reads a multipart body into part-name → value. The boundary and the header quoting differ
/// between clients, and neither is part of the Bot API contract, so only the parts are compared.
/// </summary>
internal static class MultipartBody
{
    public static Dictionary<string, string> Parse(string body)
    {
        var parts = new Dictionary<string, string>(StringComparer.Ordinal);
        var boundary = Regex.Match(body, "^--(?<boundary>.+?)\\r?$", RegexOptions.Multiline);
        if (!boundary.Success)
        {
            return parts;
        }

        foreach (var chunk in body.Split("--" + boundary.Groups["boundary"].Value, StringSplitOptions.RemoveEmptyEntries))
        {
            if (chunk.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            var headerEnd = chunk.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd < 0)
            {
                continue;
            }

            var headers = chunk[..headerEnd];
            if (!headers.Contains("Content-Disposition", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = Regex.Match(headers, "name=\"?(?<name>[^\";\\r\\n]+)");
            if (!name.Success)
            {
                continue;
            }

            parts[name.Groups["name"].Value.Trim('"')] = chunk[(headerEnd + 4)..].TrimEnd('\r', '\n');
        }

        return parts;
    }
}
