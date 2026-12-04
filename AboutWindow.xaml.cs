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
                       + "Logs:  " + LogTools.PcWatchLogs + "\r\n"
                       + "Mode log:  " + LogTools.ModeLog + "\r\n"
                       + "Exports:  " + LogTools.ExportDir;
        }

        void OnClose(object sender, RoutedEventArgs e) => Close();
    }
}
