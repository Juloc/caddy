using Base.Core;

namespace Base.Tests;

/// <summary>
/// The fold of text forms that look alike (decision 583), pure, no database. The test project runs with InvariantGlobalization like the apps' containers, where <c>string.Normalize</c> cannot do this: the checks name the code points, never the normalisation of the editor.
/// </summary>
public class TextFoldTests
{
    [Fact]
    public void Full_width_ASCII_becomes_ASCII_and_the_ideographic_space_a_space()
    {
        Assert.Equal("ABC xyz 0189!~", TextFold.Fold("\uFF21\uFF22\uFF23\u3000\uFF58\uFF59\uFF5A \uFF10\uFF11\uFF18\uFF19\uFF01\uFF5E"));
        // every code point of the block, from the first to the last
        for (var c = '\uFF01'; c <= '\uFF5E'; c++) Assert.Equal(((char)(c - 0xFF01 + 0x21)).ToString(), TextFold.Fold(c.ToString()));
        // the edges stay: the code point before and after the block, and the half-width forms
        Assert.Equal("\uFF00\uFF5F\uFF71", TextFold.Fold("\uFF00\uFF5F\uFF71"));
    }

    [Fact]
    public void The_common_ligatures_become_their_letters_and_the_sharp_s_stays()
    {
        Assert.Equal("ff fi fl ffi ffl st st", TextFold.Fold("\uFB00 \uFB01 \uFB02 \uFB03 \uFB04 \uFB05 \uFB06"));
        Assert.Equal("find the flow of office, baffle", TextFold.Fold("\uFB01nd the \uFB02ow of o\uFB03ce, ba\uFB04e"));
        Assert.Equal("Stra\u00DFe", TextFold.Fold("Stra\u00DFe"));
        Assert.Equal("\uFB07\uFB1D", TextFold.Fold("\uFB07\uFB1D"));          // not a ligature of Latin text: untouched
    }

    [Fact]
    public void A_letter_and_a_combining_mark_become_the_precomposed_letter_for_each_mark()
    {
        (string Input, string Folded)[] cases =
        [
            ("a\u0300", "\u00E0"), ("E\u0300", "\u00C8"),                       // grave
            ("e\u0301", "\u00E9"), ("A\u0301", "\u00C1"), ("c\u0301", "\u0107"), // acute
            ("o\u0302", "\u00F4"), ("U\u0302", "\u00DB"), ("s\u0302", "\u015D"), // circumflex
            ("n\u0303", "\u00F1"), ("O\u0303", "\u00D5"),                       // tilde
            ("u\u0308", "\u00FC"), ("O\u0308", "\u00D6"), ("y\u0308", "\u00FF"), // diaeresis
            ("a\u030A", "\u00E5"), ("A\u030A", "\u00C5"),                       // ring
            ("c\u0327", "\u00E7"), ("S\u0327", "\u015E"),                       // cedilla
            ("s\u030C", "\u0161"), ("C\u030C", "\u010C"), ("z\u030C", "\u017E"), // caron
        ];
        foreach (var (input, folded) in cases) Assert.Equal(folded, TextFold.Fold(input));
        // the word of the Kata: an answer typed with a mark equals the one typed in one piece
        Assert.Equal("t\u00FCr", TextFold.Fold("tu\u0308r"));
        Assert.Equal(TextFold.Fold("t\u00FCr"), TextFold.Fold("tu\u0308r"));
        Assert.Equal("Cr\u00E8me br\u00FBl\u00E9e, \u00C5ngstr\u00F6m, Fran\u00E7ois, \u0160koda", TextFold.Fold("Cre\u0300me bru\u0302le\u0301e, A\u030Angstro\u0308m, Franc\u0327ois, S\u030Ckoda"));
    }

    [Fact]
    public void Every_entry_of_the_table_is_one_letter_that_differs_from_its_base_letter()
    {
        foreach (var mark in new[] { '\u0300', '\u0301', '\u0302', '\u0303', '\u0308', '\u030A', '\u030C', '\u0327' })
        {
            var composed = 0;
            for (var l = 'A'; l <= 'z'; l++)
            {
                if (!char.IsAsciiLetter(l)) continue;
                var folded = TextFold.Fold(l.ToString() + mark);
                if (folded.Length == 2) { Assert.Equal(l.ToString() + mark, folded); continue; }       // no precomposed letter: stays as it was
                Assert.Single(folded);
                Assert.True(char.IsLetter(folded[0]));
                Assert.NotEqual(l, folded[0]);
                Assert.Equal(char.IsUpper(l), char.IsUpper(folded[0]));                                // the case is kept
                composed++;
            }
            Assert.True(composed >= 6, $"mark U+{(int)mark:X4} composed with only {composed} letters");
        }
    }

    [Fact]
    public void Case_is_kept_and_what_has_no_precomposed_form_stays_as_it_is()
    {
        Assert.Equal("\u00DCBER \u00FCber", TextFold.Fold("U\u0308BER u\u0308ber"));
        Assert.Equal("x\u0301", TextFold.Fold("x\u0301"));                      // no letter x with an acute
        Assert.Equal("1\u0301", TextFold.Fold("1\u0301"));                      // a mark after a digit
        Assert.Equal("\u0301e", TextFold.Fold("\u0301e"));                      // a mark first: nothing before it
        Assert.Equal("\u00E9\u0301", TextFold.Fold("e\u0301\u0301"));           // the second mark has no pair with the composed letter
        Assert.Equal("\u00FC\u0301", TextFold.Fold("\u00FC\u0301"));            // a precomposed letter takes no further mark
        Assert.Equal("\u00E9 \u00FC", TextFold.Fold("\u00E9 \u00FC"));
        Assert.Equal("\u0431\u0301", TextFold.Fold("\u0431\u0301"));            // Cyrillic is not folded
        Assert.Equal("a\u0304", TextFold.Fold("a\u0304"));                      // a macron is not in the table
        Assert.Equal("", TextFold.Fold(""));
        Assert.Throws<ArgumentNullException>(() => TextFold.Fold(null!));
    }

    [Fact]
    public void The_classes_work_together_and_the_same_instance_comes_back_when_there_is_nothing_to_fold()
    {
        // a full-width letter and a ligature may carry a mark
        Assert.Equal("\u00C4", TextFold.Fold("\uFF21\u0308"));
        Assert.Equal("\u00EFn", TextFold.Fold("i\u0308n"));
        Assert.Equal("f\u00EFx", TextFold.Fold("fi\u0308x"));
        var plain = new string('a', 100) + "\u00FC\u00DF";
        Assert.Same(plain, TextFold.Fold(plain));
        Assert.Equal("\u00FC", TextFold.Fold("\u00FC"));
        // after the first change the rest of a long text is folded too
        Assert.Equal("ab\u00E9" + new string('x', 50) + "fi", TextFold.Fold("ab" + "e\u0301" + new string('x', 50) + "\uFB01"));
        Assert.Equal("\U0001F600 \u00E9", TextFold.Fold("\U0001F600 e\u0301"));      // a surrogate pair passes through
    }

    [Fact]
    public void A_long_text_is_folded_in_one_pass()
    {
        var text = string.Concat(Enumerable.Repeat("tu\u0308r \uFF21\uFB01 ", 200_000));
        var folded = TextFold.Fold(text);
        Assert.Equal(string.Concat(Enumerable.Repeat("t\u00FCr Afi ", 200_000)), folded);
    }
}
