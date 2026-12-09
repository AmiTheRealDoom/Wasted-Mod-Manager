using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace MonkeModManager;

// A modpack is a list entry with no download link and a list of mod names in "Dependencies".
public partial class MainWindow
{
    private IEnumerable<Mod> PackMembers(Mod pack)
    {
        foreach (var name in pack.Dependencies)
            if (TryFindModByName(name, out var member) && !member.IsPack)
                yield return member;
    }

    private async Task InstallPack(Mod pack, Button? packButton)
    {
        if (packButton != null)
        {
            packButton.IsEnabled = false;
            packButton.Content = "Installing...";
        }

        try
        {
            var members = PackMembers(pack).ToList();
            var missing = pack.Dependencies
                .Where(n => !members.Any(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var done = 0;
            foreach (var member in members)
            {
                MessageBox0.Text = $"Installing {pack.Name}: {member.Name} ({++done}/{members.Count})...";
                var card = modBorders.LastOrDefault(b => b.ModAssigned == member);
                await InstallMod(member, card?.InstallButton ?? new Button(), card?.StatusText ?? new TextBlock());
            }

            MessageBox0.Text = missing.Count == 0
                ? $"Installed {pack.Name}!"
                : $"Installed {pack.Name}, but couldn't find: {string.Join(", ", missing)}";
        }
        finally
        {
            RefreshModList(); // updates the pack and every mod card
        }
    }

    private async Task UninstallPack(Mod pack)
    {
        try
        {
            foreach (var member in PackMembers(pack).Where(m => IsModInstalled(m)).ToList())
            {
                var card = modBorders.LastOrDefault(b => b.ModAssigned == member);
                await UninstallMod(member, card?.InstallButton ?? new Button(),
                    card?.UninstallButton ?? new Button(), card?.StatusText ?? new TextBlock());
            }
            MessageBox0.Text = $"Uninstalled {pack.Name}.";
        }
        finally
        {
            RefreshModList();
        }
    }
}
