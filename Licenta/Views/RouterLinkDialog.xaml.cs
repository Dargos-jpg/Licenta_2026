using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WifiSignalOptimizer.Models;

namespace WifiSignalOptimizer.Dialogs;

/// <summary>
/// dialog shown when a router is placed on the plan (v2.10): which scanned network it broadcasts
/// and its WiFi standard. the result is stored on the router (MapElement.Network).
/// </summary>
public partial class RouterLinkDialog : Window
{
    /// <summary>one card of the list; Link = null is the "router without a network" entry.</summary>
    private sealed record Option(RouterLink? Link, string Title, string Details, string SignalText);

    private sealed record StandardOption(WifiStandard Value, string Label);

    /// <summary>the chosen link, or null for a router without a network.</summary>
    public RouterLink? Result { get; private set; }

    public RouterLinkDialog(IEnumerable<WifiNetwork> networks, RouterLink? current)
    {
        InitializeComponent();

        // 1. one card per physical router (BSSIDs of the same device grouped), strongest first
        var options = RouterLink.GroupDevices(networks)
            .Select(g => new Option(
                g.Link,
                g.Link.Ssid,
                $"{string.Join(" + ", g.Link.Bands.Select(b => b.Label()))} · {string.Join(", ", g.Link.Bssids)}",
                $"{g.Signal} dBm"))
            .ToList();

        // a saved link whose network is not in the current scan stays selectable
        if (current != null && !options.Any(o => SameLink(o.Link, current)))
            options.Insert(0, new Option(current, current.Ssid,
                $"{string.Join(" + ", current.Bands.Select(b => b.Label()))} · salvat în proiect", "—"));

        options.Add(new Option(null, "Router fără rețea",
            "Folosit ca router actual pentru orice rețea, cu banda rețelei selectate.", ""));

        NetworkList.ItemsSource = options;
        NoNetworksHint.Visibility = options.Count == 1 ? Visibility.Visible : Visibility.Collapsed;

        // 2. the WiFi standards, with a readable label
        StandardCombo.ItemsSource = Enum.GetValues<WifiStandard>()
            .Select(s => new StandardOption(s, RouterLink.StandardLabel(s)))
            .ToList();

        // 3. select the saved link (keeping its standard), otherwise the strongest router
        int index = current != null ? options.FindIndex(o => SameLink(o.Link, current)) : 0;
        NetworkList.SelectedIndex = Math.Max(0, index);
        if (current != null) SelectStandard(current.Standard);
    }

    private static bool SameLink(RouterLink? a, RouterLink b) =>
        a != null && a.Ssid == b.Ssid && a.Bssids.Any(x => b.Bssids.Any(y => WifiNetwork.IsSameDevice(x, y)));

    private void SelectStandard(WifiStandard s) =>
        StandardCombo.SelectedItem = StandardCombo.Items.Cast<StandardOption>().FirstOrDefault(o => o.Value == s);

    private void NetworkList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // the standard follows the chosen router (suggested from its bands); no network = unknown
        if (NetworkList.SelectedItem is Option o)
        {
            SelectStandard(o.Link?.Standard ?? WifiStandard.Unknown);
            StandardCombo.IsEnabled = o.Link != null;
        }
    }

    private void NetworkList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OK_Click(this, new RoutedEventArgs());

    private void OK_Click(object sender, RoutedEventArgs e)
    {
        if (NetworkList.SelectedItem is Option { Link: RouterLink link })
        {
            Result = new RouterLink
            {
                Ssid     = link.Ssid,
                Bssids   = [.. link.Bssids],
                Bands    = [.. link.Bands],
                Standard = StandardCombo.SelectedItem is StandardOption so ? so.Value : link.Standard
            };
        }
        else
        {
            Result = null;
        }

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Key == Key.Enter)
            OK_Click(this, new RoutedEventArgs());
        else if (e.Key == Key.Escape)
            Cancel_Click(this, new RoutedEventArgs());
    }
}
