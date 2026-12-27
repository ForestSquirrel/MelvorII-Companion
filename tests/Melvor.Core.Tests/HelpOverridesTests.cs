// SPDX-License-Identifier: MIT
using Melvor.Host;
using Xunit;

namespace Melvor.Core.Tests;

public sealed class HelpOverridesTests : IDisposable
{
    private readonly string _first = Directory.CreateTempSubdirectory("help-a").FullName;
    private readonly string _second = Directory.CreateTempSubdirectory("help-b").FullName;

    public void Dispose()
    {
        Directory.Delete(_first, true);
        Directory.Delete(_second, true);
    }

    [Fact]
    public void No_file_means_no_override()
    {
        Assert.Null(new HelpOverrides([_first, _second]).Find("en"));
    }

    [Fact]
    public void First_folder_wins_and_comments_are_allowed()
    {
        File.WriteAllText(Path.Combine(_second, "help.en.json"), """{ "a": "second" }""");
        File.WriteAllText(Path.Combine(_first, "help.en.json"), """
            {
              // fixed wording
              "a": "first",
              "b": { "text": "with target", "target": ".x" },
            }
            """);
        var h = new HelpOverrides([_first, _second]).Find("EN")!;
        Assert.Equal(Path.Combine(_first, "help.en.json"), h.Path);
        Assert.Equal("first", h.Entries.GetProperty("a").GetString());
        Assert.Equal(".x", h.Entries.GetProperty("b").GetProperty("target").GetString());
    }

    [Fact]
    public void Falls_back_to_the_second_folder()
    {
        File.WriteAllText(Path.Combine(_second, "help.pt-br.json"), """{ "a": "olá" }""");
        Assert.Equal("olá", new HelpOverrides([_first, _second]).Find("pt-BR")!.Entries.GetProperty("a").GetString());
    }

    [Fact]
    public void Broken_file_is_reported_with_its_path()
    {
        File.WriteAllText(Path.Combine(_first, "help.en.json"), """{ "a": """);
        var e = Assert.Throws<InvalidDataException>(() => new HelpOverrides([_first]).Find("en"));
        Assert.Contains("help.en.json", e.Message);
        File.WriteAllText(Path.Combine(_first, "help.en.json"), """["not", "an", "object"]""");
        Assert.Throws<InvalidDataException>(() => new HelpOverrides([_first]).Find("en"));
    }

    [Theory]
    [InlineData("../settings")]
    [InlineData("en/../../x")]
    [InlineData("")]
    public void Only_language_codes_are_accepted(string lang)
    {
        Assert.Throws<ArgumentException>(() => new HelpOverrides([_first]).Find(lang));
    }
}
