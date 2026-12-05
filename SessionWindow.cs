using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PCCenter
{
    /// <summary>Small always-on-top window shown while an on-demand diagnostic session records.</summary>
    public class SessionWindow : Window
    {
        readonly DateTime _start = DateTime.Now;
        readonly TextBlock _time = new TextBlock();
        readonly TextBox _notes = new TextBox();
        readonly DispatcherTimer _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        public event Action<string> Finished;     // notes text
        public event Action Cancelled;
        bool _done;

        public SessionWindow()
        {
            Title = "Manual test - recording";
            Width = 400; Height = 330; Topmost = true; ResizeMode = ResizeMode.NoResize;
            FlowDirection = FlowDirection.LeftToRight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = SystemParameters.WorkArea.Right - Width - 20; Top = SystemParameters.WorkArea.Bottom - Height - 20;
            Background = (Brush)Application.Current.FindResource("Bg");
            Foreground = (Brush)Application.Current.FindResource("Fg");

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock { Text = "● Recording", Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), FontWeight = FontWeights.SemiBold, FontSize = 16 });
            _time.FontSize = 26; _time.FontWeight = FontWeights.SemiBold; _time.Margin = new Thickness(0, 2, 0, 6); _time.FlowDirection = FlowDirection.LeftToRight; _time.HorizontalAlignment = HorizontalAlignment.Right;
            root.Children.Add(_time);
            root.Children.Add(new TextBlock { Text = "Work as usual or reproduce the problem. When you are done click 'Finish'. Only CPU and memory load, plus Windows warnings and errors from this period, are collected. No passwords are collected.", TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.FindResource("Dim"), FontSize = 12 });
            root.Children.Add(new TextBlock { Text = "What you tried / what happened (optional):", Margin = new Thickness(0, 10, 0, 4), FontSize = 12 });
            _notes.AcceptsReturn = true; _notes.TextWrapping = TextWrapping.Wrap; _notes.Height = 60; _notes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            root.Children.Add(_notes);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            var finish = new Button { Content = "Finish and analyze", Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 0, 8, 0), BorderBrush = new SolidColorBrush(Color.FromRgb(0x4C, 0xC3, 0x8A)) };
            var cancel = new Button { Content = "Cancel", Padding = new Thickness(16, 6, 16, 6) };
            finish.Click += (s, e) => { _done = true; _tick.Stop(); Finished?.Invoke(_notes.Text); Close(); };
            cancel.Click += (s, e) => { _done = true; _tick.Stop(); Cancelled?.Invoke(); Close(); };
            row.Children.Add(finish); row.Children.Add(cancel);
            root.Children.Add(row);
            Content = root;

            _tick.Tick += (s, e) => UpdateTime();
            UpdateTime(); _tick.Start();
            Closed += (s, e) => { _tick.Stop(); if (!_done) Cancelled?.Invoke(); };
        }

        void UpdateTime() { _time.Text = (DateTime.Now - _start).ToString(@"hh\:mm\:ss"); }
    }
}
