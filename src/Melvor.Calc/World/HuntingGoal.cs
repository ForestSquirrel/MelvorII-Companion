// SPDX-FileCopyrightText: 2026 ForestSquirrel
// SPDX-License-Identifier: AGPL-3.0-only
// See LICENSE in this directory for the terms and warranty disclaimer.
using System.Runtime.CompilerServices;
using Melvor.Core.Data;
using Melvor.Core.Saves;

namespace Melvor.Calc.World;

/// <summary>A journal milestone in one sampled route. Tracking can finish a level before a catch.</summary>
public sealed record HuntStep(double FromXp, double ToXp, int FromLevel, int ToLevel, int Tracks, int Attempts,
    string? Trap, long RequiredTraps, string? Found, bool Training);

/// <summary>Configured animals, their weighted species and just the products marked as collectables.</summary>
internal sealed class HuntingBook
{
    private static readonly ConditionalWeakTable<GameData, HuntingBook> Books = new();
    public static HuntingBook For(GameData data) => Books.GetValue(data, static d => new HuntingBook(d));

    public IReadOnlyList<GameObject> Animals { get; }
    public Dictionary<string, (string Name, IReadOnlyList<(string Item, int Qty, double Chance, bool Collectable)> Extras)> Species { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> SpeciesCounters { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> CollectableCounters { get; } = new(StringComparer.Ordinal);

    private HuntingBook(GameData data)
    {
        if (data.Get(GameData.EntityConfigType, Hunting.Entity) is not { } config || !config.Json.TryGetProperty("Animals", out var animals))
        {
            Animals = [];
            return;
        }
        Animals = [.. animals.EnumerateArray().Select(a => data.Get("HuntingAnimal", ActionCtx.Str(a, "Id")!)).OfType<GameObject>()];
        foreach (var animal in Animals)
        {
            if (!animal.Json.TryGetProperty("RareSpecies", out var table)) continue;
            foreach (var row in table.EnumerateArray())
            {
                if (ActionCtx.Str(row, "Species") is not { } id || Species.ContainsKey(id)) continue;
                var sp = WorldSims.Species(data, id);
                Species.Add(id, sp);
                SpeciesCounters[HuntingGoal.SpeciesKey(id)] = 1;
                foreach (var extra in sp.Extras)
                    if (extra.Collectable) CollectableCounters[HuntingGoal.ItemKey(extra.Item)] = 1;
            }
        }
    }
}

/// <summary>One of the game's four Hunting journal conditions, resolved by ID.</summary>
public sealed record HuntingGoal : WorldGoal
{
    public const string SpeciesStat = "MelvorBase:HuntingAnimalSpeciesTrapped";
    internal static string SpeciesKey(string id) => SpeciesStat + WorldSnapshot.StatisticKeySeparator + id;
    internal static string ItemKey(string id) => ProductGoal.BankEntity + "ItemFound" + WorldSnapshot.StatisticKeySeparator + id;
    internal GameData Data { get; }
    internal HuntingBook Book { get; }
    public int JournalLevel { get; }
    public GuildWork Target => Work!;

    private HuntingGoal(GameData data, HuntingBook book, GuildWork work, int level)
    {
        Data = data;
        Book = book;
        Work = work;
        JournalLevel = level;
    }

    public static HuntingGoal? Create(GameData data, string task, GuildMeasure measure, double count, double level = 0, string? species = null)
    {
        if (!(count > 0) || !double.IsInteger(count) || count > int.MaxValue) return null;
        var book = HuntingBook.For(data);
        var work = new GuildWork(task, WorldSims.Hunting, measure, count);
        switch (measure)
        {
            case GuildMeasure.JournalLevels when double.IsInteger(level) && level is >= 2 and <= MoreProgressReader.JournalLevelCap:
                work = work with { Units = book.Animals.ToDictionary(a => a.Id, _ => MoreProgressReader.JournalXpFor((int)level), StringComparer.Ordinal) };
                break;
            case GuildMeasure.RareSpecies:
                work = work with { Units = book.SpeciesCounters };
                break;
            case GuildMeasure.Collectables:
                work = work with { Units = book.CollectableCounters };
                break;
            case GuildMeasure.NamedSpecies when species is not null && count == 1 && book.Species.ContainsKey(species):
                work = work with { Subject = species, Statistic = SpeciesKey(species) };
                break;
            default:
                return null;
        }
        if (work.Units is { } units && count > units.Count) return null;
        return new HuntingGoal(data, book, work, (int)level);
    }
}
