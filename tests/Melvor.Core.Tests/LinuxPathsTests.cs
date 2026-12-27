// SPDX-License-Identifier: MIT
using System.Text;
using Melvor.Core.Extraction;

namespace Melvor.Core.Tests;

/// <summary>Linux layouts seen on Ubuntu/Bazzite with native and Flatpak Steam (LINUX.md), on synthetic folders.</summary>
public sealed class LinuxPathsTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("melvor-linux-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private string Dir(params string[] parts)
    {
        string d = Path.Combine([_home, .. parts]);
        Directory.CreateDirectory(d);
        return d;
    }

    private static readonly string[] FlatpakData = [".var", "app", GameLocator.FlatpakSteamId, ".local", "share"];

    [Fact]
    public void Steam_roots_cover_native_debian_flatpak_and_snap()
    {
        var roots = GameLocator.LinuxSteamRoots("/home/u", "/xdg").ToList();
        Assert.Equal("/xdg/Steam", roots[0]);
        Assert.Contains("/home/u/.local/share/Steam", roots);
        Assert.Contains("/home/u/.steam/debian-installation", roots);
        Assert.Contains($"/home/u/.var/app/{GameLocator.FlatpakSteamId}/.local/share/Steam", roots);
        Assert.Contains("/home/u/snap/steam/common/.local/share/Steam", roots);
        // A relative XDG_DATA_HOME is invalid per the spec and ignored.
        Assert.Equal("/home/u/.local/share/Steam", GameLocator.LinuxSteamRoots("/home/u", "rel").First());
    }

    [Fact]
    public void Linux_binary_marks_a_game_folder()
    {
        string game = Dir(".steam", "debian-installation", "steamapps", "common", GameLocator.InstallFolderName);
        File.WriteAllBytes(Path.Combine(game, GameExtractor.LinuxBinaryName), []);

        Assert.True(GameLocator.IsGameDir(game));
        Assert.Equal(game, GameLocator.NormalizeGameDir(Path.Combine(game, GameExtractor.LinuxBinaryName)));
        Assert.Equal(game, GameLocator.FindGameDir(GameLocator.LinuxSteamRoots(_home)));
    }

    [Fact]
    public void Flatpak_saves_win_when_they_are_the_newest()
    {
        var candidates = GameLocator.LinuxUserDataSteamDirs(_home).ToList();
        string native = candidates[0], flatpak = Path.Combine([_home, .. FlatpakData, "Games By Malcs", "Melvor Idle 2", "steam"]);
        Assert.Contains(flatpak, candidates);

        // Nothing there yet: the native folder, so the setup screen shows the usual place.
        Assert.Equal(native, GameLocator.PickUserDataSteamDir(candidates));

        string oldSave = Path.Combine(Dir(Path.GetRelativePath(_home, native), "7656", "saves"), "save_a.sav");
        string newSave = Path.Combine(Dir(Path.GetRelativePath(_home, flatpak), "7656", "saves"), "save_b.sav");
        File.WriteAllBytes(oldSave, []);
        File.WriteAllBytes(newSave, []);
        File.SetLastWriteTimeUtc(oldSave, DateTime.UtcNow.AddHours(-1));

        Assert.Equal(flatpak, GameLocator.PickUserDataSteamDir(candidates));
    }

    [Fact]
    public void Pack_appended_to_an_elf_is_read_from_its_trailer()
    {
        // ELF stub + pack (format 4, relative file base) + Godot's trailer: int64 pack size, "GDPC".
        byte[] content = "hi"u8.ToArray();
        byte[] path = Encoding.UTF8.GetBytes("res://a.txt\0");
        using var pck = new MemoryStream();
        using (var w = new BinaryWriter(pck, Encoding.UTF8, leaveOpen: true))
        {
            const long dirOffset = 40;
            long filesBase = dirOffset + 4 + 4 + path.Length + 8 + 8 + 16 + 4;
            w.Write("GDPC"u8); w.Write(4); w.Write(4); w.Write(5); w.Write(0); w.Write(2u); w.Write(filesBase); w.Write(dirOffset);
            w.Write(1); w.Write(path.Length); w.Write(path); w.Write(0L); w.Write((long)content.Length); w.Write(new byte[16]); w.Write(0u);
            w.Write(content);
        }
        string binary = Path.Combine(_home, GameExtractor.LinuxBinaryName);
        using (var f = File.Create(binary))
        using (var w = new BinaryWriter(f))
        {
            w.Write("\u007fELF"u8); w.Write(new byte[5000]);
            w.Write(pck.ToArray()); w.Write(pck.Length); w.Write("GDPC"u8);
        }

        using var pack = GodotPack.OpenEmbedded(binary);
        Assert.Equal("4.5.0", pack.GodotVersion);
        Assert.Equal(content, pack.Read("a.txt"));
    }
}
