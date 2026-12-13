using System.Reflection;
using Base.Ui;
using Caddy.Pages;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>A change list never prints an internal field name: every field of a route, a domain or a DNS provider has a word in both languages.</summary>
public class ChangeFieldWordsTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Sets = Texts.Load(typeof(Page).Assembly, typeof(CaddyHost).Assembly);

    private static string Key(string property) => "label." + string.Concat(property.Select((ch, i) => char.IsUpper(ch) ? (i == 0 ? "" : "_") + char.ToLowerInvariant(ch) : ch.ToString()));

    [Theory]
    [InlineData(typeof(RouteData))]
    [InlineData(typeof(DomainData))]
    [InlineData(typeof(ProviderData))]
    public void Every_field_has_a_word_in_both_languages(Type type)
    {
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name is not ("Id" or "Extra")))
            foreach (var lang in new[] { "de", "en" })
                Assert.True(Sets[lang].Has(Key(p.Name)), $"{lang}: {Key(p.Name)}");
    }
}
