// SPDX-License-Identifier: MIT
using Melvor.Core.Saves;

namespace Melvor.Core.Tests;

public class RareEventsTests
{
    private static byte[] Region(Action<BinaryWriter> body)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true)) body(w);
        return ms.ToArray();
    }

    /// <summary>RareEventsComponent.WriteTo: TickTimer, bool hasActive, [event id, region { IsActivated, ChargesLeft }].</summary>
    private static byte[] RareEvents(int ticksLeft, string? eventId, bool activated, int charges) => Region(w =>
    {
        w.Write(true); w.Write(2); w.Write(3600); w.Write(ticksLeft);
        w.Write(eventId is not null);
        if (eventId is null) return;
        w.Write(eventId);
        byte[] active = Region(a => { a.Write(activated); a.Write(charges); });
        w.Write(active.Length); w.Write(active);
    });

    private static SaveFile Save(params (string Entity, byte[] Component)[] entities)
    {
        byte[] raw = Region(w =>
        {
            w.Write(33);
            w.Write(Guid.NewGuid().ToByteArray()); w.Write("Tester"); w.Write("Standard");
            w.Write(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc).ToBinary());
            w.Write("Woodcutting"); w.Write(""); w.Write(""); w.Write("");
            w.Write(42); w.Write(1000L); w.Write(5L); w.Write(false);
            w.Write(entities.Length);
            foreach (var (entity, comp) in entities)
            {
                byte[] body = Region(e => { e.Write(1); e.Write(RareEventsReader.ComponentId); e.Write(comp.Length); e.Write(comp); });
                w.Write(entity); w.Write(body.Length); w.Write(body);
            }
            w.Write(new byte[16]);
        });
        return SaveFile.Parse(raw);
    }

    [Fact]
    public void Reads_active_held_and_empty_auroras()
    {
        var save = Save(
            ("MelvorBase:Woodcutting", RareEvents(242, "MelvorBase:WoodcuttingAurora", true, 132)),
            ("MelvorBase:Astrology", RareEvents(1382, "MelvorBase:AstrologyAurora", false, 180)),
            ("MelvorBase:Mining", RareEvents(110, null, false, 0)));
        var byEntity = save.ReadRareEvents().ToDictionary(x => x.EntityId);

        var wc = byEntity["MelvorBase:Woodcutting"];
        Assert.Equal("MelvorBase:WoodcuttingAurora", wc.EventId);
        Assert.True(wc.IsActivated);
        Assert.Equal(132, wc.ChargesLeft);
        Assert.True(wc.TimerRunning);
        Assert.Equal(242, wc.TicksLeft);
        Assert.Equal(3600, wc.WaitTicks);

        var astro = byEntity["MelvorBase:Astrology"];
        Assert.Equal("MelvorBase:AstrologyAurora", astro.EventId);
        Assert.False(astro.IsActivated);
        Assert.Equal(180, astro.ChargesLeft);

        Assert.Null(byEntity["MelvorBase:Mining"].EventId);
    }

    [GameDataFact]
    public void Every_aurora_has_180_charges_and_a_chance()
    {
        var auroras = TestEnv.Data.OfType("RareBonusesEvent").ToList();
        Assert.Equal(16, auroras.Count);
        Assert.All(auroras, a =>
        {
            Assert.Equal(180, a.Json.GetProperty("Charges").GetInt32());
            Assert.True(a.Json.GetProperty("Chance").GetDouble() > 0);
        });
    }
}
