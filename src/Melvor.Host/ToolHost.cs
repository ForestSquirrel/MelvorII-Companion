using System.Text.Json;
using Melvor.Core.Cache;
using Melvor.Core.Data;
using Melvor.Core.Extraction;
using Melvor.Core.Index;
using Melvor.Host.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Melvor.Host;

public sealed class ToolHostOptions
{
    public required string GameDir { get; init; }
    public required string CacheRoot { get; init; }
    /// <summary>All save files the user can pick from. Null disables save sync.</summary>
    public Func<IReadOnlyList<FileInfo>>? ListSaves { get; init; }
    /// <summary>settings.json (selected save, …). Defaults to next to the cache folder.</summary>
    public string? SettingsPath { get; init; }
    public int Port { get; init; } = 5177;
    /// <summary>Built React app; null in development (Vite dev server serves the UI).</summary>
    public IFileProvider? UiFiles { get; init; }
    public TimeSpan SavePollInterval { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>The app's version (stamped from the release tag). Null (the CLI) turns update checks off.</summary>
    public string? AppVersion { get; init; }
    /// <summary>
    /// Hands an update to the updater and closes the app; returns an error to show instead, or null once started.
    /// Null when this host can't update itself (the CLI): the UI then only links to the releases page.
    /// </summary>
    public Func<UpdatePlan, string?>? StartUpdate { get; init; }
    /// <summary>GitHub API client for update checks; defaults to api.github.com.</summary>
    public HttpClient? UpdateHttp { get; init; }
}

/// <summary>
/// Local HTTP host: ensures the cache, loads data + reverse index, watches the save, and serves
/// /api/*, /icons/* and the UI. Binds to 127.0.0.1 only.
/// </summary>
public static class ToolHost
{
    public const string MissingArtwork = "Assets/Icons/missing_artwork.png";

    public static WebApplication Build(ToolHostOptions o)
    {
        var cache = new GameCache(o.CacheRoot);
        var (_, versionLock) = cache.EnsureUpToDate(o.GameDir);
        var data = GameData.LoadDirectory(cache.DataDir);
        var index = ReverseIndex.Build(data);
        string settingsPath = o.SettingsPath ?? Path.Combine(Path.GetDirectoryName(cache.Root)!, "settings.json");
        var selection = o.ListSaves is null ? null : new SaveSelection(o.ListSaves, settingsPath);
        var watcher = selection is null ? null : new SaveWatcher(selection.SelectedPath, o.SavePollInterval);
        var help = new HelpOverrides(new[] { Path.GetDirectoryName(Path.GetFullPath(settingsPath)), Path.GetDirectoryName(Environment.ProcessPath) }
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        var lookups = new Lookups(data, index);
        var view = new ItemView(lookups, watcher);
        var enemies = new EnemyView(lookups, view);
        var equipment = new EquipmentView(lookups, view, watcher);
        var calc = new CalcView(lookups, watcher);
        view.Calc = calc;
        var unlocks = new Unlocks(lookups, watcher);
        view.Unlocks = unlocks;
        equipment.Unlocks = unlocks;
        var quests = new QuestView(lookups, watcher) { Unlocks = unlocks };
        var combat = new CombatView(lookups, enemies, watcher);
        var live = new LiveView(lookups, watcher) { Calc = calc, Combat = combat };
        var sim = new SimView(lookups, watcher, combat, enemies) { Calc = calc, Unlocks = unlocks };
        calc.ToolbeltSlotsOf = sim.ToolbeltSlotDtos;
        var money = new MoneyView(lookups) { Calc = calc, Combat = combat, Items = view };
        var food = new FoodView(lookups, watcher) { Calc = calc, Combat = combat, Items = view };
        var mastery = new MasteryView(lookups, watcher, enemies);
        var astrology = new AstrologyView(lookups) { Calc = calc };
        var planner = new PlannerView(lookups, watcher, calc, view, sim, mastery, combat);
        var updates = new UpdateChecker(o.UpdateHttp ?? UpdateChecker.CreateHttpClient(o.AppVersion ?? "dev"), o.AppVersion,
            canInstall: o.StartUpdate is not null);

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{o.Port}");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.ConfigureHttpJsonOptions(j =>
        {
            j.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            j.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
        });
        var app = builder.Build();
        app.Lifetime.ApplicationStopping.Register(() => { watcher?.Dispose(); data.Dispose(); });

        var api = app.MapGroup("/api");
        // A user's help.<lang>.json (overrides the Help mode's built-in text); 404 when there is none.
        api.MapGet("/help/{lang}", (string lang) =>
        {
            try { return help.Find(lang) is { } h ? Results.Ok(h) : Results.NotFound(); }
            catch (Exception e) when (e is ArgumentException or InvalidDataException or IOException) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/status", () => new SyncStatusDto(
            versionLock.GameVersion,
            watcher?.ReadAtUtc?.ToString("o"),
            watcher?.Current?.Header.CharacterName,
            StatusState(selection, watcher),
            watcher?.Error,
            selection?.SelectedId,
            NullIfEmpty(watcher?.Current?.Header.ActiveEntityName),
            NullIfEmpty(watcher?.Current?.Header.ActiveActionName),
            NullIfEmpty(LiveView.StripRes(watcher?.Current?.Header.ActiveActionIcon)),
            o.AppVersion,
            CombatStyleOrNull(combat)));
        // Update check against GitHub's latest release (cached; ?force=true asks again). The UI calls it only while
        // the "Check for updates" setting is on, so with it off the app makes no request to GitHub.
        api.MapGet("/update", (bool? force, CancellationToken ct) => updates.CheckAsync(force ?? false, ct));
        api.MapPost("/update/apply", () =>
        {
            if (o.StartUpdate is null) return Results.BadRequest(new { error = "This build can't update itself." });
            if (updates.Pending is not { } plan) return Results.BadRequest(new { error = "No verified update is available." });
            return o.StartUpdate(plan) is { } error ? Results.BadRequest(new { error }) : Results.Accepted();
        });
        api.MapGet("/saves", () => selection is null
            ? new SaveListDto(null, [])
            : new SaveListDto(selection.SelectedId, selection.List().Select(SaveDto).ToList()));
        api.MapPut("/saves/selected", (SelectSaveRequest req) =>
        {
            if (selection is null || watcher is null) return Results.NotFound();
            if (!selection.Select(req.Id)) return Results.NotFound();
            watcher.Poll(); // load now instead of waiting for the next tick
            return Results.NoContent();
        });
        api.MapGet("/items", () => view.Items());
        api.MapGet("/item-stats", () => view.Facets.Stats());
        api.MapGet("/items/{id}", (string id, string? type) =>
            view.Detail(GameData.Qualify("MelvorBase", id), type) is { } d ? Results.Ok(d) : Results.NotFound());
        // ?qty=1&alternatives=4&depth=6&bank=true&quests=true&automation=false&group=true&available=false
        api.MapGet("/items/{id}/tree", (string id, double? qty, int? alternatives, int? depth, bool? bank, bool? quests, bool? automation, bool? group, bool? available) =>
            view.Tree(GameData.Qualify("MelvorBase", id), qty ?? 1, alternatives ?? 4, depth ?? 6, bank ?? true,
                quests ?? true, automation ?? false, group ?? true, available ?? false) is { } t
                ? Results.Ok(t) : Results.NotFound());
        api.MapGet("/enemies", () => enemies.List());
        api.MapGet("/areas", () => enemies.Areas());
        api.MapGet("/tags", () => view.AllTags());
        api.MapGet("/enemies/{id}", (string id) =>
            enemies.Detail(GameData.Qualify("MelvorBase", id)) is { } d ? Results.Ok(d) : Results.NotFound());
        api.MapGet("/equipment", () => equipment.State());
        api.MapGet("/calc", () => calc.List());
        api.MapGet("/quests", () => quests.List());
        api.MapGet("/live", () => live.Get());
        api.MapGet("/money", () => money.Get());
        api.MapGet("/food", () => food.Get());
        // The food list with the player's source list (Food → Sources); without one, the default list.
        api.MapPost("/food", (FoodRequestDto req) => food.Get(req.Sources, req.Groups));
        // The default source list (Defaults/food-sources.json expanded to items): seeds the player's list and resets it.
        api.MapGet("/food/sources/defaults", () => FoodSources.Defaults(lookups));
        api.MapGet("/mastery", () => mastery.List());
        api.MapGet("/astrology", () => astrology.List());
        // A constellation's rare things (sightings, observations, rare events, aurora): expected rate and the save's history.
        api.MapGet("/astrology/rare", (string constellation) => sim.Targets("astrology", GameData.Qualify("MelvorBase", constellation)));
        // Enemies a combat mastery task can be done on, with their never-found loot.
        api.MapGet("/mastery-task/enemies", (string task) =>
            mastery.TaskEnemies(GameData.Qualify("MelvorBase", task)) is { } list ? Results.Ok(list) : Results.NotFound());
        api.MapGet("/mastery/{skill}", (string skill) =>
            mastery.Detail(GameData.Qualify("MelvorBase", skill)) is { } d ? Results.Ok(d) : Results.NotFound());
        api.MapGet("/calc/{skill}", (string skill, HttpRequest req) =>
            calc.Table(skill, req.Query.ToDictionary(q => q.Key, q => (string?)q.Value.ToString())) is { } t ? Results.Ok(t) : Results.NotFound());

        api.MapPost("/combat/setup", (CombatRequest req) => combat.SetupFor(req));
        // The fight against every enemy (All enemies tab): a background job (one at a time), polled for progress and the result; DELETE cancels.
        api.MapPost("/combat/all", (CombatRequest req) => combat.StartAll(req));
        api.MapGet("/combat/all/{id}", (string id) => combat.AllStatus(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/combat/all/{id}", (string id) => combat.CancelAll(id) ? Results.NoContent() : Results.NotFound());
        // Best loadout and the combat simulation: background jobs (one of each at a time), polled for progress and the result; DELETE cancels.
        api.MapPost("/combat/optimize", (OptimizeRequest req) =>
        {
            try { return Results.Ok(sim.StartOptimize(req)); }
            catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/combat/optimize/{id}", (string id) => sim.OptimizeStatus(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/combat/optimize/{id}", (string id) => sim.CancelOptimize(id) ? Results.NoContent() : Results.NotFound());
        api.MapPost("/combat/sim", (SimRequest req) =>
        {
            try { return Results.Ok(sim.StartCombatSim(req)); }
            catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/combat/sim/{id}", (string id) => sim.CombatSimStatus(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/combat/sim/{id}", (string id) => sim.CancelCombatSim(id) ? Results.NoContent() : Results.NotFound());
        // Training spots: a background search (one at a time), polled for progress and partial results; DELETE cancels.
        api.MapPost("/combat/train", (TrainRequest req) =>
        {
            try { return Results.Ok(sim.StartTraining(req)); }
            catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/combat/train/{id}", (string id) => sim.TrainingStatus(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/combat/train/{id}", (string id) => sim.CancelTraining(id) ? Results.NoContent() : Results.NotFound());
        // Planner: an ordered plan of goals worked out as a background job (one at a time), polled; DELETE cancels.
        api.MapPost("/plan", (PlanRequestDto req) =>
        {
            try { return Results.Ok(planner.Start(req)); }
            catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
        });
        api.MapGet("/plan/{id}", (string id) => planner.Status(id) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapDelete("/plan/{id}", (string id) => planner.Cancel(id) ? Results.NoContent() : Results.NotFound());
        // The current save's state of what a plan depends on (compare with its InputSignature to know whether to recompute).
        api.MapGet("/plan/inputs", (string? skills, bool? combat) =>
            planner.Inputs((skills ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), combat ?? false));
        // The current save's XP per skill, for the Planner's live progress bars.
        api.MapGet("/plan/progress", () => planner.Progress());
        // Live progress of a computed plan (its steps and baseline) against the current save: per step and per goal.
        api.MapPost("/plan/progress", (PlanTrackRequestDto req) => planner.Track(req));
        // The Planner's default whitelist (empty) and blacklist (geode pickaxes), for a first run.
        api.MapGet("/plan/lists/defaults", () => planner.DefaultLists());
        // The farming and ranching setup the plan can use (plots per category, composts, the save's pastures).
        api.MapGet("/plan/passive-setup", () => planner.PassiveSetupInfo());
        // A Mastery Guild task as plan goals (one per unfinished requirement).
        api.MapGet("/plan/mastery-task", (string task) =>
            planner.MasteryTask(GameData.Qualify("MelvorBase", task)) is { } t ? Results.Ok(t) : Results.NotFound());
        api.MapGet("/sim", () => sim.List());
        api.MapGet("/sim/{skill}", (string skill) => sim.Setup(skill) is { } s ? Results.Ok(s) : Results.NotFound());
        api.MapGet("/sim/{skill}/targets", (string skill, string action) => sim.Targets(skill, GameData.Qualify("MelvorBase", action)));
        api.MapPost("/sim/{skill}/run", (string skill, SimRequest req) =>
        {
            try
            {
                return sim.Run(skill, req with { Action = GameData.Qualify("MelvorBase", req.Action) }) is { } r ? Results.Ok(r) : Results.NotFound();
            }
            catch (InvalidOperationException e)
            {
                return Results.BadRequest(new { error = e.Message });
            }
        });

        // Icons: /icons/Assets/Items/Foo.webp from the cache; missing art falls back like the game does.
        var icons = new PhysicalFileProvider(cache.IconsDir);
        string fallback = "/" + GameExtractor.IconCachePath(MissingArtwork);
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/icons", out var rest)
                && !icons.GetFileInfo(rest.Value!).Exists)
                ctx.Request.Path = "/icons" + fallback;
            await next();
        });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = icons, RequestPath = "/icons" });

        if (o.UiFiles is not null)
        {
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = o.UiFiles });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = o.UiFiles });
        }
        else
        {
            app.MapGet("/", () => Results.Content(
                "<!doctype html><title>MelvorII Companion</title><body style=\"font-family:sans-serif\">" +
                "<h1>UI not built</h1><p>Run <code>npm run build</code> in <code>ui/</code> and rebuild, " +
                "or use the Vite dev server. The API is up: <a href=\"/api/status\">/api/status</a>.</p>",
                "text/html"));
        }
        return app;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    /// <summary>The save's combat style for the top bar cat; a save the readers can't follow just gives none.</summary>
    private static string? CombatStyleOrNull(CombatView combat)
    {
        try { return combat.CurrentStyle(); }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string StatusState(SaveSelection? selection, SaveWatcher? watcher)
    {
        if (selection is null || watcher is null) return "noSave";
        if (selection.SelectedId is null) return "selectSave";
        if (watcher.Current is null) return watcher.Error is null ? "reading" : "error";
        return watcher.Error is null ? "synced" : "error";
    }

    private static SaveSummaryDto SaveDto(Melvor.Core.Saves.SaveInfo s) => new(
        s.Id, s.Header?.CharacterName, s.Header?.Gamemode,
        s.Header?.Timestamp.ToUniversalTime().ToString("o"), s.FileModifiedUtc.ToString("o"),
        s.Header?.TotalLevel, s.Header?.GP, s.Header?.IsDemo, s.Version,
        string.IsNullOrEmpty(s.Header?.ActiveActionName) ? null : s.Header!.ActiveActionName,
        string.IsNullOrEmpty(s.Header?.ActiveEntityName) ? null : s.Header!.ActiveEntityName,
        s.Error);

    /// <summary>Game dir from Steam, or null (caller asks the user).</summary>
    public static string? LocateGame() => GameLocator.FindGameDir();
}
