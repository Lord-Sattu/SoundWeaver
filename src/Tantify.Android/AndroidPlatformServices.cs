#if ANDROID
using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using Tantify.Core.Models;
using Tantify.Core.Services.LocalLibrary;
using Tantify.Core.Utilities;
using Tantify.UI.Services;

namespace Tantify.Android;

public sealed class AndroidPlatformServices : IPlatformServices
{
    public const int FolderPickerRequestCode = 2001;
    public const string SystemPickerUnavailableSentinel = "__SYSTEM_PICKER_UNAVAILABLE__";
    private readonly Activity _activity;
    private TaskCompletionSource<string?>? _pendingFolderPick;

    public AndroidPlatformServices(Activity activity)
    {
        _activity = activity;
        try
        {
            if (Avalonia.Application.Current?.PlatformSettings is { } ps)
                ps.ColorValuesChanged += (_, _) => SystemAccentChanged?.Invoke(GetSystemAccentHex());
        }
        catch { }
    }

    public bool IsDesktop => false;
    public event Action<string?>? SystemAccentChanged;

    public void NotifySystemAccentChanged()
        => SystemAccentChanged?.Invoke(GetSystemAccentHex());

    public string? GetSystemAccentHex()
    {
        try
        {
            // Android 12+ Material You dynamic wallpaper accent
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                try
                {
                    int colorInt = _activity.GetColor(global::Android.Resource.Color.SystemAccent1500);
                    var r = global::Android.Graphics.Color.GetRedComponent(colorInt);
                    var g = global::Android.Graphics.Color.GetGreenComponent(colorInt);
                    var b = global::Android.Graphics.Color.GetBlueComponent(colorInt);
                    return $"#{r:X2}{g:X2}{b:X2}";
                }
                catch { }
            }

            // Fallback to Android theme colorAccent
            var tv = new global::Android.Util.TypedValue();
            if (_activity.Theme?.ResolveAttribute(global::Android.Resource.Attribute.ColorAccent, tv, true) == true &&
                tv.Type >= global::Android.Util.DataType.FirstColorInt &&
                tv.Type <= global::Android.Util.DataType.LastColorInt)
            {
                var r = global::Android.Graphics.Color.GetRedComponent(tv.Data);
                var g = global::Android.Graphics.Color.GetGreenComponent(tv.Data);
                var b = global::Android.Graphics.Color.GetBlueComponent(tv.Data);
                return $"#{r:X2}{g:X2}{b:X2}";
            }

            var accent = Avalonia.Application.Current?.PlatformSettings?.GetColorValues().AccentColor1;
            if (accent is { A: > 0 } c)
                return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch { }
        return null;
    }

    public Task<string?> PickFolderAsync(string title)
    {
        var existing = Interlocked.Exchange(ref _pendingFolderPick, null);
        existing?.TrySetResult(null);

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingFolderPick = tcs;

        _activity.RunOnUiThread(() =>
        {
            try
            {
                var intent = new Intent(Intent.ActionOpenDocumentTree);
                intent.AddFlags(
                    ActivityFlags.GrantReadUriPermission |
                    ActivityFlags.GrantWriteUriPermission |
                    ActivityFlags.GrantPersistableUriPermission |
                    ActivityFlags.GrantPrefixUriPermission);

                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                {
                    try
                    {
                        intent.PutExtra(DocumentsContract.ExtraInitialUri,
                            global::Android.Net.Uri.Parse("content://com.android.externalstorage.documents/document/primary:Music"));
                    }
                    catch { }
                }

                // Do NOT wrap ACTION_OPEN_DOCUMENT_TREE in Intent.CreateChooser (breaks on ColorOS / Realme UI / Android 11+).
                if (_activity.PackageManager is { } pm && intent.ResolveActivity(pm) is not null)
                {
                    _activity.StartActivityForResult(intent, FolderPickerRequestCode);
                }
                else
                {
                    _pendingFolderPick = null;
                    tcs.TrySetResult(SystemPickerUnavailableSentinel);
                }
            }
            catch
            {
                _pendingFolderPick = null;
                tcs.TrySetResult(SystemPickerUnavailableSentinel);
            }
        });

        return tcs.Task;
    }

    public void HandleActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        if (requestCode != FolderPickerRequestCode) return;

        var tcs = Interlocked.Exchange(ref _pendingFolderPick, null);
        if (tcs is null) return;

        if (resultCode != Result.Ok || data?.Data is not { } treeUri)
        {
            tcs.TrySetResult(null);
            return;
        }

        try
        {
            try
            {
                _activity.ContentResolver?.TakePersistableUriPermission(
                    treeUri,
                    ActivityFlags.GrantReadUriPermission);
            }
            catch { }

            var resolved = ResolveTreeUriToFilePath(treeUri);
            tcs.TrySetResult(resolved ?? SystemPickerUnavailableSentinel);
        }
        catch
        {
            tcs.TrySetResult(SystemPickerUnavailableSentinel);
        }
    }

    private static string? ResolveTreeUriToFilePath(global::Android.Net.Uri uri)
    {
        if (string.Equals(uri.Scheme, "file", StringComparison.OrdinalIgnoreCase))
            return uri.Path;

        string? docId = null;
        try { docId = DocumentsContract.GetTreeDocumentId(uri); } catch { }
        if (string.IsNullOrWhiteSpace(docId))
        {
            try { docId = DocumentsContract.GetDocumentId(uri); } catch { }
        }
        if (string.IsNullOrWhiteSpace(docId))
            return null;

        var externalBase = global::Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath ?? "/storage/emulated/0";

        if (docId.Equals("downloads", StringComparison.OrdinalIgnoreCase))
        {
            var dl = Path.Combine(externalBase, "Download");
            return Directory.Exists(dl) ? dl : null;
        }

        if (docId.StartsWith("raw:", StringComparison.OrdinalIgnoreCase))
        {
            var rawPath = docId["raw:".Length..];
            return Directory.Exists(rawPath) ? rawPath : null;
        }

        if (docId.StartsWith("/", StringComparison.Ordinal))
            return Directory.Exists(docId) ? docId : null;

        var colonIdx = docId.IndexOf(':');
        if (colonIdx < 0)
            return null;

        var volume = docId[..colonIdx];
        var relPath = docId[(colonIdx + 1)..].TrimStart('/');

        string basePath;
        if (string.Equals(volume, "primary", StringComparison.OrdinalIgnoreCase))
        {
            basePath = externalBase;
        }
        else if (string.Equals(volume, "home", StringComparison.OrdinalIgnoreCase))
        {
            basePath = Path.Combine(externalBase, "Documents");
        }
        else
        {
            basePath = $"/storage/{volume}";
        }

        var fullPath = string.IsNullOrEmpty(relPath) ? basePath : Path.Combine(basePath, relPath);
        return Directory.Exists(fullPath) ? fullPath : null;
    }

    public async Task<string?> SaveDownloadToSharedFolderAsync(string tempFilePath, TantifyTrack track, string extension)
    {
        if (!File.Exists(tempFilePath)) return null;

        var rawExt = string.IsNullOrWhiteSpace(extension) ? "m4a" : extension.TrimStart('.').ToLowerInvariant();
        var ext = rawExt switch
        {
            "mp4" => "m4a",
            "webm" => "opus",
            _ => rawExt
        };
        var fileName = $"{Formatters.SanitizeFilename(track.ArtistDisplay)} - {Formatters.SanitizeFilename(track.Title)}.{ext}";
        var mimeType = ext switch
        {
            "mp3" => "audio/mpeg",
            "flac" => "audio/flac",
            "ogg" => "audio/ogg",
            "opus" => "audio/opus",
            "aac" => "audio/aac",
            "wav" => "audio/wav",
            _ => "audio/mp4"
        };

        return await Task.Run(() =>
        {
            try
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(29))
                {
                    var resolver = _activity.ContentResolver;
                    if (resolver is null) return null;

                    var saved = TryInsertViaMediaStore(
                        resolver,
                        MediaStore.Audio.Media.ExternalContentUri,
                        tempFilePath,
                        fileName,
                        mimeType,
                        track,
                        "Music/SoundWeaver",
                        isAudioTable: true);

                    if (!string.IsNullOrWhiteSpace(saved))
                        return saved;

                    return TryInsertViaMediaStore(
                        resolver,
                        MediaStore.Downloads.ExternalContentUri,
                        tempFilePath,
                        fileName,
                        mimeType,
                        track,
                        "Download/SoundWeaver",
                        isAudioTable: false);
                }
                else
                {
                    var extDir = global::Android.OS.Environment.GetExternalStoragePublicDirectory(global::Android.OS.Environment.DirectoryMusic)?.AbsolutePath
                        ?? "/storage/emulated/0/Music";
                    var targetDir = Path.Combine(extDir, "SoundWeaver");
                    Directory.CreateDirectory(targetDir);
                    var destPath = Path.Combine(targetDir, fileName);
                    if (File.Exists(destPath)) File.Delete(destPath);
                    File.Move(tempFilePath, destPath);
                    return destPath;
                }
            }
            catch
            {
                return null;
            }
        });
    }

    private static string? TryInsertViaMediaStore(
        ContentResolver resolver,
        global::Android.Net.Uri? collectionUri,
        string tempFilePath,
        string fileName,
        string mimeType,
        TantifyTrack track,
        string relativePath,
        bool isAudioTable)
    {
        if (collectionUri is null) return null;
        try
        {
            var values = new ContentValues();
            values.Put("_display_name", fileName);
            values.Put("mime_type", mimeType);
            values.Put("relative_path", relativePath);
            values.Put("is_pending", 1);

            if (isAudioTable)
            {
                values.Put("title", string.IsNullOrWhiteSpace(track.Title) ? Path.GetFileNameWithoutExtension(fileName) : track.Title);
                values.Put("artist", string.IsNullOrWhiteSpace(track.ArtistDisplay) ? "SoundWeaver" : track.ArtistDisplay);
                values.Put("album", track.Album?.Title ?? "SoundWeaver Downloads");
                if (track.Duration > TimeSpan.Zero)
                    values.Put("duration", (long)track.Duration.TotalMilliseconds);
                values.Put("is_music", 1);
            }

            var insertedUri = resolver.Insert(collectionUri, values);
            if (insertedUri is null) return null;

            try
            {
                using var destStream = resolver.OpenOutputStream(insertedUri);
                if (destStream is null)
                {
                    resolver.Delete(insertedUri, null, null);
                    return null;
                }
                using var srcStream = File.OpenRead(tempFilePath);
                srcStream.CopyTo(destStream);
            }
            catch
            {
                try { resolver.Delete(insertedUri, null, null); } catch { }
                return null;
            }

            var finalize = new ContentValues();
            finalize.Put("is_pending", 0);
            resolver.Update(insertedUri, finalize, null, null);

            string? resolvedPath = null;
            using (var cursor = resolver.Query(insertedUri, ["_data"], null, null, null))
            {
                if (cursor is not null && cursor.MoveToFirst())
                {
                    var idx = cursor.GetColumnIndex("_data");
                    if (idx >= 0) resolvedPath = cursor.GetString(idx);
                }
            }

            if (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
                return resolvedPath;

            return insertedUri.ToString();
        }
        catch
        {
            return null;
        }
    }

    public Task<IReadOnlyList<TantifyTrack>> DiscoverSharedDownloadsAsync()
    {
        return Task.Run<IReadOnlyList<TantifyTrack>>(() =>
        {
            var results = new List<TantifyTrack>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Query MediaStore for anything inside Music/SoundWeaver or legacy Music/TantiTunes
            try
            {
                var resolver = _activity.ContentResolver;
                var externalUri = MediaStore.Audio.Media.ExternalContentUri;
                if (resolver is not null && externalUri is not null)
                {
                    string[] projection = OperatingSystem.IsAndroidVersionAtLeast(29)
                        ? ["_id", "_display_name", "title", "artist", "album", "duration", "_data", "relative_path"]
                        : ["_id", "_display_name", "title", "artist", "album", "duration", "_data"];

                    string? selection = OperatingSystem.IsAndroidVersionAtLeast(29)
                        ? "relative_path LIKE ? OR relative_path LIKE ? OR _data LIKE ? OR _data LIKE ?"
                        : "_data LIKE ? OR _data LIKE ?";
                    string[] args = OperatingSystem.IsAndroidVersionAtLeast(29)
                        ? ["%Music/SoundWeaver%", "%Music/TantiTunes%", "%/Music/SoundWeaver/%", "%/Music/TantiTunes/%"]
                        : ["%/Music/SoundWeaver/%", "%/Music/TantiTunes/%"];

                    using var cursor = resolver.Query(externalUri, projection, selection, args, "date_added DESC");
                    if (cursor is not null)
                    {
                        var idCol = cursor.GetColumnIndex("_id");
                        var nameCol = cursor.GetColumnIndex("_display_name");
                        var titleCol = cursor.GetColumnIndex("title");
                        var artistCol = cursor.GetColumnIndex("artist");
                        var albumCol = cursor.GetColumnIndex("album");
                        var durCol = cursor.GetColumnIndex("duration");
                        var dataCol = cursor.GetColumnIndex("_data");

                        while (cursor.MoveToNext())
                        {
                            var mediaId = idCol >= 0 ? cursor.GetLong(idCol) : 0;
                            var filePath = dataCol >= 0 ? cursor.GetString(dataCol) : null;
                            var playUri = (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
                                ? filePath
                                : ContentUris.WithAppendedId(externalUri, mediaId).ToString();

                            if (string.IsNullOrWhiteSpace(playUri) || !seenPaths.Add(playUri))
                                continue;

                            var rawTitle = titleCol >= 0 ? cursor.GetString(titleCol) : null;
                            var displayName = nameCol >= 0 ? cursor.GetString(nameCol) : null;
                            var title = !string.IsNullOrWhiteSpace(rawTitle)
                                ? rawTitle.Trim()
                                : Path.GetFileNameWithoutExtension(displayName ?? filePath ?? "Downloaded Track");

                            var artist = artistCol >= 0 ? cursor.GetString(artistCol) : null;
                            if (string.IsNullOrWhiteSpace(artist) || artist.Equals("<unknown>", StringComparison.OrdinalIgnoreCase))
                                artist = "SoundWeaver";

                            var album = albumCol >= 0 ? cursor.GetString(albumCol) : null;
                            if (string.IsNullOrWhiteSpace(album)) album = "SoundWeaver Downloads";

                            var durMs = durCol >= 0 ? cursor.GetLong(durCol) : 0;

                            results.Add(new TantifyTrack
                            {
                                Id = $"dl-shared-{Math.Abs(playUri.GetHashCode(StringComparison.OrdinalIgnoreCase))}",
                                Title = title,
                                Artists = [new ArtistSummary($"dl-ar-{Math.Abs(artist.GetHashCode())}", artist.Trim())],
                                Album = new AlbumSummary($"dl-al-{Math.Abs(album.GetHashCode())}", album.Trim(), artist.Trim()),
                                Duration = durMs > 0 ? TimeSpan.FromMilliseconds(durMs) : TimeSpan.Zero,
                                LocalPath = playUri,
                                SourceKind = TrackSourceKind.Downloaded,
                                MetadataPluginId = "shared-downloads"
                            });
                        }
                    }
                }
            }
            catch { }

            // 2. Also scan direct /storage/emulated/0/Music/SoundWeaver and legacy /Music/TantiTunes if readable
            try
            {
                foreach (var directDir in new[] { "/storage/emulated/0/Music/SoundWeaver", "/storage/emulated/0/Music/TantiTunes" })
                {
                    if (!Directory.Exists(directDir)) continue;
                    var scanner = new LocalLibraryService();
                    var scanned = scanner.ScanFoldersAsync([directDir], minDurationSeconds: 0, minSizeKb: 10).GetAwaiter().GetResult();
                    foreach (var t in scanned)
                    {
                        if (!string.IsNullOrWhiteSpace(t.LocalPath) && seenPaths.Add(t.LocalPath))
                        {
                            results.Add(t with
                            {
                                Id = $"dl-shared-{Math.Abs(t.LocalPath.GetHashCode(StringComparison.OrdinalIgnoreCase))}",
                                SourceKind = TrackSourceKind.Downloaded
                            });
                        }
                    }
                }
            }
            catch { }

            return results;
        });
    }

    public Task ShareTrackAsync(TantifyTrack track)
    {
        var tcs = new TaskCompletionSource();
        _activity.RunOnUiThread(() =>
        {
            try
            {
                var shareText = $"🎵 {track.Title} — {track.ArtistDisplay}\nListen on SoundWeaver";
                if (track.Id.StartsWith("yt_", StringComparison.OrdinalIgnoreCase))
                {
                    shareText = $"🎵 {track.Title} — {track.ArtistDisplay}\nhttps://youtu.be/{track.Id[3..]}";
                }
                else if (!string.IsNullOrWhiteSpace(track.ExternalAudioId) &&
                         track.ExternalAudioId.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    shareText = $"🎵 {track.Title} — {track.ArtistDisplay}\n{track.ExternalAudioId}";
                }

                var sendIntent = new Intent(Intent.ActionSend);
                sendIntent.PutExtra(Intent.ExtraSubject, track.Title);
                sendIntent.PutExtra(Intent.ExtraText, shareText);

                if (!string.IsNullOrWhiteSpace(track.LocalPath) &&
                    track.LocalPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                {
                    sendIntent.SetType("audio/*");
                    sendIntent.PutExtra(Intent.ExtraStream, global::Android.Net.Uri.Parse(track.LocalPath));
                    sendIntent.AddFlags(ActivityFlags.GrantReadUriPermission);
                }
                else
                {
                    sendIntent.SetType("text/plain");
                }

                var chooser = Intent.CreateChooser(sendIntent, $"Share \"{track.Title}\"");
                chooser?.AddFlags(ActivityFlags.NewTask);
                _activity.StartActivity(chooser);
            }
            catch { }
            finally { tcs.TrySetResult(); }
        });
        return tcs.Task;
    }

    public Task<bool> DeleteLocalAudioFileAsync(string? pathOrUri)
    {
        return Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(pathOrUri)) return false;
            var deleted = false;
            try
            {
                if (pathOrUri.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                {
                    var count = _activity.ContentResolver?.Delete(global::Android.Net.Uri.Parse(pathOrUri)!, null, null) ?? 0;
                    deleted = count > 0;
                }
                else if (File.Exists(pathOrUri))
                {
                    File.Delete(pathOrUri);
                    deleted = !File.Exists(pathOrUri);

                    // Keep MediaStore index clean as well
                    try
                    {
                        var externalUri = MediaStore.Audio.Media.ExternalContentUri;
                        if (externalUri is not null)
                        {
                            _activity.ContentResolver?.Delete(externalUri, "_data = ?", [pathOrUri]);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return deleted;
        });
    }

    public void ApplyAppIconPreset(AppIconPreset preset)
    {
        try
        {
            var pm = _activity.PackageManager;
            var pkg = _activity.PackageName;
            if (pm is null || string.IsNullOrWhiteSpace(pkg)) return;

            var targetAlias = preset switch
            {
                AppIconPreset.Circle => "com.tantitunes.app.LauncherCircle",
                AppIconPreset.Square => "com.tantitunes.app.LauncherSquare",
                AppIconPreset.RoundedSquare => "com.tantitunes.app.LauncherRounded",
                _ => "com.tantitunes.app.LauncherAdaptive"
            };

            string[] aliases =
            [
                "com.tantitunes.app.LauncherAdaptive",
                "com.tantitunes.app.LauncherCircle",
                "com.tantitunes.app.LauncherSquare",
                "com.tantitunes.app.LauncherRounded"
            ];

            // Enable target alias first so there is always an active LAUNCHER component
            pm.SetComponentEnabledSetting(
                new ComponentName(pkg, targetAlias),
                global::Android.Content.PM.ComponentEnabledState.Enabled,
                global::Android.Content.PM.ComponentEnableOption.DontKillApp);

            foreach (var alias in aliases)
            {
                if (alias == targetAlias) continue;
                pm.SetComponentEnabledSetting(
                    new ComponentName(pkg, alias),
                    global::Android.Content.PM.ComponentEnabledState.Disabled,
                    global::Android.Content.PM.ComponentEnableOption.DontKillApp);
            }
        }
        catch { }
    }

    public void SetMiniPlayerMode(bool enabled) { }
    public void MinimizeWindow() { }
    public void ToggleMaximizeWindow() { }
    public void CloseWindow() => _activity.Finish();
}
#endif
