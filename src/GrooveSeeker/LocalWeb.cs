using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

internal record WebCommand(string Command, string[] Arguments, string? OutputPath);
internal record StageRequest(string Json);
internal record CreateFolderRequest(string Parent, string Name);
internal record SaveSessionRequest(string Json);
internal record WebPreferences(string MusicFolder, string? RootFolder = null, bool? AllowAutomaticMbidOverride = null, bool? PreserveMetadataByDefault = null);
internal record ClientLogRequest(string Message);
internal static class LocalWeb
{
    private static readonly string BuildTime = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildTime")?.Value ?? "dev";
    private static long SessionSize(string folder)
    {
        long bytes = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
            try { bytes += file.Length; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return bytes;
    }

    public static async Task<int> RunAsync()
    {
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string bindAddress = Environment.GetEnvironmentVariable("GROOVE_WEB_BIND") ?? "127.0.0.1";
        if (!System.Net.IPAddress.TryParse(bindAddress, out var bindIp) || bindIp.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || bindIp.Equals(System.Net.IPAddress.Any)) throw new InvalidOperationException("GROOVE_WEB_BIND must be a specific IPv4 address.");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{bindAddress}:54832");
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 96_000_000);
        var app = builder.Build();
        var gate = new SemaphoreSlim(1, 1);
        Process? activeProcess=null; string? activeCommand=null,activeJob=null,activeSessionId=null,latestActivity=null;DateTimeOffset? activeSince=null;
        var staged = new Dictionary<string, string>(StringComparer.Ordinal);
        var progress = new System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentQueue<string>>();
        string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GrooveSeeker", "web-settings.json");
        string rootFolder = Environment.GetEnvironmentVariable("GROOVE_ROOT") is { Length: > 0 } envRoot
            ? Path.GetFullPath(envRoot)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "GrooveSeeker");
        string musicFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        bool allowAutomaticMbidOverride = false;
        bool preserveMetadataByDefault = true;
        if (File.Exists(settingsPath))
        {
            using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (settings.RootElement.TryGetProperty("rootFolder", out var configuredRoot) && configuredRoot.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(configuredRoot.GetString())) rootFolder = Path.GetFullPath(configuredRoot.GetString()!);
            else if (settings.RootElement.TryGetProperty("downloadRoot", out var legacyRoot) && legacyRoot.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(legacyRoot.GetString())) rootFolder = Path.GetFullPath(legacyRoot.GetString()!);
            if (settings.RootElement.TryGetProperty("musicFolder", out var configuredMusic) && configuredMusic.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(configuredMusic.GetString())) musicFolder = Path.GetFullPath(configuredMusic.GetString()!);
            if (settings.RootElement.TryGetProperty("allowAutomaticMbidOverride", out var cfgMbid) && cfgMbid.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False) allowAutomaticMbidOverride = cfgMbid.GetBoolean();
            if (settings.RootElement.TryGetProperty("preserveMetadataByDefault", out var cfgMeta) && cfgMeta.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False) preserveMetadataByDefault = cfgMeta.GetBoolean();
        }
        AppLog.SetDirectory(Path.Combine(rootFolder, "logs"));
        var sessionFolders = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string SessionsRoot() => Path.Combine(rootFolder, "sessions");
        string SanitizeFolderSuffix(string? rawLabel)
        {
            if (string.IsNullOrWhiteSpace(rawLabel)) return "";
            string raw = rawLabel.Trim().TrimEnd('\\', '/');
            string leaf = raw.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? raw;
            var invalid = Path.GetInvalidFileNameChars().ToHashSet();
            string clean = new string(leaf.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\s+", " ").Trim().TrimEnd('.', ' ');
            if (clean.Length > 80) clean = clean[..80].TrimEnd('.', ' ');
            return !string.IsNullOrWhiteSpace(clean) && clean is not ("." or "..") ? " - " + clean : "";
        }
        string CreateSessionFolder(string? rawLabel)
        {
            string sessionsRoot = SessionsRoot();
            Directory.CreateDirectory(sessionsRoot);
            string suffix = SanitizeFolderSuffix(rawLabel);
            var ts = DateTime.UtcNow;
            string folder;
            while (true)
            {
                string name = ts.ToString("yyyy-MM-ddTHH-mm-ss.fffZ") + suffix;
                folder = Path.Combine(sessionsRoot, name);
                if (!Directory.Exists(folder)) break;
                ts = ts.AddMilliseconds(1);
            }
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(Path.Combine(folder, "downloads"));
            return folder;
        }
        string? FindSessionFolder(string id)
        {
            if (!Guid.TryParseExact(id, "N", out _)) return null;
            if (sessionFolders.TryGetValue(id, out var cached))
            {
                if (File.Exists(Path.Combine(cached, "session.json"))) return cached;
                sessionFolders.TryRemove(id, out _);
            }
            string sessionsRoot = SessionsRoot();
            if (!Directory.Exists(sessionsRoot)) return null;
            foreach (string dir in Directory.EnumerateDirectories(sessionsRoot))
            {
                string file = Path.Combine(dir, "session.json");
                if (!File.Exists(file)) continue;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                    if (doc.RootElement.TryGetProperty("id", out var sid) && sid.ValueKind == System.Text.Json.JsonValueKind.String && string.Equals(sid.GetString(), id, StringComparison.OrdinalIgnoreCase))
                    {
                        sessionFolders[id] = dir;
                        return dir;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
            }
            return null;
        }
        string stagingDirectory = Path.Combine(Path.GetTempPath(), "groove-seeker-" + Guid.NewGuid().ToString("N"));
        app.Lifetime.ApplicationStopped.Register(() => { try { if (Directory.Exists(stagingDirectory)) Directory.Delete(stagingDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
        string? address = null;
        app.Use(async (context, next) =>
        {
            var requestWatch = Stopwatch.StartNew();
            try
            {
            var host = context.Request.Host;
            var localIp = context.Connection.LocalIpAddress?.MapToIPv4();
            bool validHost = host.Port == 54832 && ((string.Equals(host.Host, "localhost", StringComparison.OrdinalIgnoreCase) && localIp is not null && System.Net.IPAddress.IsLoopback(localIp)) || (System.Net.IPAddress.TryParse(host.Host, out var hostIp) && hostIp.MapToIPv4().Equals(localIp)));
            if (address is null || !validHost) { context.Response.StatusCode = 403; return; }
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' blob:; media-src 'self' blob:; connect-src 'self'; form-action 'none'; base-uri 'none'; frame-ancestors 'none'";
            await next();
            }
            catch (Exception e)
            {
                AppLog.Write($"http exception method={context.Request.Method} path={context.Request.Path} error={e}");
                throw;
            }
            finally
            {
                if (!context.Request.Path.StartsWithSegments("/api/progress") || context.Response.StatusCode >= 400)
                    AppLog.Write($"http method={context.Request.Method} path={context.Request.Path} status={context.Response.StatusCode} durationMs={requestWatch.ElapsedMilliseconds}");
            }
        });
        app.MapGet("/", async context =>
        {
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("GrooveSeeker.Web.index.html") ?? throw new InvalidOperationException("UI resource missing.");
            using var reader = new StreamReader(resource);
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync((await reader.ReadToEndAsync()).Replace("__TOKEN__", token, StringComparison.Ordinal).Replace("__BUILD__", BuildTime, StringComparison.Ordinal));
        });
        app.MapGet("/sessions/{id}", async (HttpContext context,string id) =>
        {
            if(!Guid.TryParseExact(id,"N",out _)){context.Response.StatusCode=404;return;}
            using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("GrooveSeeker.Web.index.html")!;
            using var reader=new StreamReader(resource);
            context.Response.ContentType="text/html; charset=utf-8";
            await context.Response.WriteAsync((await reader.ReadToEndAsync()).Replace("__TOKEN__",token,StringComparison.Ordinal).Replace("__BUILD__", BuildTime, StringComparison.Ordinal));
        });
        app.MapGet("/{asset}", async (HttpContext context, string asset) =>
        {
            if (asset is not ("app.js" or "app.css" or "pipeline.js" or "quality.js" or "icon.svg")) { context.Response.StatusCode = 404; return; }
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("GrooveSeeker.Web." + asset)!;
            context.Response.ContentType = asset.EndsWith(".js") ? "text/javascript; charset=utf-8" : asset.EndsWith(".svg") ? "image/svg+xml" : "text/css; charset=utf-8";
            await stream.CopyToAsync(context.Response.Body);
        });
        QualityWeb.Map(app, token, SessionsRoot, FindSessionFolder, () => allowAutomaticMbidOverride);
        app.MapPost("/api/stage", async (HttpContext context, StageRequest request) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            if (request.Json is null || request.Json.Length > 64_000_000) return Results.BadRequest(new { error = "Result is too large." });
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(request.Json);
                Directory.CreateDirectory(stagingDirectory);
                string id = Guid.NewGuid().ToString("N");
                string path = Path.Combine(stagingDirectory, id + ".json");
                await File.WriteAllTextAsync(path, request.Json);
                lock (staged) staged[id] = path;
                return Results.Json(new { reference = "@result:" + id });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { AppLog.Write($"request event=handled-error error={e}"); return Results.BadRequest(new { error = e.Message }); }
        });
        app.MapGet("/api/progress/{id}", (HttpContext context, string id, int? after) =>
        {
            if (context.Request.Headers["X-Groove-Token"] != token) return Results.StatusCode(403);
            if (!progress.TryGetValue(id, out var lines)) return Results.Json(new { lines = Array.Empty<string>(), next = 0 });
            var snapshot = lines.ToArray();
            int start = Math.Clamp(after ?? 0, 0, snapshot.Length);
            return Results.Json(new { lines = snapshot.Skip(start), next = snapshot.Length });
        });
        app.MapGet("/api/browse", (HttpContext context, string? path) =>
        {
            if (context.Request.Headers["X-Groove-Token"] != token) return Results.StatusCode(403);
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return Results.Json(new { path = "", parent = (string?)null, entries = DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => new { name = d.Name, path = d.RootDirectory.FullName, directory = true }).ToArray() });
                var directory = new DirectoryInfo(Path.GetFullPath(path));
                if (!directory.Exists) return Results.BadRequest(new { error = "Folder does not exist." });
                var entries = directory.EnumerateFileSystemInfos().OrderByDescending(x => x is DirectoryInfo).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(2000).Select(x => new { name = x.Name, path = x.FullName, directory = x is DirectoryInfo }).ToArray();
                return Results.Json(new { path = directory.FullName, parent = directory.Parent?.FullName ?? "", entries });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { AppLog.Write($"request event=handled-error error={e}"); return Results.BadRequest(new { error = e.Message }); }
        });
        app.MapGet("/api/preferences", (HttpContext context) => context.Request.Headers["X-Groove-Token"] == token ? Results.Json(new { musicFolder, rootFolder, allowAutomaticMbidOverride, preserveMetadataByDefault }) : Results.StatusCode(403));
        app.MapPost("/api/client-log", (HttpContext context, ClientLogRequest request) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            if (string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > 4000) return Results.BadRequest();
            AppLog.Write($"client event=error message={request.Message}");
            return Results.NoContent();
        });
        app.MapPut("/api/preferences", async (HttpContext context, WebPreferences preferences) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            try
            {
                if (string.IsNullOrWhiteSpace(preferences.MusicFolder) || !Path.IsPathFullyQualified(preferences.MusicFolder)) return Results.BadRequest(new { error = "Enter an absolute music folder path." });
                string path = Path.GetFullPath(preferences.MusicFolder);
                string nextRootFolder = rootFolder;
                if (!string.IsNullOrWhiteSpace(preferences.RootFolder))
                {
                    if (!Path.IsPathFullyQualified(preferences.RootFolder)) return Results.BadRequest(new { error = "Enter an absolute root folder path." });
                    nextRootFolder = Path.GetFullPath(preferences.RootFolder);
                }
                var settings = File.Exists(settingsPath) ? System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(settingsPath)) as System.Text.Json.Nodes.JsonObject : new System.Text.Json.Nodes.JsonObject();
                if (settings is null) return Results.BadRequest(new { error = "Invalid existing settings." });
                settings["musicFolder"] = path;
                settings["rootFolder"] = nextRootFolder;
                settings.Remove("downloadRoot");
                if (preferences.AllowAutomaticMbidOverride.HasValue) allowAutomaticMbidOverride = preferences.AllowAutomaticMbidOverride.Value;
                if (preferences.PreserveMetadataByDefault.HasValue) preserveMetadataByDefault = preferences.PreserveMetadataByDefault.Value;
                settings["allowAutomaticMbidOverride"] = allowAutomaticMbidOverride;
                settings["preserveMetadataByDefault"] = preserveMetadataByDefault;
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
                string temp = settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { await File.WriteAllTextAsync(temp, settings.ToJsonString()); File.Move(temp, settingsPath, true); }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                musicFolder = path;
                if (!string.Equals(rootFolder, nextRootFolder, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    rootFolder = nextRootFolder;
                    sessionFolders.Clear();
                    QualityWeb.ClearCache();
                    AppLog.SetDirectory(Path.Combine(rootFolder, "logs"));
                }
                return Results.Json(new { musicFolder, rootFolder, allowAutomaticMbidOverride, preserveMetadataByDefault, available = Directory.Exists(musicFolder) });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException or System.Security.SecurityException) { AppLog.Write($"request event=handled-error error={e}"); return Results.BadRequest(new { error = e.Message }); }
        });
        app.MapPost("/api/folder", (HttpContext context, CreateFolderRequest request) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            try
            {
                string name = request.Name?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(request.Parent) || name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\') || Path.GetFileName(name) != name)
                    return Results.BadRequest(new { error = "Enter a single valid folder name." });
                string parent = Path.GetFullPath(request.Parent);
                if (!Directory.Exists(parent)) return Results.BadRequest(new { error = "The parent folder does not exist." });
                string path = Path.Combine(parent, name);
                if (Directory.Exists(path) || File.Exists(path)) return Results.Conflict(new { error = "An item with that name already exists." });
                Directory.CreateDirectory(path);
                return Results.Json(new { path });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { AppLog.Write($"request event=handled-error error={e}"); return Results.BadRequest(new { error = e.Message }); }
        });
        app.MapPost("/api/download-session", async (HttpContext context) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            try
            {
                string? rawLabel = null;
                if (context.Request.ContentLength is > 0 || context.Request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
                {
                    try
                    {
                        using var doc = await System.Text.Json.JsonDocument.ParseAsync(context.Request.Body);
                        if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("label", out var lbl) && lbl.ValueKind == System.Text.Json.JsonValueKind.String)
                            rawLabel = lbl.GetString();
                    }
                    catch (System.Text.Json.JsonException) { }
                }
                string sessionFolder = CreateSessionFolder(rawLabel);
                string downloadsPath = Path.Combine(sessionFolder, "downloads");
                return Results.Json(new { root = rootFolder, sessionFolder, path = downloadsPath });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { AppLog.Write($"request event=download-session-error error={e}"); return Results.BadRequest(new { error = $"Cannot create session folder: {e.Message}" }); }
        });
        app.MapGet("/api/sessions", (HttpContext context) =>
        {
            if (context.Request.Headers["X-Groove-Token"] != token) return Results.StatusCode(403);
            try
            {
                string sessionsRoot = SessionsRoot();
                if (!Directory.Exists(sessionsRoot)) return Results.Json(Array.Empty<object>());
                var sessions = new List<object>();
                var files = Directory.EnumerateDirectories(sessionsRoot)
                    .Select(dir => (dir, file: Path.Combine(dir, "session.json")))
                    .Where(x => File.Exists(x.file))
                    .OrderByDescending(x => File.GetLastWriteTimeUtc(x.file))
                    .Take(200);
                foreach (var (dir, file) in files)
                {
                    try
                    {
                        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                        var root = json.RootElement;
                        string? idText = root.TryGetProperty("id", out var idProp) && idProp.ValueKind == System.Text.Json.JsonValueKind.String ? idProp.GetString() : null;
                        string? labelText = root.TryGetProperty("label", out var lblProp) && lblProp.ValueKind == System.Text.Json.JsonValueKind.String ? lblProp.GetString() : Path.GetFileName(dir);
                        if (string.IsNullOrEmpty(idText) || !Guid.TryParseExact(idText, "N", out _)) continue;
                        sessionFolders[idText] = dir;
                        string? nameText = root.TryGetProperty("name", out var nmProp) && nmProp.ValueKind == System.Text.Json.JsonValueKind.String ? nmProp.GetString() : null;
                        sessions.Add(new { id = idText, label = labelText, name = nameText, updated = File.GetLastWriteTimeUtc(file), sizeBytes = SessionSize(dir) });
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException) { }
                }
                return Results.Json(sessions);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Write($"request event=handled-error error={e}"); return Results.BadRequest(new { error = e.Message }); }
        });
        app.MapGet("/api/sessions/{id}", async (HttpContext context, string id) =>
        {
            if (context.Request.Headers["X-Groove-Token"] != token) return Results.StatusCode(403);
            if (!Guid.TryParseExact(id, "N", out _)) return Results.BadRequest();
            try
            {
                string? folder = FindSessionFolder(id);
                if (folder is null) return Results.NotFound();
                string file = Path.Combine(folder, "session.json");
                return File.Exists(file) ? Results.Content(await File.ReadAllTextAsync(file), "application/json") : Results.NotFound();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Write($"request event=handled-error error={e}"); return Results.BadRequest(new { error = e.Message }); }
        });
        app.MapPut("/api/sessions/{id}", async (HttpContext context, string id, SaveSessionRequest request) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            if (!Guid.TryParseExact(id, "N", out _) || request.Json is null || request.Json.Length > 64_000_000) return Results.BadRequest(new { error = "Invalid session." });
            string? temp = null;
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(request.Json);
                if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object || !json.RootElement.TryGetProperty("label", out var label) || label.ValueKind != System.Text.Json.JsonValueKind.String) return Results.BadRequest(new { error = "Invalid session label." });
                if (!json.RootElement.TryGetProperty("id", out var sessionId) || sessionId.ValueKind != System.Text.Json.JsonValueKind.String || sessionId.GetString() != id) return Results.BadRequest(new { error = "Session ID does not match." });
                string? sessionFolder = FindSessionFolder(id);
                if (sessionFolder is null && json.RootElement.TryGetProperty("downloadPath", out var outputPath) && outputPath.ValueKind == System.Text.Json.JsonValueKind.String && outputPath.GetString() is { Length: > 0 } outputDirectory)
                {
                    string sessionsRoot = Path.GetFullPath(SessionsRoot()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string dlFolder = Path.GetFullPath(outputDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string? candidateSessionFolder = string.Equals(Path.GetFileName(dlFolder), "downloads", StringComparison.OrdinalIgnoreCase)
                        ? Path.GetDirectoryName(dlFolder)
                        : dlFolder;
                    string? parent = candidateSessionFolder is null ? null : Path.GetDirectoryName(candidateSessionFolder);
                    if (candidateSessionFolder is not null
                        && string.Equals(parent, sessionsRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                        && Directory.Exists(candidateSessionFolder)
                        && (File.GetAttributes(candidateSessionFolder) & FileAttributes.ReparsePoint) == 0)
                    {
                        string existingFile = Path.Combine(candidateSessionFolder, "session.json");
                        if (File.Exists(existingFile))
                        {
                            using var existing = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(existingFile));
                            if (!existing.RootElement.TryGetProperty("id", out var existingId) || existingId.GetString() != id)
                                return Results.Conflict(new { error = "The session folder is already owned by another session." });
                        }
                        sessionFolder = candidateSessionFolder;
                    }
                    else
                    {
                        return Results.BadRequest(new { error = "Invalid session output folder." });
                    }
                }
                sessionFolder ??= CreateSessionFolder(label.GetString());
                Directory.CreateDirectory(sessionFolder);
                temp = Path.Combine(sessionFolder, ".session-" + Guid.NewGuid().ToString("N") + ".tmp");
                await File.WriteAllTextAsync(temp, request.Json);
                File.Move(temp, Path.Combine(sessionFolder, "session.json"), true); temp = null;
                sessionFolders[id] = sessionFolder;
                return Results.Ok();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { AppLog.Write($"request event=handled-error error={e}"); return Results.BadRequest(new { error = e.Message }); }
            finally { if (temp is not null) try { File.Delete(temp); } catch (IOException) { } }
        });
        app.MapPost("/api/sessions/{id}/rename", async (HttpContext context, string id, RenameSessionRequest request) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            if (!Guid.TryParseExact(id, "N", out _)) return Results.BadRequest(new { error = "Invalid session ID." });
            string? name = request.Name?.Trim();
            if (name is { Length: > 200 }) return Results.BadRequest(new { error = "Name is too long." });
            try
            {
                string? folder = FindSessionFolder(id);
                string? file = folder is null ? null : Path.Combine(folder, "session.json");
                if (file is null || !File.Exists(file)) return Results.NotFound(new { error = "Session not found." });
                var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(file)) as System.Text.Json.Nodes.JsonObject;
                if (node is null) return Results.BadRequest(new { error = "Invalid session file." });
                if (string.IsNullOrEmpty(name)) node.Remove("name"); else node["name"] = name;
                string temp = Path.Combine(folder!, ".session-" + Guid.NewGuid().ToString("N") + ".tmp");
                await File.WriteAllTextAsync(temp, node.ToJsonString());
                File.Move(temp, file, true);
                AppLog.Write($"session event=rename id={id} name={name}");
                return Results.Json(new { ok = true });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return Results.BadRequest(new { error = e.Message }); }
        });
        app.MapDelete("/api/sessions/{id}", (HttpContext context, string id) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            if (!Guid.TryParseExact(id, "N", out _)) return Results.BadRequest(new { error = "Invalid session ID." });
            if (activeCommand is not null && string.Equals(activeSessionId, id, StringComparison.OrdinalIgnoreCase))
                return Results.Conflict(new { error = "Stop the running operation before deleting this session." });
            try
            {
                string? folder = FindSessionFolder(id);
                if (folder is null || !Directory.Exists(folder)) return Results.NotFound(new { error = "Session not found." });
                string sessionsRoot = Path.GetFullPath(SessionsRoot()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullFolder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string? parent = Path.GetDirectoryName(fullFolder);
                if (!string.Equals(parent, sessionsRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                    || (File.GetAttributes(fullFolder) & FileAttributes.ReparsePoint) != 0)
                    return Results.BadRequest(new { error = "Refusing to delete folder outside sessions root." });
                Directory.Delete(fullFolder, recursive: true);
                sessionFolders.TryRemove(id, out _);
                QualityWeb.ClearCache();
                AppLog.Write($"session-delete id={id} folder={fullFolder}");
                return Results.Ok();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { AppLog.Write($"request event=session-delete-error error={e}"); return Results.BadRequest(new { error = e.Message }); }
        });
        app.MapGet("/api/operation",(HttpContext c)=>c.Request.Headers["X-Groove-Token"]!=token?Results.StatusCode(403):Results.Json(new{running=activeCommand!=null,command=activeCommand,jobId=activeJob,sessionId=activeSessionId,started=activeSince,activity=latestActivity}));
        app.MapPost("/api/operation/{id}/stop",(HttpContext c,string id)=>
        {
            if(c.Request.Headers["X-Groove-Token"]!=token||(!string.IsNullOrEmpty(c.Request.Headers.Origin)&&c.Request.Headers.Origin!=$"{c.Request.Scheme}://{c.Request.Host.Value}"))return Results.StatusCode(403);
            if(id!=activeJob)return Results.Conflict(new{error="Operation has changed. Refresh status."});
            try{if(activeProcess is {HasExited:false})activeProcess.Kill(true);AppLog.Write($"job={id} event=user-stop");return Results.Ok();}catch(InvalidOperationException){return Results.Ok();}
        });
        app.MapPost("/api/upload-drop", async (HttpContext context) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            if (!context.Request.HasFormContentType) return Results.BadRequest(new { error = "Expected multipart form data." });
            try
            {
                var form = await context.Request.ReadFormAsync();
                if (form.Files.Count == 0) return Results.BadRequest(new { error = "No files were dropped." });
                string dropsRoot = Path.Combine(rootFolder, "drops");
                Directory.CreateDirectory(dropsRoot);
                var ts = DateTime.UtcNow;
                string dropDir;
                while (true)
                {
                    dropDir = Path.Combine(dropsRoot, ts.ToString("yyyy-MM-ddTHH-mm-ss.fffZ"));
                    if (!Directory.Exists(dropDir)) break;
                    ts = ts.AddMilliseconds(1);
                }
                Directory.CreateDirectory(dropDir);
                var invalid = Path.GetInvalidFileNameChars().ToHashSet();
                int saved = 0;
                foreach (var file in form.Files)
                {
                    string rawName = Path.GetFileName(file.FileName ?? "");
                    if (!FileTraversal.IsAudioFile(rawName)) continue;
                    string clean = new string(rawName.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
                    if (string.IsNullOrWhiteSpace(clean)) continue;
                    string dest = Path.Combine(dropDir, clean);
                    if (File.Exists(dest)) dest = Path.Combine(dropDir, $"{Path.GetFileNameWithoutExtension(clean)}-{Guid.NewGuid().ToString("N")[..6]}{Path.GetExtension(clean)}");
                    await using var outStream = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    await file.CopyToAsync(outStream);
                    saved++;
                }
                if (saved == 0) { try { Directory.Delete(dropDir, true); } catch (IOException) { } return Results.BadRequest(new { error = "No supported audio files were found in the drop." }); }
                return Results.Json(new { path = dropDir, files = saved });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { AppLog.Write($"request event=upload-drop-error error={e}"); return Results.BadRequest(new { error = e.Message }); }
        });
        app.MapPost("/api/run", async (HttpContext context, WebCommand request) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (context.Request.Headers["X-Groove-Token"] != token || (!string.IsNullOrEmpty(origin) && origin != $"{context.Request.Scheme}://{context.Request.Host.Value}")) return Results.StatusCode(403);
            var arities = new Dictionary<string, (int min, int max)> { ["scan"] = (1,2), ["merge"] = (2,50), ["merge-dedupe"] = (2,50), ["enrich-deezer"] = (2,2), ["search"] = (1,1), ["search-file"] = (1,1), ["search-batch"] = (2,3), ["search-fetch-batch"] = (4,7), ["search-jamendo"] = (2,2), ["search-monochrome"] = (3,4), ["download-monochrome"] = (3,3), ["search-monochrome-batch"] = (3,3), ["fetch-monochrome-batch"] = (2,2), ["search-hifi"] = (2,2), ["search-hifi-batch"] = (3,3), ["resolve-hifi"] = (2,2), ["resolve-hifi-batch"] = (4,4), ["download-hifi"] = (2,2), ["fetch-hifi-batch"] = (2,2), ["download-jamendo"] = (3,3), ["download"] = (3,3), ["download-batch"] = (4,4), ["fetch-batch"] = (2,4), ["verify-batch"] = (1,2), ["import-mb"] = (1,50), ["import-isrc"] = (1,50), ["import-spotify-isrc"] = (1,50), ["lookup-links"] = (1,1), ["lookup-acoustid"] = (1,2), ["import-spotify"] = (1,1), ["import-youtube"] = (1,1), ["review"] = (4,4), ["compare"] = (2,2), ["spectrum"] = (1,1), ["archive"] = (2,3) };
            if (request.Arguments is null || !arities.TryGetValue(request.Command ?? "", out var count) || request.Arguments.Length < count.min || request.Arguments.Length > count.max || request.Arguments.Any(x => x is null || x.Length > 4096)) return Results.BadRequest(new { error = "Invalid command or arguments." });
            if (!await gate.WaitAsync(0)) return Results.Conflict(new { error = "Another operation is running." });
            string jobId = context.Request.Headers["X-Groove-Job"].ToString();
            var messages = new System.Collections.Concurrent.ConcurrentQueue<string>();
            if (Guid.TryParseExact(jobId, "N", out _)) progress[jobId] = messages;
            if(!Guid.TryParseExact(jobId,"N",out _))jobId=Guid.NewGuid().ToString("N");
            activeSessionId=context.Request.Headers["X-Groove-Session"].ToString();activeJob=jobId;activeCommand=request.Command;activeSince=DateTimeOffset.Now;latestActivity="Starting…";
            var operationWatch = Stopwatch.StartNew();
            AppLog.Write($"job={jobId} command={request.Command} event=start argumentCount={request.Arguments.Length}");
            try
            {
                var processInfo = ChildProcess.Create();
                processInfo.ArgumentList.Add(request.Command!);
                foreach (var arg in request.Arguments)
                {
                    if (arg.StartsWith("@result:", StringComparison.Ordinal))
                    {
                        lock (staged)
                        {
                            if (!staged.TryGetValue(arg[8..], out var path)) return Results.BadRequest(new { error = "This result is no longer available. Open it again from history." });
                            processInfo.ArgumentList.Add(path);
                        }
                    }
                    else processInfo.ArgumentList.Add(arg);
                }
                using var process = Process.Start(processInfo) ?? throw new InvalidOperationException("Could not start operation.");
                activeProcess=process;
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = Task.Run(async () =>
                {
                    var all = new System.Text.StringBuilder();
                    string? line;
                    while ((line = await process.StandardError.ReadLineAsync()) is not null)
                    {
                        if(!line.StartsWith("GROOVE_RESULT:")&&!line.StartsWith("GROOVE_ATTEMPT:"))latestActivity=line;
                        all.AppendLine(line);
                        messages.Enqueue(line); // Keep the full job stream: dropping later events freezes long-running UIs.
                        AppLog.Progress(jobId, line);
                    }
                    return all.ToString();
                });
                using var deadline = request.Command is "search-batch" or "search-fetch-batch" or "fetch-batch" or "fetch-hifi-batch" or "fetch-monochrome-batch" or "verify-batch" or "scan" ? new CancellationTokenSource() : new CancellationTokenSource(TimeSpan.FromMinutes(20));
                try { await process.WaitForExitAsync(deadline.Token); }
                catch (OperationCanceledException) { AppLog.Write($"job={jobId} command={request.Command} event=timeout durationMs={operationWatch.ElapsedMilliseconds}"); process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); return Results.Json(new { exitCode = -1, output = "", error = "Operation timed out." }); }
                var output = await stdout;
                var error = await stderr;
                AppLog.Write($"job={jobId} command={request.Command} event=exit exitCode={process.ExitCode} durationMs={operationWatch.ElapsedMilliseconds} outputChars={output.Length} errorChars={error.Length}");
                if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(request.OutputPath))
                {
                    try
                    {
                        using var file = new FileStream(Path.GetFullPath(request.OutputPath), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        using var writer = new StreamWriter(file, new System.Text.UTF8Encoding(false));
                        await writer.WriteAsync(output);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                    { AppLog.Write($"job={jobId} event=save-failed error={e}"); return Results.Json(new { exitCode = -1, output, error = $"Operation succeeded but saving output failed: {e.Message}" }); }
                }
                return Results.Json(new { exitCode = process.ExitCode, output, error });
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { AppLog.Write($"job={jobId} command={request.Command} event=exception error={e}"); return Results.Json(new { exitCode = -1, output = "", error = e.Message }); }
            finally { activeProcess=null;activeCommand=null;activeJob=null;activeSessionId=null;activeSince=null;gate.Release(); if (!string.IsNullOrEmpty(jobId)) _ = Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ => progress.TryRemove(jobId, out var ignored)); }
        });
        await app.StartAsync();
        address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        AppLog.Write($"server event=start process={Environment.ProcessId} address={address}");
        Console.WriteLine($"Groove Seeker is available at {address}/ (press Ctrl+C to stop)");
        await app.WaitForShutdownAsync();
        return 0;
    }
}
sealed record RenameSessionRequest(string? Name);
