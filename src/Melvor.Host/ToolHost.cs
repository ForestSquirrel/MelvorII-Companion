using System.Text.Json;
using Melvor.Core.Cache;
using Melvor.Core.Data;
using Melvor.Core.Extraction;
using Melvor.Core.Index;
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
    /// <summary>Returns the save to watch (newest by default). Null disables save sync.</summary>
    public Func<string?>? FindSave { get; init; }
    public int Port { get; init; } = 5177;
    /// <summary>Built React app; null in development (Vite dev server serves the UI).</summary>
    public IFileProvider? UiFiles { get; init; }
    public TimeSpan SavePollInterval { get; init; } = TimeSpan.FromSeconds(2);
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
        var watcher = o.FindSave is null ? null : new SaveWatcher(o.FindSave, o.SavePollInterval);
        var view = new ItemView(data, index, watcher);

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
        api.MapGet("/status", () => new SyncStatusDto(
            versionLock.GameVersion,
            watcher?.ReadAtUtc?.ToString("o"),
            watcher?.Current?.Header.CharacterName,
            watcher is null || watcher.Current is null ? (watcher?.Error is null ? "noSave" : "error")
                : watcher.Reading ? "reading" : watcher.Error is null ? "synced" : "error",
            watcher?.Error));
        api.MapGet("/items", () => view.Items());
        api.MapGet("/items/{id}", (string id) =>
            view.Detail(GameData.Qualify("MelvorBase", id)) is { } d ? Results.Ok(d) : Results.NotFound());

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
                "<!doctype html><title>Melvor Calc</title><body style=\"font-family:sans-serif\">" +
                "<h1>UI not built</h1><p>Run <code>npm run build</code> in <code>ui/</code> and rebuild, " +
                "or use the Vite dev server. The API is up: <a href=\"/api/status\">/api/status</a>.</p>",
                "text/html"));
        }
        return app;
    }

    /// <summary>Game dir from Steam, or null (caller asks the user).</summary>
    public static string? LocateGame() => GameLocator.FindGameDir();
}
