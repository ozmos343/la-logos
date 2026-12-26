using System;
using System.Windows;
using Logos.Core;

namespace Logos.Shell;

public partial class SettingsWindow : Window
{
    private readonly ShellSettings _settings;
    public event Action Saved;

    public SettingsWindow(ShellSettings settings, string brainStatus)
    {
        InitializeComponent();
        _settings = settings;
        StatusText.Text = brainStatus;
        BrainUrlBox.Text = settings.BrainUrl;
        MaxTakeBox.Text = settings.MaxTakeSeconds.ToString();
        ModelDirBox.Text = settings.ModelDir;
        PythonBox.Text = settings.Python;
        OverlayBox.IsChecked = settings.OverlayEnabled;
        SaveButton.Click += OnSave;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        _settings.BrainUrl = BrainUrlBox.Text.Trim();
        if (int.TryParse(MaxTakeBox.Text.Trim(), out var maxTake) && maxTake >= 10)
            _settings.MaxTakeSeconds = maxTake;
        _settings.ModelDir = ModelDirBox.Text.Trim();
        _settings.Python = PythonBox.Text.Trim();
        _settings.OverlayEnabled = OverlayBox.IsChecked == true;
        Saved?.Invoke();
        Close();
    }
}
