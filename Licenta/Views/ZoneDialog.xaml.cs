using System.Windows;
using System.Windows.Controls;
using WifiSignalOptimizer.Models;

namespace WifiSignalOptimizer.Dialogs;

/// <summary>
/// dialog shown after drawing a priority zone: name, type of use (signal target) and importance.
/// </summary>
public partial class ZoneDialog : Window
{
    public string ResultName { get; private set; } = "";
    public SignalRequirementPreset ResultPreset { get; private set; } = SignalRequirementPresets.All[1];
    public int ResultImportance { get; private set; } = 2;

    public ZoneDialog(string defaultName)
    {
        InitializeComponent();

        // 1. default values: video calls (-67 dBm) is the usual design target, normal importance
        NameInput.Text = defaultName;
        PresetList.ItemsSource = SignalRequirementPresets.All;
        PresetList.SelectedIndex = 1;
        ImportanceList.SelectedIndex = 1;

        // 2. focus the name so the user can type directly
        Loaded += (_, _) =>
        {
            NameInput.Focus();
            NameInput.SelectAll();
        };
    }

    private void OK_Click(object sender, RoutedEventArgs e)
    {
        string name = NameInput.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            MessageBox.Show("Te rog să dai un nume zonei (ex: Birou, Living).",
                "Nume lipsă", MessageBoxButton.OK, MessageBoxImage.Warning);
            NameInput.Focus();
            return;
        }

        ResultName = name;
        if (PresetList.SelectedItem is SignalRequirementPreset preset)
            ResultPreset = preset;
        if (ImportanceList.SelectedItem is ListBoxItem { Tag: string tag } && int.TryParse(tag, out int imp))
            ResultImportance = imp;

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Key == System.Windows.Input.Key.Enter)
        {
            OK_Click(this, new RoutedEventArgs());
        }
        else if (e.Key == System.Windows.Input.Key.Escape)
        {
            Cancel_Click(this, new RoutedEventArgs());
        }
    }
}
