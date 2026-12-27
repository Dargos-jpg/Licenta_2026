using System.Windows;

namespace WifiSignalOptimizer.Dialogs;

/// <summary>
/// dialog for entering real-world distance for calibration
/// </summary>
public partial class CalibrationDialog : Window
{
    public double ResultMeters { get; private set; }

    public CalibrationDialog()
    {
        InitializeComponent();
        MetersInput.Focus();
        MetersInput.SelectAll();
    }

    /// <summary>
    /// parses the distance with either "." or "," as the decimal separator, whatever the Windows locale.
    /// before v2.6 the current culture was used: on Romanian settings "." is the thousands separator,
    /// so the default "5.0" was read as 50 m and "4.5" as 45 m (a scale 10x too small).
    /// </summary>
    public static bool TryParseMeters(string? text, out double meters)
    {
        var normalized = (text ?? "").Trim().Replace(',', '.');
        return double.TryParse(normalized,
                               System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowLeadingWhite | System.Globalization.NumberStyles.AllowTrailingWhite,
                               System.Globalization.CultureInfo.InvariantCulture, out meters)
               && meters > 0 && double.IsFinite(meters);
    }

    private void OK_Click(object sender, RoutedEventArgs e)
    {
        if (TryParseMeters(MetersInput.Text, out double meters))
        {
            ResultMeters = meters;
            DialogResult = true;
            Close();
        }
        else
        {
            MessageBox.Show("Te rog să introduci o valoare validă mai mare decât 0.",
                "Valoare invalidă", MessageBoxButton.OK, MessageBoxImage.Warning);
            MetersInput.Focus();
            MetersInput.SelectAll();
        }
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