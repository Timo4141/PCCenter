using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PCCenter
{
    /// <summary>Overview card: Secure Boot, TPM, BitLocker, firewall and other platform security state.</summary>
    public partial class MainWindow
    {
        List<StateItem> _sysState = new List<StateItem>();

        void InitSystemState()
        {
            _ = RefreshSystemState();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            t.Tick += async (s, e) => await RefreshSystemState();
            t.Start();
        }

        async Task RefreshSystemState()
        {
            try
            {
                _sysState = await Task.Run(() => SystemState.Get());
                SysStatePanel.Children.Clear();
                foreach (var it in _sysState)
                {
                    var col = it.Level == 0 ? Color.FromRgb(0x4C, 0xC3, 0x8A) : it.Level == 1 ? Color.FromRgb(0xE7, 0xB2, 0x4C) : it.Level == 2 ? Color.FromRgb(0xE5, 0x5B, 0x5B) : Color.FromRgb(0x8A, 0x90, 0xA0);
                    var sp = new StackPanel { Orientation = Orientation.Horizontal };
                    sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(col), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                    sp.Children.Add(new TextBlock { Text = it.Label + ": ", Foreground = (Brush)FindResource("Dim"), FontSize = 12 });
                    sp.Children.Add(new TextBlock { Text = it.Value, FontSize = 12, FontWeight = FontWeights.SemiBold });
                    SysStatePanel.Children.Add(new Border
                    {
                        Child = sp, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(8),
                        Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, col.R, col.G, col.B)), BorderThickness = new Thickness(1)
                    });
                }
            }
            catch { }
        }
    }
}
