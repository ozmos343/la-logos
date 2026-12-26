using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CasuDeck.LaLogos
{
    // recording overlay, code-built window: module windows
    // carry no xaml/baml (baml pins the collectible load
    // context and the generation cannot unload), so the
    // shell's OverlayWindow.xaml shape is rebuilt in code.
    // recording state is carried by shape + label + striped
    // (dashed) border + block meter, not color alone.
    // click-through and never focused; the host owns
    // topmost policy through RegisterWindow.
    internal sealed class OverlayWindow : Window
    {
        private readonly TextBlock _recLabel;
        private readonly TextBlock _levelLabel;
        private readonly TextBlock _elapsedLabel;
        private readonly TextBlock _previewText;

        private static readonly Brush Accent =
            Frozen("#FF3ECF6E");
        private static readonly Brush LevelBrush =
            Frozen("#FF9ADFB2");
        private static readonly Brush DimBrush =
            Frozen("#FFB8B8C0");
        private static readonly Brush TextBrush =
            Frozen("#FFF2F2F5");
        private static readonly Brush PanelBrush =
            Frozen("#E6121216");

        private static Brush Frozen(string hex)
        {
            var brush = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        public OverlayWindow()
        {
            Title = "la.logos";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            ResizeMode = ResizeMode.NoResize;
            IsHitTestVisible = false;

            _recLabel = new TextBlock
            {
                Text = "● rec",
                Foreground = Accent,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 12, 0),
            };
            _levelLabel = new TextBlock
            {
                Text = "▯▯▯▯▯▯▯▯",
                Foreground = LevelBrush,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 15,
                Margin = new Thickness(0, 0, 12, 0),
            };
            _elapsedLabel = new TextBlock
            {
                Text = "0s",
                Foreground = DimBrush,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13,
                HorizontalAlignment =
                    HorizontalAlignment.Right,
            };
            var header = new DockPanel();
            DockPanel.SetDock(_recLabel, Dock.Left);
            DockPanel.SetDock(_levelLabel, Dock.Left);
            header.Children.Add(_recLabel);
            header.Children.Add(_levelLabel);
            header.Children.Add(_elapsedLabel);

            _previewText = new TextBlock
            {
                Text = "",
                Foreground = TextBrush,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 16,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
                MinHeight = 22,
            };

            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(_previewText);

            var panel = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = PanelBrush,
                Padding = new Thickness(14, 10, 14, 10),
                Child = stack,
            };

            // striped border: dashed rectangle over the
            // panel edge, the non-color recording signal
            // alongside the ● label and the block meter.
            var stripes = new Rectangle
            {
                Stroke = Accent,
                StrokeThickness = 2,
                StrokeDashArray =
                    new DoubleCollection { 7, 4 },
                RadiusX = 10,
                RadiusY = 10,
                IsHitTestVisible = false,
            };

            var root = new Grid();
            root.Children.Add(panel);
            root.Children.Add(stripes);
            Content = root;

            SizeChanged += (s, e) => Place();
        }

        public void ShowOverlay()
        {
            Place();
            if (!IsVisible) Show();
            // reposition after layout settles (height is
            // content-sized)
            Dispatcher.BeginInvoke(new Action(Place),
                DispatcherPriority.Loaded);
        }

        private void Place()
        {
            var area = SystemParameters.WorkArea;
            var width = ActualWidth > 0 ? ActualWidth : Width;
            Left = area.Left + (area.Width - width) / 2;
            Top = area.Bottom - ActualHeight - 48;
        }

        public void SetPreview(string? text)
        {
            _previewText.Text =
                (text ?? "").ToLowerInvariant();
        }

        public void SetStatus(string text)
        {
            _recLabel.Text = text;
        }

        public void SetLevel(double peak,
            double elapsedSeconds)
        {
            var filled = (int)Math.Round(
                Math.Min(1.0, peak) * 8);
            _levelLabel.Text = new string('▮', filled)
                + new string('▯', 8 - filled);
            _elapsedLabel.Text =
                ((int)elapsedSeconds) + "s";
        }
    }
}
