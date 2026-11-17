using Melvor.Core.Saves;
using Melvor.Host;

namespace Melvor.Core.Tests;

public sealed class SaveSelectionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("melvor-saves-").FullName;
    private string Settings => Path.Combine(_dir, "settings.json");

    private string AddSave(string uuid, string character)
    {
        string path = Path.Combine(_dir, $"save_{uuid}.sav");
        File.WriteAllBytes(path, FormatTests.SyntheticSave(character));
        return path;
    }

    private IReadOnlyList<FileInfo> Files() =>
        new DirectoryInfo(_dir).GetFiles("save_*.sav").OrderBy(f => f.Name).ToList();

    [Fact]
    public void Several_saves_and_nothing_remembered_means_ask_the_user()
    {
        AddSave("aaa", "Alice");
        AddSave("bbb", "Bob");
        var sel = new SaveSelection(Files, Settings);
        Assert.Null(sel.SelectedId);
        Assert.Null(sel.SelectedPath());
    }

    [Fact]
    public void A_single_save_is_selected_and_remembered()
    {
        AddSave("aaa", "Alice");
        var sel = new SaveSelection(Files, Settings);
        Assert.Equal("aaa", sel.SelectedId);
        Assert.Equal("aaa", ToolSettings.Load(Settings).SelectedSaveId);
    }

    [Fact]
    public void Remembered_choice_wins_and_a_deleted_one_is_forgotten()
    {
        AddSave("aaa", "Alice");
        string bob = AddSave("bbb", "Bob");
        Assert.True(new SaveSelection(Files, Settings).Select("bbb"));

        var restarted = new SaveSelection(Files, Settings);
        Assert.Equal("bbb", restarted.SelectedId);
        Assert.Equal(bob, restarted.SelectedPath());

        File.Delete(bob);
        AddSave("ccc", "Carol");
        Assert.Null(new SaveSelection(Files, Settings).SelectedId); // two saves left, remembered one gone
    }

    [Fact]
    public void Selecting_an_unknown_save_is_rejected()
    {
        AddSave("aaa", "Alice");
        AddSave("bbb", "Bob");
        var sel = new SaveSelection(Files, Settings);
        Assert.False(sel.Select("zzz"));
        Assert.Null(sel.SelectedId);
    }

    [Fact]
    public void Catalog_reads_headers_and_lists_broken_saves_with_an_error()
    {
        AddSave("aaa", "Alice");
        File.WriteAllBytes(Path.Combine(_dir, "save_broken.sav"), [1, 2, 3]);
        var list = SaveCatalog.Describe(Files());
        Assert.Equal("Alice", list.Single(s => s.Id == "aaa").Header!.CharacterName);
        var broken = list.Single(s => s.Id == "broken");
        Assert.Null(broken.Header);
        Assert.NotNull(broken.Error);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
