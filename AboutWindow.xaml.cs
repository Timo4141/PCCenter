using System;
using System.Reflection;
using System.Windows;

namespace PCCenter
{
    public partial class AboutWindow : Window
    {
        public AboutWindow()
        {
            InitializeComponent();
            WindowTheme.Apply(this);
            Ver.Text = "Version " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Paths.Text = "Program:  " + AppContext.BaseDirectory + "\r\n"
                       + "Exports:  " + LogTools.ExportDir;
            if (CoffeeUrl.Length > 0) CoffeeText.Visibility = CoffeeBtn.Visibility = Visibility.Visible;
        }

        // Set to your Buy Me a Coffee page (https only) to show the support text and button.
        const string CoffeeUrl = "https://www.buymeacoffee.com/Timo4141";

        void OnCoffee(object sender, RoutedEventArgs e)
        {
            if (CoffeeUrl.StartsWith("https://", StringComparison.Ordinal))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(CoffeeUrl) { UseShellExecute = true });
        }

        void OnClose(object sender, RoutedEventArgs e) => Close();
    }
}
