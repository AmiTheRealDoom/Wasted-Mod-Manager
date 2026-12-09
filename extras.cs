using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MonkeModManager;

public class UserData
{
    public string Name { get; set; } = "IamDoom";
    public string Current { get; set; } = "Standard";
    public Dictionary<string, List<string>> Profiles { get; set; } = new();
    public string? DiscordId { get; set; }
    public string? ClipsFolder { get; set; }
}

public partial class MainWindow
{
    private const string AnnouncementUrl =
        "https://raw.githubusercontent.com/AmiTheRealDoom/MODFETCHERGTAG/refs/heads/main/announcements.txt";

    private UserData userData = new();
    private bool fillingProfiles;

    private static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonkeModManager");
    private static string UserDataPath => Path.Combine(DataFolder, "userdata.json");
    private static string AvatarPath => Path.Combine(DataFolder, "avatar.img");

    private async void Extras_OnLoaded(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            if (File.Exists(UserDataPath))
                userData = JsonConvert.DeserializeObject<UserData>(File.ReadAllText(UserDataPath)) ?? new UserData();
            if (!userData.Profiles.ContainsKey(userData.Current))
                userData.Profiles[userData.Current] = new List<string>();

            WelcomeName.Text = userData.Name;
            NameBox.Text = userData.Name;
            LoadAvatar();
            FillProfileBox();
            UpdateAccountButtons();
            FillClips();

            ProfileExpander.PropertyChanged += (_, args) =>
            {
                if (args.Property == Expander.IsExpandedProperty && ProfileExpander.IsExpanded)
                    FillProfileMods();
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Could not load user data: {ex.Message}");
        }

        try
        {
            var text = await httpClient.GetStringAsync(AnnouncementUrl);
            if (!string.IsNullOrWhiteSpace(text))
                AnnouncementText.Text = text.Trim();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"No announcement loaded: {ex.Message}");
        }
    }

    private void SaveUserData()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(UserDataPath, JsonConvert.SerializeObject(userData, Formatting.Indented));
    }

    // ---------- Discord sign in ----------
    // 1. Make an app at https://discord.com/developers/applications
    // 2. OAuth2 page: add the redirect below and turn on "Public Client"
    // 3. Paste the app's Client ID here (never paste a client secret)
    private const string DiscordClientId = "1579990539414278307";
    private const int LoginPort = 53134;
    private static readonly string RedirectUri = $"http://127.0.0.1:{LoginPort}/callback";

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private void UpdateAccountButtons()
    {
        SignInButton.IsVisible = userData.DiscordId == null;
        SignOutButton.IsVisible = userData.DiscordId != null;
    }

    private async void SignIn_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!DiscordClientId.All(char.IsDigit))
        {
            await ShowErrorMessage("Add your Discord Client ID in Extras.cs first.");
            return;
        }

        SignInButton.IsEnabled = false;
        TcpListener? listener = null;
        try
        {
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var state = Base64Url(RandomNumberGenerator.GetBytes(16));

            listener = new TcpListener(IPAddress.Loopback, LoginPort);
            listener.Start();

            OpenLink("https://discord.com/oauth2/authorize?response_type=code" +
                     $"&client_id={DiscordClientId}&scope=identify&state={state}" +
                     $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
                     $"&code_challenge={challenge}&code_challenge_method=S256");
            MessageBox0.Text = "Finish signing in using your browser...";

            var code = await WaitForCode(listener, state);

            var response = await httpClient.PostAsync("https://discord.com/api/oauth2/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = DiscordClientId,
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["redirect_uri"] = RedirectUri,
                    ["code_verifier"] = verifier
                }));
            response.EnsureSuccessStatusCode();
            var token = (string?)JObject.Parse(await response.Content.ReadAsStringAsync())["access_token"];

            using var request = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/users/@me");
            request.Headers.Add("Authorization", $"Bearer {token}");
            request.Headers.Add("User-Agent", "WastedModManager/1.0");
            var meResponse = await httpClient.SendAsync(request);
            meResponse.EnsureSuccessStatusCode();
            var me = JObject.Parse(await meResponse.Content.ReadAsStringAsync());

            // only the id, name and picture are kept, not the login token
            userData.DiscordId = (string?)me["id"];
            userData.Name = (string?)me["global_name"] ?? (string?)me["username"] ?? userData.Name;
            var avatar = (string?)me["avatar"];
            if (avatar != null)
            {
                var bytes = await httpClient.GetByteArrayAsync(
                    $"https://cdn.discordapp.com/avatars/{userData.DiscordId}/{avatar}.png?size=128");
                await File.WriteAllBytesAsync(AvatarPath, bytes);
                LoadAvatar();
            }

            SaveUserData();
            WelcomeName.Text = userData.Name;
            NameBox.Text = userData.Name;
            UpdateAccountButtons();
            MessageBox0.Text = $"Signed in as {userData.Name}.";
        }
        catch (OperationCanceledException)
        {
            MessageBox0.Text = "Sign in timed out.";
        }
        catch (Exception ex)
        {
            await ShowErrorMessage($"Discord sign in failed: {ex.Message}");
        }
        finally
        {
            listener?.Stop();
            SignInButton.IsEnabled = true;
        }
    }

    private static async System.Threading.Tasks.Task<string> WaitForCode(TcpListener listener, string state)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (true)
        {
            using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
            using var stream = socket.GetStream();
            using var reader = new StreamReader(stream);
            var line = await reader.ReadLineAsync(timeout.Token);
            if (line == null || !line.StartsWith("GET /callback?")) continue;

            var query = line.Split(' ')[1].Split('?')[1].Split('&')
                .Select(part => part.Split('=', 2))
                .Where(part => part.Length == 2)
                .ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]));
            if (!query.TryGetValue("state", out var returned) || returned != state) continue;

            var reply = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\n" +
                "Done. You can close this tab and go back to Wasted Mod Manager.");
            await stream.WriteAsync(reply, timeout.Token);

            return query.TryGetValue("code", out var code)
                ? code
                : throw new Exception("Sign in was cancelled.");
        }
    }

    private void SignOut_OnClick(object? sender, RoutedEventArgs e)
    {
        userData.DiscordId = null;
        userData.Name = "Guest";
        if (File.Exists(AvatarPath)) File.Delete(AvatarPath);
        AvatarImage.Source = null;
        WelcomeName.Text = userData.Name;
        NameBox.Text = userData.Name;
        SaveUserData();
        UpdateAccountButtons();
    }

    // ---------- Clips ----------
    private string ClipsFolder =>
        userData.ClipsFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

    private void FillClips()
    {
        ClipsPanel.Children.Clear();
        if (!Directory.Exists(ClipsFolder)) return;

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var videos = Directory.EnumerateFiles(ClipsFolder, "*", options)
            .Where(f => new[] { ".mp4", ".mkv", ".mov" }.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderByDescending(f => File.GetLastWriteTime(f))
            .Take(30);

        foreach (var video in videos)
        {
            var button = new Avalonia.Controls.Button { Content = "▶  " + Path.GetFileName(video) };
            button.Click += (_, _) => OpenLink(video);
            ClipsPanel.Children.Add(button);
        }
        if (ClipsPanel.Children.Count == 0)
            ClipsPanel.Children.Add(new TextBlock { Text = "No clips found in this folder." });
    }

    private void RefreshClips_OnClick(object? sender, RoutedEventArgs e) => FillClips();

    private async void ClipsFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Pick your clips folder"
        });
        if (folders.Count == 0) return;
        userData.ClipsFolder = folders[0].Path.LocalPath;
        SaveUserData();
        FillClips();
    }

    // ---------- Community ----------
    private const string DiscordInvite = ""; // paste your server invite link here

    private void OpenLink(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    private void JoinDiscord_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DiscordInvite.Length == 0) MessageBox0.Text = "Add your invite link in Extras.cs.";
        else OpenLink(DiscordInvite);
    }

    private void ModList_OnClick(object? sender, RoutedEventArgs e) =>
        OpenLink("https://github.com/AmiTheRealDoom/MODFETCHERGTAG");

    private void Feedback_OnClick(object? sender, RoutedEventArgs e) =>
        OpenLink("https://github.com/AmiTheRealDoom/MODFETCHERGTAG/issues/new");

    // ---------- Name and avatar ----------
    private void SaveName_OnClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text)) return;
        userData.Name = NameBox.Text.Trim();
        WelcomeName.Text = userData.Name;
        SaveUserData();
    }

    private async void ChangeAvatar_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Pick your avatar",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg" } }
                }
            });
            if (files.Count == 0) return;
            File.Copy(files[0].Path.LocalPath, AvatarPath, true);
            LoadAvatar();
        }
        catch (Exception ex)
        {
            await ShowErrorMessage($"Could not change avatar: {ex.Message}");
        }
    }

    private void LoadAvatar()
    {
        if (!File.Exists(AvatarPath)) return;
        using var stream = File.OpenRead(AvatarPath);
        AvatarImage.Source = new Bitmap(stream);
    }

    // ---------- Profiles ----------
    // Mods in a profile stay in BepInEx/plugins. The rest wait in BepInEx/plugins_off.
    private string? ActiveFolder => GetGamePath() is { } p ? Path.Combine(p, "BepInEx", "plugins") : null;
    private string? ParkedFolder => GetGamePath() is { } p ? Path.Combine(p, "BepInEx", "plugins_off") : null;

    private static List<string> Dlls(string? folder) =>
        folder != null && Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.dll", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(folder, f)).ToList()
            : new List<string>();

    private void SetModActive(string dll, bool active)
    {
        var from = Path.Combine(active ? ParkedFolder! : ActiveFolder!, dll);
        var to = Path.Combine(active ? ActiveFolder! : ParkedFolder!, dll);
        if (!File.Exists(from)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (active && File.Exists(to))
            File.Delete(from); // a newer copy was installed already
        else
            File.Move(from, to, true);
    }

    private bool CanChangeMods()
    {
        if (ActiveFolder == null)
        {
            MessageBox0.Text = "Set your game path first.";
            return false;
        }
        if (Process.GetProcessesByName("Gorilla Tag").Length > 0)
        {
            MessageBox0.Text = "Close Gorilla Tag before changing profiles.";
            return false;
        }
        return true;
    }

    private void FillProfileBox()
    {
        fillingProfiles = true;
        ProfileBox.ItemsSource = userData.Profiles.Keys.ToList();
        ProfileBox.SelectedItem = userData.Current;
        fillingProfiles = false;
    }

    private void RefreshModList()
    {
        modBorders.Clear();
        ModControls.Clear();
        ApplyFilter(SearchBox.Text ?? "");
        if (ProfileExpander.IsExpanded) FillProfileMods();
    }

    private async void ProfileBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (fillingProfiles || ProfileBox.SelectedItem is not string target || target == userData.Current)
            return;
        if (!CanChangeMods())
        {
            FillProfileBox();
            return;
        }
        try
        {
            userData.Profiles[userData.Current] = Dlls(ActiveFolder);
            SaveUserData();

            var wanted = new HashSet<string>(userData.Profiles[target], StringComparer.OrdinalIgnoreCase);
            foreach (var dll in Dlls(ActiveFolder).Where(d => !wanted.Contains(d)))
                SetModActive(dll, false);
            foreach (var dll in Dlls(ParkedFolder).Where(d => wanted.Contains(d)))
                SetModActive(dll, true);

            userData.Current = target;
            SaveUserData();
            RefreshModList();
            MessageBox0.Text = $"Switched to {target}.";
        }
        catch (Exception ex)
        {
            FillProfileBox();
            await ShowErrorMessage($"Could not switch profile: {ex.Message}");
        }
    }

    private void NewProfile_OnClick(object? sender, RoutedEventArgs e)
    {
        var name = NewProfileName.Text?.Trim();
        if (string.IsNullOrEmpty(name) || userData.Profiles.ContainsKey(name))
        {
            MessageBox0.Text = "Type a new profile name first.";
            return;
        }
        // the new profile starts as a copy of what you have now
        userData.Profiles[userData.Current] = Dlls(ActiveFolder);
        userData.Profiles[name] = Dlls(ActiveFolder);
        userData.Current = name;
        SaveUserData();
        NewProfileName.Text = "";
        FillProfileBox();
        MessageBox0.Text = $"Created {name}.";
    }

    private void FillProfileMods()
    {
        ProfileModsPanel.Children.Clear();
        var active = Dlls(ActiveFolder);
        foreach (var dll in active.Union(Dlls(ParkedFolder), StringComparer.OrdinalIgnoreCase).OrderBy(d => d))
        {
            var box = new CheckBox
            {
                Content = Path.GetFileNameWithoutExtension(dll),
                IsChecked = active.Contains(dll, StringComparer.OrdinalIgnoreCase)
            };
            box.Click += async (_, _) =>
            {
                if (!CanChangeMods())
                {
                    FillProfileMods();
                    return;
                }
                try
                {
                    SetModActive(dll, box.IsChecked == true);
                    userData.Profiles[userData.Current] = Dlls(ActiveFolder);
                    SaveUserData();
                    RefreshModList();
                }
                catch (Exception ex)
                {
                    await ShowErrorMessage($"Could not change that mod: {ex.Message}");
                }
            };
            ProfileModsPanel.Children.Add(box);
        }
    }
}
