using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Cnet.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Cnet.Text;

public sealed class TextCatalog
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> _locales = new(StringComparer.OrdinalIgnoreCase);

    public string FallbackLocale { get; set; } = "en";

    public TextCatalog Add(string locale, string key, string template)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locale);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(template);

        var texts = _locales.GetOrAdd(locale, static _ => new ConcurrentDictionary<string, string>(StringComparer.Ordinal));
        texts[key] = template;
        return this;
    }

    public string Get(string? locale, string key, params object?[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var template = Lookup(locale, key) ?? Lookup(FallbackLocale, key) ?? key;
        if (args is not { Length: > 0 })
        {
            return template;
        }

        return Format(template, args);
    }

    private string? Lookup(string? locale, string key)
        => locale is not null
            && _locales.TryGetValue(locale, out var texts)
            && texts.TryGetValue(key, out var template)
            ? template
            : null;

    private static string Format(string template, object?[] args)
    {
        var builder = new StringBuilder(template.Length);

        for (var index = 0; index < template.Length; index++)
        {
            var character = template[index];
            if (character != '{')
            {
                builder.Append(character);
                continue;
            }

            var close = template.IndexOf('}', index + 1);
            if (close < 0)
            {
                builder.Append(character);
                continue;
            }

            var digits = template.AsSpan(index + 1, close - index - 1);
            if (digits.IsEmpty
                || (digits.Length > 1 && digits[0] == '0')
                || !IsDigits(digits)
                || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var argIndex)
                || (uint)argIndex >= (uint)args.Length)
            {
                builder.Append(character);
                continue;
            }

            builder.Append(Convert.ToString(args[argIndex], CultureInfo.InvariantCulture));
            index = close;
        }

        return builder.ToString();
    }

    private static bool IsDigits(ReadOnlySpan<char> span)
    {
        foreach (var character in span)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}

public static class TextCatalogExtensions
{
    public static string T(this UpdateContext context, string key, params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        var catalog = context.Services.GetService<TextCatalog>();
        return catalog is null ? key : catalog.Get(context.LanguageCode, key, args);
    }
}
