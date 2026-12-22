using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Web;

namespace Base.Tests;

/// <summary>
/// The fingerprint of the arguments of a tool call (TOOL-03): base64url of the SHA-256 of the canonical JSON of RFC 8785. Against the vectors of the RFC itself (the sample of section 3.2.2, the sorting of 3.2.3 and the table of numbers of appendix B), no database.
/// </summary>
public sealed class ToolArgsTests
{
    private static string Canon(string json) { using var d = JsonDocument.Parse(json); return ToolArgs.Canonical(d.RootElement); }

    private static string Number(string hex) => ToolArgs.Number(BitConverter.Int64BitsToDouble(unchecked((long)Convert.ToUInt64(hex, 16))));

    [Fact]
    public void The_numbers_of_the_RFC_8785_table_come_out_as_ECMAScript_writes_them()
    {
        // appendix B of RFC 8785 (the numbers as IEEE 754 bit patterns and what ECMAScript's Number::toString gives)
        (string Bits, string Text)[] table =
        [
            ("0000000000000000", "0"), ("8000000000000000", "0"), ("0000000000000001", "5e-324"), ("8000000000000001", "-5e-324"),
            ("7fefffffffffffff", "1.7976931348623157e+308"), ("ffefffffffffffff", "-1.7976931348623157e+308"),
            ("4340000000000000", "9007199254740992"), ("c340000000000000", "-9007199254740992"), ("4430000000000000", "295147905179352830000"),
            ("44b52d02c7e14af5", "9.999999999999997e+22"), ("44b52d02c7e14af6", "1e+23"), ("44b52d02c7e14af7", "1.0000000000000001e+23"),
            ("444b1ae4d6e2ef4e", "999999999999999700000"), ("444b1ae4d6e2ef4f", "999999999999999900000"), ("444b1ae4d6e2ef50", "1e+21"),
            ("3eb0c6f7a0b5ed8c", "9.999999999999997e-7"), ("3eb0c6f7a0b5ed8d", "0.000001"),
            ("41b3de4355555553", "333333333.3333332"), ("41b3de4355555554", "333333333.33333325"), ("41b3de4355555555", "333333333.3333333"),
            ("41b3de4355555556", "333333333.3333334"), ("41b3de4355555557", "333333333.33333343"),
            ("becbf647612f3696", "-0.0000033333333333333333"), ("43143ff3c1cb0959", "1424953923781206.2"),
        ];
        foreach (var (bits, text) in table) Assert.Equal(text, Number(bits));
        // the places where the layout changes (ECMA-262 Number::toString): plain up to 21 digits, a decimal point down to 6 zeros
        Assert.Equal(["1", "100", "0.1", "1.5", "0.001", "1e-7", "1.5e-7", "123456789012345680000", "1e+21", "-42"], new[] { 1d, 100, 0.1, 1.5, 0.001, 1e-7, 1.5e-7, 123456789012345678901d, 1e21, -42 }.Select(ToolArgs.Number));
        // NaN and the infinities are no JSON; a number that does not fit a double is refused too
        Assert.Throws<FormatException>(() => ToolArgs.Number(double.NaN));
        Assert.Throws<FormatException>(() => ToolArgs.Number(double.PositiveInfinity));
        Assert.Throws<FormatException>(() => Canon("[1e999]"));
    }

    [Fact]
    public void The_sample_of_section_3_2_2_gives_the_canonical_text_of_the_RFC()
    {
        // the input of the RFC has a name order of its own, its numbers in many forms and a string with escapes
        const string input = """
            {
              "numbers": [333333333.33333329, 1E30, 4.50, 2e-3, 0.000000000000000000000000001],
              "string": "\u20ac$\u000F\u000aA'\u0042\u0022\u005c\\\"/",
              "literals": [null, true, false]
            }
            """;
        Assert.Equal("""{"literals":[null,true,false],"numbers":[333333333.3333333,1e+30,4.5,0.002,1e-27],"string":"€$\u000f\nA'B\"\\\\\"/"}""", Canon(input));
    }

    [Fact]
    public void The_names_are_sorted_by_UTF_16_code_units_as_in_section_3_2_3()
    {
        const string input = """
            {
              "\u20ac": "Euro Sign",
              "\r": "Carriage Return",
              "\ufb33": "Hebrew Letter Dalet With Dagesh",
              "1": "One",
              "\ud83d\ude00": "Emoji: Grinning Face",
              "\u0080": "Control",
              "\u00f6": "Latin Small Letter O With Diaeresis"
            }
            """;
        using var doc = JsonDocument.Parse(input);
        var order = ToolArgs.Canonical(doc.RootElement);
        // the order of the RFC: carriage return, "1", the control, o with diaeresis, euro sign, the emoji (a surrogate pair sorts before U+FB33), dalet
        string[] expected = ["\r", "1", "\u0080", "\u00f6", "\u20ac", "\ud83d\ude00", "\ufb33"];
        var found = new List<int>();
        foreach (var name in expected) found.Add(order.IndexOf(name == "\r" ? "\\r" : name, StringComparison.Ordinal));
        Assert.All(found, i => Assert.True(i > 0));
        Assert.Equal(found.Order(), found);
        // a string is written with the shortest escapes: the controls below U+0020 as \b \t \n \f \r or \u00xx in lower case, DEL and everything else as it is
        Assert.Equal("\"\\b\\t\\n\\f\\r\\u0000\\u001f\u007f\u00e9\"", Canon("\"\\b\\t\\n\\f\\r\\u0000\\u001f\\u007f\\u00e9\""));
        Assert.Equal("{\"a\":1,\"b\":[],\"c\":{}}", Canon("""{ "c": { }, "b": [ ], "a": 1 }"""));
    }

    [Fact]
    public void What_the_RFC_forbids_is_refused_and_no_arguments_are_an_empty_object()
    {
        Assert.Throws<FormatException>(() => Canon("""{"a":1,"a":2}"""));                      // a name twice
        Assert.Throws<FormatException>(() => Canon("\"\\ud800\""));                            // a lone surrogate
        Assert.Throws<FormatException>(() => Canon("{\"\\udc00\":1}"));
        Assert.Equal("{}", ToolArgs.Canonical(default));                                       // nothing given
        using var none = JsonDocument.Parse("null");
        Assert.Equal("{}", ToolArgs.Canonical(none.RootElement));
        Assert.Equal(ToolArgs.Fingerprint("{}"), ToolArgs.Fingerprint(none.RootElement));
    }

    [Fact]
    public void The_fingerprint_is_base64url_of_the_SHA_256_of_the_canonical_text_and_does_not_depend_on_order_or_white_space()
    {
        var expected = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("""{"done":true,"id":"x"}"""))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(expected, ToolArgs.Fingerprint("""{ "id": "x",   "done": true }"""));
        Assert.Equal(ToolArgs.Fingerprint("""{"done":true,"id":"x"}"""), ToolArgs.Fingerprint("""{"id":"x","done":true}"""));
        Assert.Equal(43, expected.Length);
        Assert.DoesNotContain('=', expected);
        Assert.DoesNotContain('+', expected);
        Assert.DoesNotContain('/', expected);
        // one different value, one different name, or a number written another way that is another number: another fingerprint; the same number written another way is the same
        Assert.NotEqual(ToolArgs.Fingerprint("""{"id":"x","done":true}"""), ToolArgs.Fingerprint("""{"id":"x","done":false}"""));
        Assert.NotEqual(ToolArgs.Fingerprint("""{"id":"x","done":true}"""), ToolArgs.Fingerprint("""{"id":"y","done":true}"""));
        Assert.Equal(ToolArgs.Fingerprint("""{"n":1.0}"""), ToolArgs.Fingerprint("""{"n":1}"""));
        Assert.Equal(ToolArgs.Fingerprint("""{"n":1E2}"""), ToolArgs.Fingerprint("""{"n":100}"""));
    }

    [Fact]
    public void L3_a_number_a_double_does_not_hold_exactly_is_refused_before_it_can_be_fingerprinted_as_another()
    {
        static string? Refusal(string json) { using var d = JsonDocument.Parse(json); return ToolArgs.Refusal(d.RootElement, ["n", "list", "o"]); }
        // the numbers that read the same as a double, a long and a decimal
        foreach (var fine in new[] { "1.5", "42", "-3", "0", "-0", "0.1", "9007199254740992", "-9007199254740992", "1e3", "2.5e-3", "123456789.123456", "0.30000000000000", "1E2" })
            Assert.Null(Refusal($$"""{"n":{{fine}}}"""));
        // above 2^53 two integers have one fingerprint and bind as different longs; a long decimal binds as another decimal than its double
        foreach (var bad in new[] { "9007199254740993", "-9007199254740993", "9007199254740992000", "123456789012345678901234567890", "0.1000000000000000055511151231257827", "0.30000000000000004", "1.00000000000000001" })
            Assert.Contains("number", Refusal($$"""{"n":{{bad}}}""") ?? "");
        // at any depth, in a list and in a nested object
        Assert.Contains("number", Refusal("""{"list":[1,2,9007199254740993]}""") ?? "");
        Assert.Contains("number", Refusal("""{"o":{"a":{"b":0.1000000000000000055511151231257827}}}""") ?? "");
        Assert.Null(Refusal("""{"list":[1,2,3],"o":{"a":2.5}}"""));
        // a number a double cannot hold at all is refused too (the fingerprint refuses it as well)
        Assert.Contains("number", Refusal("""{"n":1e999}""") ?? "");
        // the pure test of a number
        foreach (var (text, fits) in new[] { ("9007199254740992", true), ("9007199254740993", false), ("0.1", true), ("1e400", false) })
        {
            using var d = JsonDocument.Parse(text);
            Assert.Equal(fits, ToolArgs.NumberFits(d.RootElement));
        }
    }

    [Fact]
    public void The_public_fingerprint_refuses_what_the_RFC_forbids_with_a_FormatException_that_says_why()
    {
        static string Why(string json) { using var d = JsonDocument.Parse(json); return Assert.Throws<FormatException>(() => ToolArgs.Fingerprint(d.RootElement)).Message; }
        Assert.Contains("twice", Why("""{"a":1,"a":2}"""));
        Assert.Contains("not valid Unicode", Why("{\"a\":\"\\ud800\"}"));
        Assert.Contains("finite", Why("""{"n":[1e999]}"""));
        // a good call gives the same fingerprint as the text form, also with the arguments of a nested list
        using var ok = JsonDocument.Parse("""{"b":[1,{"y":2,"x":1}],"a":"é"}""");
        Assert.Equal(ToolArgs.Fingerprint("""{"a":"é","b":[1,{"x":1,"y":2}]}"""), ToolArgs.Fingerprint(ok.RootElement));
    }
}
