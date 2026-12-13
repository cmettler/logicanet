using Logicanet.Syntax.Internal;

namespace Logicanet.Syntax.Tests;

/// <summary>The CPython 3.12 behaviour the parser emulates; expected values were taken from CPython 3.12.12.</summary>
public sealed class PythonTextTests
{
    [Theory]
    [InlineData("1", true)]
    [InlineData("1.5", true)]
    [InlineData(".5", true)]
    [InlineData("5.", true)]
    [InlineData("1e3", true)]
    [InlineData("1E-3", true)]
    [InlineData("+1", true)]
    [InlineData("-1", true)]
    [InlineData(" 1 ", true)]
    [InlineData("\t1\n", true)]
    [InlineData("inf", true)]
    [InlineData("-Infinity", true)]
    [InlineData("NaN", true)]
    [InlineData("nAn", true)]
    [InlineData("infinit", false)]
    [InlineData("infinityy", false)]
    [InlineData("1_000", true)]
    [InlineData("1__0", false)]
    [InlineData("_1", false)]
    [InlineData("1_", false)]
    [InlineData("1_.5", false)]
    [InlineData("1._5", false)]
    [InlineData("1e1_0", true)]
    [InlineData("1e_10", false)]
    [InlineData("0x10", false)]
    [InlineData("", false)]
    [InlineData(".", false)]
    [InlineData("1e", false)]
    [InlineData("1e+", false)]
    [InlineData("e5", false)]
    [InlineData("1.5.2", false)]
    [InlineData("1 2", false)]
    [InlineData("١٢٣", true)]
    [InlineData("\U0001D7CF\U0001D7D0", true)]
    [InlineData("1 ", true)]
    [InlineData(" 1", true)]
    [InlineData(" 1", true)]
    [InlineData("1\u001c", false)]
    [InlineData("++1", false)]
    [InlineData("+-1", false)]
    [InlineData("1e5e5", false)]
    [InlineData("00", true)]
    [InlineData("0_0", true)]
    [InlineData(".e1", false)]
    [InlineData("1.e1", true)]
    [InlineData("∞", false)]
    [InlineData("1u", false)]
    [InlineData("i n f", false)]
    [InlineData("- 1", false)]
    [InlineData("1e-0", true)]
    public void FloatAcceptsWhatCPythonAccepts(string text, bool accepted) => Assert.Equal(accepted, PythonText.IsFloat(text));

    [Fact]
    public void FloatHandlesLongText() =>
        Assert.True(PythonText.IsFloat(new string('1', 1000) + "." + new string('2', 1000)));

    [Theory]
    [InlineData("'abc'", "abc")]
    [InlineData(@"'a\nb'", "a\nb")]
    [InlineData(@"'\x41\101'", "AA")]
    [InlineData(@"'é'", "é")]
    [InlineData(@"'\U0001F600'", "\U0001F600")]
    [InlineData(@"'\q'", @"\q")]
    [InlineData(@"'it\'s'", "it's")]
    [InlineData(@"'\\'", @"\")]
    [InlineData(@"'\t\a\b\f\v\r'", "\t\a\b\f\v\r")]
    [InlineData("'ab\\\ncd'", "abcd")]
    [InlineData(@"'\0'", "\0")]
    [InlineData(@"'\777'", "ǿ")]
    [InlineData(@"'\1234'", "S4")]
    [InlineData(@"'\""'", "\"")]
    public void SingleQuotedStringsEvaluateLikeLiteralEval(string literal, string expected)
    {
        Assert.Equal(expected, PythonText.EvalSingleQuoted(literal, out string? error));
        Assert.Null(error);
    }

    [Fact]
    public void SingleQuotedStringsMayHoldLoneSurrogates()
    {
        // Not as InlineData: attribute strings are stored as UTF-8, which cannot hold a lone surrogate.
        Assert.Equal("\ud800", PythonText.EvalSingleQuoted(@"'\ud800'", out _));
    }

    [Theory]
    [InlineData(@"'\x4'")]
    [InlineData(@"'\u12'")]
    [InlineData(@"'\U00110000'")]
    [InlineData(@"'a\'")]
    [InlineData("'a\nb'")]
    [InlineData(@"'\N{BULLET}'")]
    public void SingleQuotedStringsFailWhereLiteralEvalFails(string literal)
    {
        Assert.Null(PythonText.EvalSingleQuoted(literal, out string? error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("usa", "Usa")]
    [InlineData("new_canada", "New_canada")]
    [InlineData("myFile", "Myfile")]
    [InlineData("", "")]
    public void CapitalizeLowersTheRest(string text, string expected) => Assert.Equal(expected, PythonText.Capitalize(text));

    [Theory]
    [InlineData('\u001c', true)]
    [InlineData('\u001f', true)]
    [InlineData('\u0085', true)]
    [InlineData(' ', true)]
    [InlineData('　', true)]
    [InlineData('​', false)]
    [InlineData('x', false)]
    public void IsSpaceMatchesStrIsspace(char c, bool expected) => Assert.Equal(expected, PythonText.IsSpace(c));

    [Theory]
    [InlineData("limit", true)]
    [InlineData("order_by", false)]
    [InlineData("else if", false)]
    [InlineData("²", true)]
    [InlineData("\U0001D400", true)]
    [InlineData("", false)]
    public void IsAlnumMatchesStrIsalnum(string text, bool expected) => Assert.Equal(expected, PythonText.IsAlnum(text));
}
