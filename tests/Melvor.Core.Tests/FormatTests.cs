// SPDX-License-Identifier: MIT
using System.IO.Compression;
using System.Text;
using Melvor.Core.Extraction;
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class FormatTests
{
    [Fact]
    public void ProjectSettings_reads_string_variants()
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("ECFG"));
        w.Write(3);
        void Str(string key, string value)
        {
            var k = Encoding.UTF8.GetBytes(key);
            var v = Encoding.UTF8.GetBytes(value);
            int pad = (4 - v.Length % 4) % 4;
            w.Write(k.Length); w.Write(k);
            w.Write(8 + v.Length + pad); w.Write(4); w.Write(v.Length); w.Write(v); w.Write(new byte[pad]);
        }
        Str("application/config/version", "0.11.6");
        Str("application/config/subversion", "alpha.1");
        w.Write(4); w.Write(Encoding.UTF8.GetBytes("int!")); w.Write(8); w.Write(2); w.Write(42); // int variant
        var ps = ProjectSettings.Parse(ms.ToArray());
        Assert.Equal("0.11.6-alpha.1", ps.GameVersion);
    }

    [Fact]
    public void Ctex_extracts_embedded_webp_and_rejects_gpu_formats()
    {
        byte[] payload = [1, 2, 3, 4, 5];
        byte[] Ctex(int dataFormat)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("GST2"));
            w.Write(new byte[32]);
            w.Write(dataFormat); w.Write((ushort)1); w.Write((ushort)1); w.Write(0); w.Write(5);
            w.Write(payload.Length); w.Write(payload);
            return ms.ToArray();
        }
        var img = CtexImage.Extract(Ctex(2));
        Assert.NotNull(img);
        Assert.Equal(".webp", img.Value.Extension);
        Assert.Equal(payload, img.Value.Data.ToArray());
        Assert.Null(CtexImage.Extract(Ctex(3))); // basis universal / VRAM: unsupported
    }

    /// <summary>
    /// Builds a minimal save with a Bank and optional item stats, compressed like the game does. From version 32
    /// (Alpha0_11_7) bank tabs end with an optional icon item, so a second tab is added to check that
    /// both the "has icon" and "no icon" cases keep the reader aligned.
    /// </summary>
    internal static byte[] SyntheticSave(string name = "Tester", int version = 31,
        IReadOnlyDictionary<string, double>? opened = null, IReadOnlyDictionary<string, double>? combatLoot = null,
        IReadOnlyDictionary<string, long>? wallet = null,
        IReadOnlyDictionary<string, (string? Selected, int State, string? Activated)>? prayers = null,
        IReadOnlyDictionary<string, int>? bankItems = null,
        IReadOnlyDictionary<string, string[]>? triggered = null, Guid? character = null, DateTime? timestamp = null,
        IReadOnlyDictionary<string, (string Component, byte[] Bytes)>? extra = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, byte[]>>? components = null,
        IReadOnlySet<string>? locked = null, IReadOnlyDictionary<string, double>? found = null,
        IReadOnlyDictionary<string, double>? sold = null, string activeSkill = "Mining", string activeAction = "Stone")
    {
        static byte[] Region(Action<BinaryWriter> body)
        {
            var ms = new MemoryStream();
            body(new BinaryWriter(ms, Encoding.UTF8));
            return ms.ToArray();
        }
        byte[] inventory = Region(w =>
        {
            w.Write(0); w.Write(version >= 32 ? 2 : 1);   // DefaultNewItemTab, tab count
            w.Write(100); w.Write(1); w.Write(int.MaxValue); w.Write(true); w.Write(false);
            w.Write(4 + (bankItems?.Count ?? 0));         // stacks
            w.Write(5); w.Write(false); w.Write(false); w.Write("T:Ore");
            w.Write(7); w.Write(false); w.Write(true); w.Write("T:Ore");  // locked
            w.Write(9); w.Write(true); w.Write(false); w.Write("T:Bar");  // placeholder flag, real quantity
            w.Write(0); w.Write(true); w.Write(false); w.Write("T:Gem");  // emptied placeholder slot
            if (bankItems is not null)
                foreach (var (id, quantity) in bankItems)
                {
                    w.Write(quantity); w.Write(false); w.Write(locked?.Contains(id) == true); w.Write(id);
                }
            w.Write("Main"); w.Write(0);                  // label, tags
            if (version < 32) return;
            w.Write(true); w.Write("T:Bar");              // tab icon item
            w.Write(100); w.Write(1); w.Write(int.MaxValue); w.Write(true); w.Write(false);
            w.Write(1); w.Write(3); w.Write(false); w.Write(false); w.Write("T:Ore");
            w.Write("Second"); w.Write(1); w.Write(true); w.Write(false); w.Write("T:Tag");
            w.Write(false);                               // no tab icon
            w.Write(locked?.Count ?? 0);
            if (locked is not null) foreach (string id in locked) w.Write(id);
        });
        static void WriteItems(BinaryWriter writer, byte[] stats)
        {
            writer.Write("Statistics"); writer.Write(stats.Length); writer.Write(stats);
        }
        byte[] bankEntity = Region(w =>
        {
            bool stats = opened is not null || found is not null || sold is not null;
            w.Write(1 + (stats ? 1 : 0) + (wallet is null ? 0 : 1));
            w.Write("Inventory"); w.Write(inventory.Length); w.Write(inventory);
            if (wallet is not null)
            {
                byte[] currencies = Region(c =>
                {
                    c.Write(wallet.Count);
                    foreach (var (id, value) in wallet) { c.Write(value); c.Write(id); }
                });
                w.Write("Wallet"); w.Write(currencies.Length); w.Write(currencies);
            }
            if (stats)
            {
                var bankStats = new Dictionary<string, IReadOnlyDictionary<string, double>>();
                if (opened is not null) bankStats["MelvorBase:BankItemOpened"] = opened;
                if (found is not null) bankStats["MelvorBase:BankItemFound"] = found;
                if (sold is not null) bankStats["MelvorBase:BankItemSold"] = sold;
                WriteItems(w, KeyedStatistics(bankStats));
            }
        });
        byte[] raw = Region(w =>
        {
            w.Write(version);
            w.Write((character ?? Guid.NewGuid()).ToByteArray()); w.Write(name); w.Write("Standard");
            w.Write((timestamp ?? new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc)).ToBinary());
            w.Write(activeSkill); w.Write(""); w.Write(activeAction); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L); w.Write(false);
            bool hasCombat = combatLoot is not null || prayers is not null;
            w.Write((hasCombat ? 2 : 1) + (triggered?.Count ?? 0) + (extra?.Count ?? 0) + (components?.Count ?? 0));
            w.Write("MelvorBase:Bank"); w.Write(bankEntity.Length); w.Write(bankEntity);
            if (extra is not null)
                foreach (var (id, (component, bytes)) in extra)
                {
                    var entity = Region(e => { e.Write(1); e.Write(component); e.Write(bytes.Length); e.Write(bytes); });
                    w.Write(id); w.Write(entity.Length); w.Write(entity);
                }
            if (components is not null)
                foreach (var (id, parts) in components)
                {
                    var entity = Region(e =>
                    {
                        e.Write(parts.Count);
                        foreach (var (component, bytes) in parts)
                        {
                            e.Write(component); e.Write(bytes.Length); e.Write(bytes);
                        }
                    });
                    w.Write(id); w.Write(entity.Length); w.Write(entity);
                }
            if (triggered is not null)
                foreach (var (skill, tasks) in triggered)
                {
                    var component = Region(g =>
                    {
                        g.Write(false); g.Write(tasks.Length);
                        foreach (var task in tasks)
                        {
                            g.Write(task); g.Write(2); g.Write(false); g.Write(true); // no goal, trigger met
                        }
                    });
                    var entity = Region(s =>
                    {
                        s.Write(1); s.Write("MasteryGuild"); s.Write(component.Length); s.Write(component);
                    });
                    w.Write(skill); w.Write(entity.Length); w.Write(entity);
                }
            if (hasCombat)
            {
                byte[] combat = Region(c =>
                {
                    c.Write(prayers is not null && combatLoot is not null ? 2 : 1);
                    if (combatLoot is not null) WriteItems(c, KeyedStatistics("MelvorBase:CombatItemGained", combatLoot));
                    if (prayers is null) return;
                    byte[] choices = Region(p =>
                    {
                        p.Write(prayers.Count);
                        foreach (var (slot, (selected, state, activated)) in prayers)
                        {
                            byte[] data = Region(s =>
                            {
                                s.Write(selected is not null);
                                if (selected is not null) s.Write(selected);
                                s.Write(activated is not null);
                                if (activated is not null) { s.Write(state); s.Write(activated); }
                            });
                            p.Write(slot); p.Write(data.Length); p.Write(data);
                        }
                    });
                    c.Write("Prayer"); c.Write(choices.Length); c.Write(choices);
                });
                w.Write("MelvorBase:Combat"); w.Write(combat.Length); w.Write(combat);
            }
            w.Write(new byte[16]); // trailing global state, ignored
        });
        var outMs = new MemoryStream();
        var brotli = new BrotliStream(outMs, CompressionLevel.Optimal);
        brotli.Write(raw);
        brotli.Flush(); // like the game: flushed, never disposed, so no end marker
        return outMs.ToArray();
    }

    internal static byte[] KeyedStatistics(string stat, IReadOnlyDictionary<string, double> counts, bool constellation = false) =>
        KeyedStatistics(new Dictionary<string, IReadOnlyDictionary<string, double>> { [stat] = counts }, constellation);

    internal static byte[] CombatStatistics(IReadOnlyDictionary<string, double> loot,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> enemies) => Region(w =>
    {
        w.Write(KeyedStatistics("MelvorBase:CombatItemGained", loot)); // Simple, item and currency groups.
        w.Write(KeyedStatistics(enemies).AsSpan(sizeof(int))); // Enemy and empty dungeon groups.
        w.Write(0); w.Write(0); w.Write(0); // Style, effect and prayer.
    });

    private static byte[] KeyedStatistics(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> group, bool constellation = false)
    {
        // StatisticsComponent.WriteTo writes a region per keyed statistic.
        using var stats = new MemoryStream();
        using var w = new BinaryWriter(stats);
        w.Write(0); // simple statistics
        if (constellation) { w.Write(0); w.Write(0); } // base item and currency groups
        w.Write(group.Count);
        foreach (var (stat, counts) in group)
        {
            using var items = new MemoryStream();
            using var i = new BinaryWriter(items);
            i.Write(counts.Count);
            foreach (var (item, count) in counts) { i.Write(count); i.Write(item); }
            w.Write(stat); w.Write((int)items.Length); w.Write(items.ToArray());
        }
        w.Write(0); // currency or Astrology event group
        return stats.ToArray();
    }

    [Fact]
    public void Bank_locks_respect_mixed_stacks_remembered_items_and_empty_placeholders()
    {
        var old = SaveFile.Parse(SaveFile.Decompress(SyntheticSave()));
        Assert.Equal(12, old.ReadBank(out var original)["T:Ore"]);
        Assert.Equal(7, original["T:Ore"]);
        var ids = new HashSet<string> { "T:Gem", "T:Missing", "T:Bar", "T:Wood" };
        var save = SaveFile.Parse(SaveFile.Decompress(SyntheticSave(version: 34, locked: ids,
            bankItems: new Dictionary<string, int> { ["T:Wood"] = 20 })));
        var bank = save.ReadBank(out var locked);
        Assert.Equal(save.ReadBank(), bank);
        Assert.Equal(15, bank["T:Ore"]);
        Assert.Equal(7, locked["T:Ore"]);
        Assert.Equal(9, locked["T:Bar"]); // persisted item lock, even with no stack flag
        Assert.Equal(20, locked["T:Wood"]); // stack and persisted locks cover the same units
        Assert.Equal(3, locked.Count);
        Assert.DoesNotContain("T:Gem", locked.Keys);
        Assert.DoesNotContain("T:Missing", locked.Keys);
    }

    [Fact]
    public void Save_without_brotli_end_marker_decodes_and_parses()
    {
        var save = SaveFile.Parse(SaveFile.Decompress(SyntheticSave()));
        Assert.Equal(31, save.Version);
        Assert.Equal("Tester", save.Header.CharacterName);
        Assert.Equal(42, save.Header.TotalLevel);
        Assert.False(save.Header.IsDemo);
        var bank = save.ReadBank();
        Assert.Equal(12, bank["T:Ore"]);
        Assert.Equal(9, bank["T:Bar"]);   // placeholder stacks still hold items
        Assert.Equal(0, bank["T:Gem"]);
    }

    [Fact]
    public void Wallet_preserves_64_bit_amounts_and_currency_ids_separately_from_items()
    {
        var amounts = new Dictionary<string, long> { ["MelvorBase:PrayerPoints"] = 172372, ["T:FutureCurrency"] = 9876543210 };
        var save = SaveFile.Parse(SaveFile.Decompress(SyntheticSave(wallet: amounts)));
        Assert.Equal(amounts, save.ReadWallet());
        Assert.DoesNotContain("MelvorBase:PrayerPoints", save.ReadBank());
        Assert.Empty(SaveFile.Parse(SaveFile.Decompress(SyntheticSave())).ReadWallet());
    }

    [Fact]
    public void Version_32_bank_tabs_with_optional_icon_item_parse()
    {
        var save = SaveFile.Parse(SaveFile.Decompress(SyntheticSave(version: 32)));
        Assert.Equal(32, save.Version);
        var bank = save.ReadBank();
        Assert.Equal(15, bank["T:Ore"]);  // 12 in the first tab + 3 in the second
        Assert.Equal(9, bank["T:Bar"]);   // the icon item is not counted as bank contents
    }

    /// <summary>
    /// A version-31 save with an Agility Action component, so ReadAgilityCurrentPath can be tested
    /// without a real save caught mid-run. <paramref name="course"/>/<paramref name="path"/> are the
    /// current course/path ids; when course is null the save is idle (no current course).
    /// </summary>
    private static byte[] SyntheticAgilitySave(string? course, string? path,
        IReadOnlyList<(string Course, string Path, string Obstacle, bool Shortcut)>? obstacles = null)
    {
        byte[] action = Region(w =>
        {
            w.Write(true);                       // ActionComponent.IsStarted
            w.Write(false);                      // has selected location
            w.Write(course is not null);         // has current course
            if (course is not null)
            {
                w.Write(course);
                w.Write(path is not null);       // has current path
                if (path is not null) w.Write(path);
            }
            // Per-course state: course → region { paths × { path → region { IsActive, hasCurrent, obstacles × { id → region { shortcut } }, tick } }, hasSelected }.
            var byCourse = (obstacles ?? []).GroupBy(x => x.Course).ToList();
            w.Write(byCourse.Count);
            foreach (var c in byCourse)
            {
                w.Write(c.Key);
                byte[] courseRegion = Region(cw =>
                {
                    var byPath = c.GroupBy(x => x.Path).ToList();
                    cw.Write(byPath.Count);
                    foreach (var p in byPath)
                    {
                        cw.Write(p.Key);
                        byte[] pathRegion = Region(pw =>
                        {
                            pw.Write(false);             // IsActive
                            pw.Write(true); pw.Write(p.First().Obstacle); // current obstacle
                            pw.Write(p.Count());
                            foreach (var o in p) { pw.Write(o.Obstacle); pw.Write(1); pw.Write(o.Shortcut); }
                            pw.Write(0UL);               // CurrentTick
                        });
                        cw.Write(pathRegion.Length); cw.Write(pathRegion);
                    }
                    cw.Write(false);                     // has selected path
                });
                w.Write(courseRegion.Length); w.Write(courseRegion);
            }
            w.Write(new byte[24]);               // action timer (not read here)
        });
        return SyntheticActionSave("Agility", course is null ? "" : "Climb 3", action, 31);
    }

    internal static byte[] Region(Action<BinaryWriter> body)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8);
        body(writer);
        return ms.ToArray();
    }

    private static byte[] SyntheticActionSave(string skill, string name, byte[] action, int version)
    {
        byte[] entity = Region(w =>
        {
            w.Write(1); w.Write("Action"); w.Write(action.Length); w.Write(action);
        });
        byte[] raw = Region(w =>
        {
            w.Write(version);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard");
            w.Write(new DateTime(2026, 11, 17, 0, 0, 0, DateTimeKind.Utc).ToBinary());
            w.Write(skill); w.Write(""); w.Write(name); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L);
            if (version >= SaveFile.VersionAlpha0_11_0) w.Write(false);
            w.Write(1); w.Write("MelvorBase:" + skill); w.Write(entity.Length); w.Write(entity);
            w.Write(new byte[16]); // trailing global state, ignored
        });
        var outMs = new MemoryStream();
        var brotli = new BrotliStream(outMs, CompressionLevel.Optimal);
        brotli.Write(raw);
        brotli.Flush(); // like the game: flushed, never disposed, so no end marker
        return outMs.ToArray();
    }

    internal static byte[] AstrologyAction(string id, ConstellationNodes nodes)
    {
        byte[] constellation = Region(w =>
        {
            w.Write(nodes.Knowledge);
            foreach (var group in new[] { nodes.Minor, nodes.Major })
            {
                w.Write(group.Count);
                foreach (var node in group) w.Write(id + node);
            }
        });
        return Region(w =>
        {
            w.Write(false);
            w.Write(false); w.Write(0); w.Write(0); w.Write(0);
            w.Write(true); w.Write(true);
            w.Write(1); w.Write(id); w.Write(constellation.Length); w.Write(constellation);
            w.Write(false); w.Write(false); w.Write(false); w.Write(true);
        });
    }

    internal static byte[] SyntheticAstrology(Guid character, DateTime timestamp, ConstellationNodes nodes) =>
        SyntheticSave(version: 34, character: character, timestamp: timestamp,
            extra: new Dictionary<string, (string, byte[])>
            {
                ["MelvorBase:Astrology"] = ("Action", AstrologyAction("MelvorBase:Deedree", nodes)),
                ["MelvorBase:Woodcutting"] = ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(8))),
            });

    internal static byte[] SyntheticHunt(bool started, bool trapless, bool bait, bool autoSwap, int version = 34)
    {
        byte[] animal = Region(w =>
        {
            w.Write(8); w.Write(2); w.Write(5);
            w.Write(!trapless);
            if (!trapless) w.Write("MelvorBase:BasicSnare");
            w.Write(true); w.Write(true); w.Write("T:Species");
            w.Write(1); w.Write(bait); w.Write(5);
            if (version >= 15) w.Write(false);
            if (version >= 16) { w.Write(2); w.Write(trapless); }
        });
        byte[] action = Region(w =>
        {
            w.Write(started);
            w.Write(false); w.Write(1); w.Write(6); w.Write(3);
            w.Write(2);
            w.Write("T:Other"); w.Write(1); w.Write(false);
            w.Write("MelvorBase:WildChicken"); w.Write(animal.Length); w.Write(animal);
            w.Write(true);
            w.Write(true); w.Write("T:Other");
            w.Write(true); w.Write("MelvorBase:WildChicken");
            w.Write(true); w.Write("T:Location");
            if (version >= 16) w.Write(autoSwap);
        });
        return SyntheticActionSave("Hunting", "Wild Chicken", action, version);
    }

    [Theory]
    [InlineData(true, false, false, 34)]
    [InlineData(false, true, true, 34)]
    [InlineData(false, true, true, 16)]
    [InlineData(false, true, true, 15)]
    [InlineData(false, false, true, 14)]
    public void The_hunt_reads_the_active_animal_not_the_selected_one(bool trapless, bool bait, bool autoSwap, int version)
    {
        HuntingActivity? Read(bool started) =>
            SaveFile.Parse(SaveFile.Decompress(SyntheticHunt(started, trapless, bait, autoSwap, version))).ReadHuntingActivity();
        Assert.Null(Read(false));
        Assert.Equal(new HuntingActivity("MelvorBase:WildChicken", trapless ? null : "MelvorBase:BasicSnare", bait, trapless, autoSwap), Read(true));
    }

    [Fact]
    public void ReadAgilityCurrentPath_reads_the_current_course_and_path()
    {
        var save = SaveFile.Parse(SaveFile.Decompress(SyntheticAgilitySave("MelvorBase:Climb3", "MelvorBase:Climb3AdvancedPath")));
        Assert.Equal(("MelvorBase:Climb3", "MelvorBase:Climb3AdvancedPath"), save.ReadAgilityCurrentPath());

        var idle = SaveFile.Parse(SaveFile.Decompress(SyntheticAgilitySave(null, null)));
        Assert.Equal(((string?)null, (string?)null), idle.ReadAgilityCurrentPath());
    }

    [Fact]
    public void ReadAgilityShortcuts_reads_shortcut_obstacles_per_path()
    {
        var save = SaveFile.Parse(SaveFile.Decompress(SyntheticAgilitySave(null, null,
        [
            ("MelvorBase:Climb3", "MelvorBase:Climb3SimplePath", "MelvorBase:Climb3SimpleObstacle1", false),
            ("MelvorBase:Climb3", "MelvorBase:Climb3SimplePath", "MelvorBase:Climb3SimpleObstacle2", true),
            ("MelvorBase:Climb3", "MelvorBase:Climb3AdvancedPath", "MelvorBase:Climb3AdvancedObstacle1", true),
            ("MelvorBase:Jump1", "MelvorBase:Jump1SimplePath", "MelvorBase:Jump1SimpleObstacle1", false),
        ])));
        Assert.Equal(
            new HashSet<(string, string)>
            {
                ("MelvorBase:Climb3SimplePath", "MelvorBase:Climb3SimpleObstacle2"),
                ("MelvorBase:Climb3AdvancedPath", "MelvorBase:Climb3AdvancedObstacle1"),
            },
            save.ReadAgilityShortcuts());
        // A save while running a course has the current course/path before the per-course state.
        var running = SaveFile.Parse(SaveFile.Decompress(SyntheticAgilitySave("MelvorBase:Jump1", "MelvorBase:Jump1SimplePath",
            [("MelvorBase:Jump1", "MelvorBase:Jump1SimplePath", "MelvorBase:Jump1SimpleObstacle2", true)])));
        Assert.Equal([("MelvorBase:Jump1SimplePath", "MelvorBase:Jump1SimpleObstacle2")], running.ReadAgilityShortcuts());
        Assert.Empty(SaveFile.Parse(SaveFile.Decompress(SyntheticAgilitySave(null, null))).ReadAgilityShortcuts());
    }

    [Fact]
    public void Save_loads_from_export_string()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, Convert.ToBase64String(SyntheticSave()));
            Assert.Equal("Tester", SaveFile.Load(path).Header.CharacterName);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReadOpenedItems_reads_per_item_opened_counts()
    {
        var save = SaveFile.Parse(SaveFile.Decompress(SyntheticSave(opened: new Dictionary<string, double>
        {
            ["MelvorBase:Geode"] = 3,
            ["MelvorBase:BirdNest"] = 17,
        })));
        var opened = save.ReadOpenedItems();
        Assert.Equal(2, opened.Count);
        Assert.Equal(3, opened["MelvorBase:Geode"]);
        Assert.Equal(17, opened["MelvorBase:BirdNest"]);

        // A save with no bank Statistics component reads as empty.
        Assert.Empty(SaveFile.Parse(SaveFile.Decompress(SyntheticSave())).ReadOpenedItems());
    }

    internal static byte[] SyntheticSightings(Guid character, DateTime timestamp, int golden, int logs, double offlineHours)
    {
        byte[] counts = Region(w =>
        {
            w.Write(2);
            w.Write((double)golden); w.Write("MelvorBase:GoldenStarfall");
            w.Write(709d); w.Write("MelvorBase:Starfall");
        });
        byte[] stats = Region(w =>
        {
            w.Write(2);
            w.Write("MelvorBase:AstrologyOnlineTimeSpent"); w.Write(8); w.Write(0d);
            w.Write("MelvorBase:AstrologyOfflineTimeSpent"); w.Write(8); w.Write(offlineHours * 3.6e6);
            w.Write(0); w.Write(0); w.Write(0); // item, currency and constellation statistics
            w.Write(1); w.Write("MelvorBase:AstrologyTimesEventObserved"); w.Write(counts.Length); w.Write(counts);
        });
        return SyntheticSave(version: 34, character: character, timestamp: timestamp,
            bankItems: new Dictionary<string, int> { ["MelvorBase:GoldenStarfallSightingsLog"] = logs },
            extra: new Dictionary<string, (string, byte[])>
            {
                ["MelvorBase:Astrology"] = ("Statistics", stats),
                ["MelvorBase:Woodcutting"] = ("Experience", BitConverter.GetBytes(ExperienceTable.XpForLevel(8))),
            });
    }

    internal static byte[] SyntheticJournal(Guid character, DateTime timestamp, int tameCount, double journalXp, int snares)
    {
        const string animal = "MelvorBase:WildCaribou";
        byte[] counts = Region(w =>
        {
            w.Write(2);
            w.Write(17d); w.Write("MelvorBase:FrostcrownCaribou");
            w.Write((double)tameCount); w.Write("MelvorBase:TameCaribou");
        });
        byte[] stats = Region(w =>
        {
            w.Write(0); w.Write(0); w.Write(0); // simple, item and currency statistics
            w.Write(0); // animal statistics
            w.Write(1); w.Write("MelvorBase:HuntingAnimalSpeciesTrapped"); w.Write(counts.Length); w.Write(counts);
        });
        byte[] journal = Region(w =>
        {
            w.Write(1); w.Write(animal); w.Write(9); w.Write(true); w.Write(journalXp);
            w.Write(71); w.Write(35); // deliberately stale totals, rebuilt on load from keyed counters
        });
        return SyntheticSave(version: 34, character: character, timestamp: timestamp,
            bankItems: new Dictionary<string, int> { ["MelvorBase:BasicSnare"] = snares },
            components: new Dictionary<string, IReadOnlyDictionary<string, byte[]>>
            {
                ["MelvorBase:Hunting"] = new Dictionary<string, byte[]>
                {
                    ["Experience"] = BitConverter.GetBytes(ExperienceTable.XpForLevel(85)),
                    ["Statistics"] = stats, ["Journal"] = journal,
                },
            });
    }
}
