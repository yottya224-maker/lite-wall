using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using LiteWall.Services;

namespace LiteWall.UI.Wpf;

internal static class MonitorIdentifyOverlay
{
    public static void ShowOverlays(IEnumerable<MonitorInfo> monitors, Window owner)
    {
        double dpiX = 1.0;
        double dpiY = 1.0;
        var source = PresentationSource.FromVisual(owner);
        if (source?.CompositionTarget != null)
        {
            dpiX = source.CompositionTarget.TransformToDevice.M11;
            dpiY = source.CompositionTarget.TransformToDevice.M22;
        }

        var windows = new List<Window>();
        foreach (var monitor in monitors)
        {
            // Convert physical pixels to WPF DIPs
            double centerX = (monitor.Bounds.Left + monitor.Bounds.Width / 2.0) / dpiX;
            double centerY = (monitor.Bounds.Top + monitor.Bounds.Height / 2.0) / dpiY;

            const double overlayW = 240;
            const double overlayH = 170;

            var badgeColor = monitor.IsPrimary
                ? System.Windows.Media.Color.FromRgb(99, 102, 241)
                : System.Windows.Media.Color.FromRgb(14, 165, 233);

            var card = new Border
            {
                Width = overlayW,
                Height = overlayH,
                CornerRadius = new CornerRadius(22),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(230, 15, 18, 28)),
                BorderBrush = new SolidColorBrush(badgeColor),
                BorderThickness = new Thickness(2),
                Effect = new DropShadowEffect
                {
                    Color = badgeColor,
                    BlurRadius = 24,
                    ShadowDepth = 0,
                    Opacity = 0.5
                },
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = monitor.DisplayNumber.ToString(),
                            FontSize = 72,
                            FontWeight = FontWeights.Bold,
                            Foreground = System.Windows.Media.Brushes.White,
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                            Margin = new Thickness(0, -4, 0, -4)
                        },
                        new TextBlock
                        {
                            Text = $"{monitor.RoleBadge} · {monitor.Resolution}",
                            FontSize = 13,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = monitor.FriendlyName,
                            FontSize = 11,
                            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                            Visibility = string.IsNullOrWhiteSpace(monitor.FriendlyName)
                                ? Visibility.Collapsed
                                : Visibility.Visible,
                            Margin = new Thickness(0, 2, 0, 0)
                        }
                    }
                }
            };

            var overlay = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                IsHitTestVisible = false,
                ResizeMode = ResizeMode.NoResize,
                Width = overlayW + 48,
                Height = overlayH + 48,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = centerX - (overlayW + 48) / 2.0,
                Top = centerY - (overlayH + 48) / 2.0,
                Content = new Border { Child = card }
            };

            overlay.Show();
            windows.Add(overlay);
        }

        if (windows.Count == 0)
        {
            return;
        }

        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.2)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            foreach (var win in windows)
            {
                try
                {
                    win.Close();
                }
                catch
                {
                    // Already closed
                }
            }
        };
        timer.Start();
    }
}
