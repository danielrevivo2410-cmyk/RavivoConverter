using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using System.IO.Compression;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient();
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 210 * 1024 * 1024);
builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 210 * 1024 * 1024;
    o.ValueLengthLimit = 1024 * 1024;
});
var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

const long MaxFileBytes = 100L * 1024 * 1024;
var allowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".opus",
    ".mp4", ".mov", ".mkv", ".webm", ".avi", ".wmv"
};

app.MapGet("/api/health", () => Results.Ok(new
{
    status = "ok",
    app = "Ravivo Converter",
    conversion = File.Exists(app.Configuration["FFmpeg:Path"] ?? "ffmpeg")
}));

app.MapGet("/api/search", async (string q, string? type, IHttpClientFactory clients, IConfiguration config) =>
{
    if (string.IsNullOrWhiteSpace(q))
        return Results.BadRequest(new { error = "יש להזין מילות חיפוש." });

    var http = clients.CreateClient();
    http.Timeout = TimeSpan.FromSeconds(20);
    var mode = (type ?? "all").ToLowerInvariant();

    var youtubeTask = SearchYouTube(http, q, mode, config["YouTube:ApiKey"]);
    var itunesTask = SearchITunes(http, q);
    var jamendoTask = SearchJamendo(http, q, config["Jamendo:ClientId"]);
    await Task.WhenAll(youtubeTask, itunesTask, jamendoTask);

    return Results.Ok(new
    {
        query = q,
        youtube = youtubeTask.Result,
        itunes = itunesTask.Result,
        jamendo = jamendoTask.Result
    });
});

app.MapGet("/api/playlist", async (string url, IHttpClientFactory clients, IConfiguration config) =>
{
    var playlistId = GetPlaylistId(url);
    if (playlistId is null)
        return Results.BadRequest(new { error = "קישור הפלייליסט אינו תקין או שחסר בו מזהה list." });

    var apiKey = config["YouTube:ApiKey"];
    if (string.IsNullOrWhiteSpace(apiKey))
        return Results.Problem("YouTube API key לא הוגדר. הוראות מופיעות בקובץ README.");

    var http = clients.CreateClient();
    try
    {
        http.Timeout = TimeSpan.FromSeconds(20);
        var playlistApi = "https://www.googleapis.com/youtube/v3/playlists?part=snippet,contentDetails&maxResults=1&id=" +
            Uri.EscapeDataString(playlistId) + "&key=" + Uri.EscapeDataString(apiKey);
        using var playlistResponse = await http.GetAsync(playlistApi);
        if (!playlistResponse.IsSuccessStatusCode)
            return Results.Problem("YouTube לא אישר את בקשת הפלייליסט. בדוק שהמפתח תקין, שה-API מופעל ושהפלייליסט ציבורי.", statusCode: (int)playlistResponse.StatusCode);
        var playlist = await playlistResponse.Content.ReadFromJsonAsync<YouTubePlaylistDetailsResponse>();
        var details = playlist?.Items.FirstOrDefault();
        if (details is null)
            return Results.NotFound(new { error = "הפלייליסט לא נמצא או אינו ציבורי." });

        var items = new List<object>();
        string? nextPageToken = null;
        do
        {
            var pageApi = "https://www.googleapis.com/youtube/v3/playlistItems?part=snippet,contentDetails&maxResults=50&playlistId=" +
                Uri.EscapeDataString(playlistId) + "&key=" + Uri.EscapeDataString(apiKey) +
                (nextPageToken is null ? "" : "&pageToken=" + Uri.EscapeDataString(nextPageToken));
            using var pageResponse = await http.GetAsync(pageApi);
            if (!pageResponse.IsSuccessStatusCode)
                return Results.Problem("YouTube לא הצליח להחזיר את פריטי הפלייליסט. בדוק מכסה והגדרות API.", statusCode: (int)pageResponse.StatusCode);
            var data = await pageResponse.Content.ReadFromJsonAsync<YouTubePlaylistResponse>();
            foreach (var entry in data?.Items ?? [])
            {
                var snippet = entry.Snippet;
                if (string.IsNullOrWhiteSpace(snippet?.Title)) continue;
                var videoId = snippet.ResourceId?.VideoId;
                items.Add(new
                {
                    title = snippet.Title,
                    channel = snippet.VideoOwnerChannelTitle ?? snippet.ChannelTitle,
                    thumbnail = snippet.Thumbnails?.Medium?.Url ?? snippet.Thumbnails?.Default?.Url,
                    videoId,
                    watchUrl = videoId is null ? null : $"https://www.youtube.com/watch?v={videoId}",
                    duration = (string?)null
                });
            }
            nextPageToken = data?.NextPageToken;
        } while (nextPageToken is not null && items.Count < 500);

        var title = details.Snippet?.Title;
        var thumbnail = details.Snippet?.Thumbnails?.Medium?.Url ?? details.Snippet?.Thumbnails?.Default?.Url;
        var note = nextPageToken is null ? $"{items.Count} פריטים נטענו. המערכת מציגה מידע בלבד." : "מוצגים עד 500 פריטים. זהו מידע בלבד.";
        return Results.Ok(new { playlistId, title, thumbnail, items, note });
    }
    catch (OperationCanceledException)
    {
        return Results.Problem("הבקשה ל-YouTube ארכה זמן רב מדי. נסה שוב.", statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (HttpRequestException)
    {
        return Results.Problem("לא ניתן להתחבר ל-YouTube כרגע. בדוק את החיבור ונסה שוב.", statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapPost("/api/convert", async (HttpRequest request, IConfiguration config, CancellationToken cancellationToken) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "יש לשלוח קובץ בטופס multipart/form-data." });

    var form = await request.ReadFormAsync(cancellationToken);
    var uploads = form.Files;
    if (uploads.Count == 0)
        return Results.BadRequest(new { error = "לא נבחרו קבצים." });
    if (uploads.Count > 20)
        return Results.BadRequest(new { error = "אפשר להמיר עד 20 קבצים בכל פעולה." });

    foreach (var file in uploads)
    {
        var ext = Path.GetExtension(Path.GetFileName(file.FileName));
        if (!allowedExtensions.Contains(ext))
            return Results.BadRequest(new { error = $"סוג הקובץ {ext} אינו נתמך." });
        if (file.Length <= 0 || file.Length > MaxFileBytes)
            return Results.BadRequest(new { error = "כל קובץ חייב להיות עד 100MB ולא ריק." });
    }

    var ffmpeg = config["FFmpeg:Path"] ?? "ffmpeg";
    var quality = form["quality"].ToString();
    var bitrate = quality switch { "high" => "256k", "low" => "128k", _ => "192k" };
    var jobDir = Path.Combine(Path.GetTempPath(), "ravivo-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(jobDir);

    try
    {
        var outputPaths = new List<string>();
        foreach (var file in uploads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var safeBase = Path.GetFileNameWithoutExtension(file.FileName);
            safeBase = string.Concat(safeBase.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            if (string.IsNullOrWhiteSpace(safeBase)) safeBase = "audio";
            var inputPath = Path.Combine(jobDir, Guid.NewGuid().ToString("N") + Path.GetExtension(file.FileName));
            var outputPath = Path.Combine(jobDir, $"{safeBase}-{outputPaths.Count + 1}.mp3");

            await using (var fs = new FileStream(inputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await file.CopyToAsync(fs, cancellationToken);

            var start = new ProcessStartInfo
            {
                FileName = ffmpeg,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            start.ArgumentList.Add("-nostdin");
            start.ArgumentList.Add("-hide_banner");
            start.ArgumentList.Add("-loglevel");
            start.ArgumentList.Add("error");
            start.ArgumentList.Add("-y");
            start.ArgumentList.Add("-i");
            start.ArgumentList.Add(inputPath);
            start.ArgumentList.Add("-vn");
            start.ArgumentList.Add("-codec:a");
            start.ArgumentList.Add("libmp3lame");
            start.ArgumentList.Add("-b:a");
            start.ArgumentList.Add(bitrate);
            start.ArgumentList.Add(outputPath);

            using var process = new Process { StartInfo = start };
            process.Start();
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                throw new TimeoutException("ההמרה ארכה יותר מדי זמן או בוטלה.");
            }

            var errorText = await stderrTask;
            if (process.ExitCode != 0 || !File.Exists(outputPath))
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(errorText) ? "FFmpeg לא הצליח להמיר את הקובץ." : errorText[..Math.Min(errorText.Length, 500)]);

            outputPaths.Add(outputPath);
        }

        if (outputPaths.Count == 1)
        {
            var bytes = await File.ReadAllBytesAsync(outputPaths[0], cancellationToken);
            return Results.File(bytes, "audio/mpeg", Path.GetFileName(outputPaths[0]));
        }

        var zipPath = Path.Combine(Path.GetTempPath(), "Ravivo-Converted-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                foreach (var outputPath in outputPaths)
                    archive.CreateEntryFromFile(outputPath, Path.GetFileName(outputPath), System.IO.Compression.CompressionLevel.Fastest);
            }
            var zipBytes = await File.ReadAllBytesAsync(zipPath, cancellationToken);
            return Results.File(zipBytes, "application/zip", "Ravivo-Converted.zip");
        }
        finally
        {
            try { File.Delete(zipPath); } catch { }
        }
    }
    catch (TimeoutException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
    finally
    {
        try { Directory.Delete(jobDir, true); } catch { }
    }
});

app.Run();

static string? GetPlaylistId(string input)
{
    if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
    var host = uri.Host;
    var validHost = host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);
    if (!validHost) return null;
    var playlistId = System.Web.HttpUtility.ParseQueryString(uri.Query)["list"]?.Trim();
    return playlistId is { Length: > 0 and <= 128 } && playlistId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? playlistId : null;
}

static async Task<object> SearchYouTube(HttpClient http, string q, string mode, string? key)
{
    if (string.IsNullOrWhiteSpace(key))
        return new { configured = false, message = "YouTube API key לא הוגדר.", items = Array.Empty<object>() };

    try
    {
        var kinds = mode == "videos" ? new[] { "video" } : mode == "playlists" ? new[] { "playlist" } : new[] { "video", "playlist" };
        var tasks = kinds.Select(async kind =>
        {
            var url = "https://www.googleapis.com/youtube/v3/search?part=snippet&type=" + kind +
                "&maxResults=8&q=" + Uri.EscapeDataString(q) + "&key=" + Uri.EscapeDataString(key);
            var data = await http.GetFromJsonAsync<YouTubeSearchResponse>(url);
            return data?.Items.Select(x => new
            {
                title = x.Snippet?.Title,
                creator = x.Snippet?.ChannelTitle,
                thumbnail = x.Snippet?.Thumbnails?.Medium?.Url ?? x.Snippet?.Thumbnails?.Default?.Url,
                url = x.Id?.VideoId is string vid ? $"https://www.youtube.com/watch?v={vid}" :
                      x.Id?.PlaylistId is string pid ? $"https://www.youtube.com/playlist?list={pid}" : null,
                kind = x.Id?.PlaylistId is not null ? "playlist" : "video"
            }).ToArray() ?? [];
        });
        var items = (await Task.WhenAll(tasks)).SelectMany(x => x).ToArray();
        return new { configured = true, items };
    }
    catch (HttpRequestException) { return new { configured = true, message = "חיפוש YouTube נכשל. בדוק חיבור, מפתח API ומכסה.", items = Array.Empty<object>() }; }
    catch (TaskCanceledException) { return new { configured = true, message = "החיפוש ב-YouTube ארך זמן רב מדי.", items = Array.Empty<object>() }; }
}

static async Task<object> SearchITunes(HttpClient http, string q)
{
    var url = "https://itunes.apple.com/search?term=" + Uri.EscapeDataString(q) + "&country=IL&media=music&entity=song&limit=8";
    try
    {
        var data = await http.GetFromJsonAsync<ITunesResponse>(url);
        var items = data?.Results.Select(x => new
        {
            title = x.TrackName, creator = x.ArtistName, album = x.CollectionName,
            thumbnail = x.ArtworkUrl100, previewUrl = x.PreviewUrl, url = x.TrackViewUrl,
            kind = "song"
        }).ToArray() ?? [];
        return new { configured = true, items };
    }
    catch { return new { configured = true, message = "חיפוש iTunes לא זמין כרגע.", items = Array.Empty<object>() }; }
}

static async Task<object> SearchJamendo(HttpClient http, string q, string? clientId)
{
    if (string.IsNullOrWhiteSpace(clientId))
        return new { configured = false, message = "Jamendo Client ID לא הוגדר.", items = Array.Empty<object>() };
    var url = "https://api.jamendo.com/v3.0/tracks/?client_id=" + Uri.EscapeDataString(clientId) +
        "&format=json&limit=8&namesearch=" + Uri.EscapeDataString(q) + "&include=licenses";
    try
    {
        var data = await http.GetFromJsonAsync<JamendoResponse>(url);
        var items = data?.Results.Select(x => new
        {
            title = x.Name, creator = x.ArtistName, album = x.AlbumName,
            thumbnail = x.Image, url = x.ShareUrl,
            downloadUrl = x.AudioDownloadAllowed ? x.AudioDownload : null,
            downloadAllowed = x.AudioDownloadAllowed, license = x.LicenseCcUrl, kind = "song"
        }).ToArray() ?? [];
        return new { configured = true, items };
    }
    catch { return new { configured = true, message = "חיפוש Jamendo לא זמין כרגע.", items = Array.Empty<object>() }; }
}

public sealed class YouTubePlaylistResponse { [JsonPropertyName("items")] public List<YouTubePlaylistItem> Items { get; set; } = []; [JsonPropertyName("nextPageToken")] public string? NextPageToken { get; set; } }
public sealed class YouTubePlaylistDetailsResponse { [JsonPropertyName("items")] public List<YouTubePlaylistDetails> Items { get; set; } = []; }
public sealed class YouTubePlaylistDetails { [JsonPropertyName("snippet")] public YouTubeSnippet? Snippet { get; set; } }
public sealed class YouTubePlaylistItem { [JsonPropertyName("snippet")] public YouTubeSnippet? Snippet { get; set; } }
public sealed class YouTubeSearchResponse { [JsonPropertyName("items")] public List<YouTubeSearchItem> Items { get; set; } = []; }
public sealed class YouTubeSearchItem { [JsonPropertyName("id")] public YouTubeSearchId? Id { get; set; } [JsonPropertyName("snippet")] public YouTubeSnippet? Snippet { get; set; } }
public sealed class YouTubeSearchId { [JsonPropertyName("kind")] public string? Kind { get; set; } [JsonPropertyName("videoId")] public string? VideoId { get; set; } [JsonPropertyName("playlistId")] public string? PlaylistId { get; set; } }
public sealed class YouTubeSnippet
{
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("channelTitle")] public string? ChannelTitle { get; set; }
    [JsonPropertyName("videoOwnerChannelTitle")] public string? VideoOwnerChannelTitle { get; set; }
    [JsonPropertyName("thumbnails")] public YouTubeThumbnails? Thumbnails { get; set; }
    [JsonPropertyName("resourceId")] public YouTubeResourceId? ResourceId { get; set; }
}
public sealed class YouTubeThumbnails { [JsonPropertyName("default")] public YouTubeThumbnail? Default { get; set; } [JsonPropertyName("medium")] public YouTubeThumbnail? Medium { get; set; } }
public sealed class YouTubeThumbnail { [JsonPropertyName("url")] public string? Url { get; set; } }
public sealed class YouTubeResourceId { [JsonPropertyName("videoId")] public string? VideoId { get; set; } }
public sealed class ITunesResponse { [JsonPropertyName("results")] public List<ITunesTrack> Results { get; set; } = []; }
public sealed class ITunesTrack
{
    [JsonPropertyName("trackName")] public string? TrackName { get; set; }
    [JsonPropertyName("artistName")] public string? ArtistName { get; set; }
    [JsonPropertyName("collectionName")] public string? CollectionName { get; set; }
    [JsonPropertyName("artworkUrl100")] public string? ArtworkUrl100 { get; set; }
    [JsonPropertyName("previewUrl")] public string? PreviewUrl { get; set; }
    [JsonPropertyName("trackViewUrl")] public string? TrackViewUrl { get; set; }
}
public sealed class JamendoResponse { [JsonPropertyName("results")] public List<JamendoTrack> Results { get; set; } = []; }
public sealed class JamendoTrack
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("artist_name")] public string? ArtistName { get; set; }
    [JsonPropertyName("album_name")] public string? AlbumName { get; set; }
    [JsonPropertyName("image")] public string? Image { get; set; }
    [JsonPropertyName("shareurl")] public string? ShareUrl { get; set; }
    [JsonPropertyName("audiodownload")] public string? AudioDownload { get; set; }
    [JsonPropertyName("audiodownload_allowed")] public bool AudioDownloadAllowed { get; set; }
    [JsonPropertyName("license_ccurl")] public string? LicenseCcUrl { get; set; }
}
