using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MonkeModManager;

public partial class MainWindow
{
    private const string AdminDiscordId = "1136367935561158848";
    private const string ModsApi =
        "https://api.github.com/repos/AmiTheRealDoom/MODFETCHERGTAG/contents/mods.json";

    private JToken? adminRoot;
    private string? adminSha;
    private bool deleteArmed;

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        // signing in or out shows/hides the Sign In button, so follow that
        SignInButton.PropertyChanged += (_, args) =>
        {
            if (args.Property == Avalonia.Visual.IsVisibleProperty) UpdateAdminTab();
        };
        AdminTab.PropertyChanged += (_, args) =>
        {
            if (args.Property == Avalonia.Controls.TabItem.IsSelectedProperty) UpdateAdminTab();
        };
        UpdateAdminTab();
    }

    private void UpdateAdminTab()
    {
        AdminTab.IsVisible = userData.DiscordId == AdminDiscordId;
        if (!AdminTab.IsVisible) TokenBox.Text = "";
        else if (string.IsNullOrEmpty(TokenBox.Text))
        {
            TokenBox.Text = SavedToken();
            AdminStatus.Text = File.Exists(TokenPath)
                ? (TokenBox.Text!.Length > 0 ? "Saved token loaded." : "A token file exists but could not be read. Paste your token again.")
                : "No saved token yet. Paste it and click Load List.";
        }
    }

    // Windows encrypts this so only your Windows account can read it back
    private static string TokenPath => Path.Combine(DataFolder, "github.token");

    private static string SavedToken()
    {
        try
        {
            if (!File.Exists(TokenPath)) return "";
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                File.ReadAllBytes(TokenPath), null, DataProtectionScope.CurrentUser));
        }
        catch
        {
            return "";
        }
    }

    private void SaveToken()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllBytes(TokenPath, ProtectedData.Protect(
            Encoding.UTF8.GetBytes(TokenBox.Text!.Trim()), null, DataProtectionScope.CurrentUser));
    }

    private JArray AdminMods()
    {
        if (adminRoot is JArray array) return array;
        return adminRoot?["mods"] as JArray ?? adminRoot?["Mods"] as JArray
            ?? throw new Exception("mods.json doesn't contain a mod list.");
    }

    // mods.json can spell a field in different ways, so reuse whatever is there
    private static string Read(JToken mod, params string[] keys) =>
        keys.Select(k => (string?)mod[k]).FirstOrDefault(v => v != null) ?? "";

    private static void Write(JObject mod, string value, params string[] keys)
    {
        var found = keys.Where(k => mod[k] != null).ToList();
        if (found.Count == 0) found.Add(keys[0]);
        foreach (var key in found) mod[key] = value;
    }

    private static readonly string[] IncludeKeys = { "Dependencies", "dependencies", "Includes", "includes" };

    private static List<string> ReadIncludes(JToken mod) =>
        IncludeKeys.Select(k => mod[k]).OfType<JArray>().FirstOrDefault()
            ?.Select(t => (string?)t ?? "").Where(n => n.Length > 0).ToList() ?? new List<string>();

    private static string ModName(JToken mod) => Read(mod, "ModName", "Name", "name");

    private HttpRequestMessage GitHubRequest(HttpMethod method, string url)
    {
        // box empty? use the saved token instead
        if (string.IsNullOrWhiteSpace(TokenBox.Text)) TokenBox.Text = SavedToken();
        if (string.IsNullOrWhiteSpace(TokenBox.Text))
            throw new Exception("Paste your GitHub token first.");
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Authorization", $"Bearer {TokenBox.Text.Trim()}");
        request.Headers.Add("User-Agent", "WastedModManager");
        request.Headers.Add("Accept", "application/vnd.github+json");
        return request;
    }

    private async Task LoadAdminList()
    {
        using var request = GitHubRequest(HttpMethod.Get, ModsApi + "?ref=main");
        var response = await httpClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
        SaveToken(); // it worked, so remember it
        MessageBox0.Text = "Token saved on this PC.";
        var file = JObject.Parse(await response.Content.ReadAsStringAsync());

        var bytes = Convert.FromBase64String((string)file["content"]!);
        adminRoot = JToken.Parse(Encoding.UTF8.GetString(bytes).TrimStart('﻿'));
        adminSha = (string?)file["sha"];

        var names = new List<string> { "+ New mod" };
        names.AddRange(AdminMods().Select(ModName));
        AdminModBox.ItemsSource = names;
        AdminModBox.SelectedIndex = 0;
    }

    private async Task Publish(string message)
    {
        var body = new Dictionary<string, string>
        {
            ["message"] = message,
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(adminRoot!.ToString(Formatting.Indented))),
            ["sha"] = adminSha!,
            ["branch"] = "main"
        };
        using var request = GitHubRequest(HttpMethod.Put, ModsApi);
        request.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
        var response = await httpClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private async Task RunAdmin(Func<Task> action)
    {
        if (userData.DiscordId != AdminDiscordId) return;
        AdminPanel.IsEnabled = false;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            await ShowErrorMessage($"Admin: {ex.Message}");
        }
        finally
        {
            AdminPanel.IsEnabled = true;
        }
    }

    private async void AdminLoad_OnClick(object? sender, RoutedEventArgs e) => await RunAdmin(async () =>
    {
        await LoadAdminList();
        AdminStatus.Text = "List loaded. Token saved on this PC.";
    });

    private void AdminModBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        deleteArmed = false;
        AdminDelete.Content = "Delete";
        var index = AdminModBox.SelectedIndex - 1; // 0 is "+ New mod"
        var mod = adminRoot != null && index >= 0 ? AdminMods()[index] : new JObject();
        AdminName.Text = ModName(mod);
        AdminUrl.Text = Read(mod, "URL", "Url", "download_url", "DownloadUrl");
        AdminVersion.Text = Read(mod, "Version", "version");
        AdminAuthor.Text = Read(mod, "Author", "author");
        AdminGroup.Text = Read(mod, "Group", "group");
        AdminIncludes.Text = string.Join(", ", ReadIncludes(mod));
    }

    private async void AdminSave_OnClick(object? sender, RoutedEventArgs e) => await RunAdmin(async () =>
    {
        if (adminRoot == null) throw new Exception("Click Load List first.");

        var name = AdminName.Text?.Trim() ?? "";
        var url = AdminUrl.Text?.Trim() ?? "";
        if (name.Length == 0) throw new Exception("The mod needs a name.");
        var includes = (AdminIncludes.Text ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var known = AdminMods().Select(ModName).ToList();
        var unknown = includes.Where(n => !known.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0)
            throw new Exception("These names aren't in the list: " + string.Join(", ", unknown));
        if (url.Length == 0 && includes.Count == 0)
            throw new Exception("Add a download link, or a list of included mods to make a modpack.");
        if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !(uri.AbsolutePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
              uri.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))))
            throw new Exception("The link must be an https link ending in .dll or .zip");

        var index = AdminModBox.SelectedIndex - 1;
        var mod = index >= 0 ? (JObject)AdminMods()[index] : new JObject();
        Write(mod, name, "ModName", "Name", "name");
        Write(mod, url, "URL", "Url", "download_url", "DownloadUrl");
        Write(mod, AdminVersion.Text?.Trim() ?? "", "Version", "version");
        Write(mod, AdminAuthor.Text?.Trim() ?? "", "Author", "author");
        Write(mod, AdminGroup.Text?.Trim() ?? "", "Group", "group");
        mod[IncludeKeys.FirstOrDefault(k => mod[k] != null) ?? "Dependencies"] = new JArray(includes);
        if (index < 0) AdminMods().Add(mod);

        await Publish($"Update {name}");
        await LoadAdminList();
        AdminStatus.Text = $"Published {name}. Everyone sees it in a few minutes.";
    });

    private async void AdminDelete_OnClick(object? sender, RoutedEventArgs e) => await RunAdmin(async () =>
    {
        var index = AdminModBox.SelectedIndex - 1;
        if (adminRoot == null || index < 0) return;
        if (!deleteArmed)
        {
            deleteArmed = true;
            AdminDelete.Content = "Click again to delete";
            return;
        }
        var name = ModName(AdminMods()[index]);
        AdminMods().RemoveAt(index);
        await Publish($"Remove {name}");
        await LoadAdminList();
        AdminStatus.Text = $"Removed {name}.";
    });
}
