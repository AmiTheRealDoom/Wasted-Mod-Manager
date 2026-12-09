using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Interactivity;
using Avalonia.Media;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MonkeModManager;

public partial class MainWindow
{
    private const string RepoApi = "https://api.github.com/repos/AmiTheRealDoom/MODFETCHERGTAG/contents/";
    private const string ColorsUrl =
        "https://raw.githubusercontent.com/AmiTheRealDoom/MODFETCHERGTAG/refs/heads/main/colors.json";

    private Dictionary<string, string> categoryColors = new(StringComparer.OrdinalIgnoreCase);

    private async Task LoadColors()
    {
        try
        {
            var saved = JsonConvert.DeserializeObject<Dictionary<string, string>>(
                await httpClient.GetStringAsync(ColorsUrl));
            if (saved != null) categoryColors = new(saved, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"No custom colours: {ex.Message}");
        }
    }

    private IBrush? CategoryColor(string? group) =>
        group != null && categoryColors.TryGetValue(group, out var value) && Color.TryParse(value, out var color)
            ? new SolidColorBrush(color)
            : null;

    // creates or replaces one file in your GitHub repo
    private async Task PublishFile(string name, string text, string message)
    {
        var body = new Dictionary<string, string>
        {
            ["message"] = message,
            ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)),
            ["branch"] = "main"
        };

        using var get = GitHubRequest(HttpMethod.Get, RepoApi + name + "?ref=main");
        var existing = await httpClient.SendAsync(get);
        if (existing.StatusCode != HttpStatusCode.NotFound)
        {
            existing.EnsureSuccessStatusCode();
            body["sha"] = (string)JObject.Parse(await existing.Content.ReadAsStringAsync())["sha"]!;
        }

        using var put = GitHubRequest(HttpMethod.Put, RepoApi + name);
        put.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
        var response = await httpClient.SendAsync(put);
        response.EnsureSuccessStatusCode();
    }

    private async void PostAnnouncement_OnClick(object? sender, RoutedEventArgs e) => await RunAdmin(async () =>
    {
        var text = AdminAnnouncement.Text?.Trim() ?? "";
        if (text.Length == 0) throw new Exception("Type an announcement first.");
        await PublishFile("announcements.txt", text, "Update announcement");
        AnnouncementText.Text = text;
        AdminStatus2.Text = "Announcement posted.";
    });

    private async void SaveColor_OnClick(object? sender, RoutedEventArgs e) => await RunAdmin(async () =>
    {
        var category = AdminCategory.Text?.Trim() ?? "";
        var value = AdminColor.Text?.Trim() ?? "";
        if (category.Length == 0 || !Color.TryParse(value, out _))
            throw new Exception("Enter a category and a colour like red or #B60C27.");

        await LoadColors();
        categoryColors[category] = value;
        await PublishFile("colors.json",
            JsonConvert.SerializeObject(categoryColors, Formatting.Indented), $"Colour for {category}");
        RefreshModList();
        AdminStatus2.Text = $"Saved colour for {category}.";
    });
}
