using System;
using System.Windows;

namespace Logos.Shell;

public partial class OverlayWindow : Window
{
    public OverlayWindow()
    {
        InitializeComponent();
    }

    public void ShowOverlay()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Bottom - ActualHeight - 48;
        if (!IsVisible) Show();
        // reposition after layout settles (height is content-sized)
        Dispatcher.BeginInvoke(new Action(() =>
        {
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Bottom - ActualHeight - 48;
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void SetPreview(string text)
    {
        PreviewText.Text = (text ?? "").ToLowerInvariant();
    }

    public void SetStatus(string text)
    {
        RecLabel.Text = text;
    }

    public void SetLevel(double peak, double elapsedSeconds)
    {
        var filled = (int)Math.Round(Math.Min(1.0, peak) * 8);
        LevelLabel.Text = new string('▮', filled) + new string('▯', 8 - filled);
        ElapsedLabel.Text = ((int)elapsedSeconds) + "s";
    }
}
