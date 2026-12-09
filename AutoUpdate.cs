using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MonkeModManager;

public class ReleaseInfo
{
    public DateTime Checked { get; set; }
    public string Tag { get; set; } = "";
    public List<string> Files { get; set; } = new();
}

public class InstalledMod
{
    public string Url { get; set; } = "";
    public string File { get; set; } = "";
}

public partial class MainWindow
{
    private static T LoadJson<T>(string name) where T : new()
    {
        try
        {
            var path = Path.Combine(DataFolder, name);
            return File.Exists(path) ? JsonConvert.DeserializeObject<T>(File.ReadAllText(path)) ?? new T() : new T();
        }
        catch
        {
            return new T();
        }
    }

    private static void SaveJson(string name, object value)
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(Path.Combine(DataFolder, name), JsonConvert.SerializeObject(value, Formatting.Indented));
    }

    // GitHub only allows a few checks an hour, so answers are remembered for an hour
    private async Task<ReleaseInfo?> LatestRelease(string repo, Dictionary<string, ReleaseInfo> cache)
    {
        if (cache.TryGetValue(repo, out var saved) && DateTime.UtcNow - saved.Checked < TimeSpan.FromHours(1))
            return saved;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{repo}/releases/latest");
            request.Headers.Add("User-Agent", "WastedModManager");
            var response = await httpClient.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var json = JObject.Parse(await response.Content.ReadAsStringAsync());

            var info = new ReleaseInfo { Checked = DateTime.UtcNow, Tag = (string?)json["tag_name"] ?? "" };
            foreach (var asset in (JArray)json["assets"]!)
                info.Files.Add((string)asset["browser_download_url"]!);
            cache[repo] = info;
            return info;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Update check failed for {repo}: {ex.Message}");
            return saved;
        }
    }

    private static string FileOf(string url) => Path.GetFileName(new Uri(url).LocalPath);

    private async Task UseLatestReleases(List<Mod> mods)
    {
        var cache = LoadJson<Dictionary<string, ReleaseInfo>>("releases.json");
        var installed = LoadJson<Dictionary<string, InstalledMod>>("installed.json");
        var gameRunning = Process.GetProcessesByName("Gorilla Tag").Length > 0;

        foreach (var mod in mods)
        {
            try
            {
                if (!Uri.TryCreate(mod.DownloadUrl, UriKind.Absolute, out var uri) || uri.Host != "github.com")
                    continue;
                var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3 || parts[2] != "releases") continue;

                var release = await LatestRelease($"{parts[0]}/{parts[1]}", cache);
                if (release == null) continue;

                // pick the same file as before, or the only one of the same type
                var listed = FileOf(mod.DownloadUrl);
                var sameType = release.Files
                    .Where(f => Path.GetExtension(FileOf(f)).Equals(Path.GetExtension(listed), StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var latest = sameType.FirstOrDefault(f => FileOf(f).Equals(listed, StringComparison.OrdinalIgnoreCase))
                             ?? (sameType.Count == 1 ? sameType[0] : null);
                if (latest == null) continue;

                mod.DownloadUrl = latest;
                mod.Version = release.Tag.TrimStart('v', 'V');

                // update the copy on this PC (single .dll mods only)
                if (gameRunning || !latest.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                var folder = Path.Combine(gamePath,
                    string.IsNullOrEmpty(mod.InstallLocation) ? "BepInEx/plugins" : mod.InstallLocation);
                installed.TryGetValue(mod.Name, out var record);

                var current = new[] { record?.File, FileOf(latest), listed }
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Select(n => Path.Combine(folder, n!))
                    .FirstOrDefault(File.Exists);
                if (current == null || record?.Url == latest) continue;

                MessageBox0.Text = $"Updating {mod.Name}...";
                var bytes = await httpClient.GetByteArrayAsync(latest);
                var target = Path.Combine(folder, FileOf(latest));
                await File.WriteAllBytesAsync(target, bytes);
                if (!current.Equals(target, StringComparison.OrdinalIgnoreCase))
                    File.Delete(current);
                installed[mod.Name] = new InstalledMod { Url = latest, File = FileOf(latest) };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Could not update {mod.Name}: {ex.Message}");
            }
        }

        SaveJson("releases.json", cache);
        SaveJson("installed.json", installed);
        MessageBox0.Text = "Mods are up to date.";
    }

    private async void CheckNow_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        CheckNowButton.IsEnabled = false;
        try
        {
            MessageBox0.Text = "Checking for updates...";
            var remembered = Path.Combine(DataFolder, "releases.json");
            if (File.Exists(remembered)) File.Delete(remembered); // forget the 1 hour wait

            modBorders.Clear();
            ModControls.Clear();
            await LoadModsFromTheNewGitHubRepoAsync(); // reloads the list and installs newer versions

            if (Process.GetProcessesByName("Gorilla Tag").Length > 0)
                MessageBox0.Text = "Checked. Close Gorilla Tag so installed mods can update.";
        }
        catch (Exception ex)
        {
            await ShowErrorMessage($"Update check failed: {ex.Message}");
        }
        finally
        {
            CheckNowButton.IsEnabled = true;
        }
    }
}
