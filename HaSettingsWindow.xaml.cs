using System.Windows;

namespace PCCenter
{
    public partial class HaSettingsWindow : Window
    {
        public HaSettingsWindow()
        {
            InitializeComponent();
            WindowTheme.Apply(this);
            UrlBox.Text = HaClient.Url ?? "";
            if (HaClient.Configured) Msg.Text = "מחובר.";
        }

        async void OnSave(object sender, RoutedEventArgs e)
        {
            Msg.Text = "בודק חיבור...";
            string err = await HaClient.Test(UrlBox.Text, TokenBox.Password);
            if (err != null) { Msg.Text = err; return; }
            HaClient.Save(UrlBox.Text, TokenBox.Password);
            Msg.Text = "החיבור תקין ונשמר.";
            TokenBox.Clear();
        }

        void OnClear(object sender, RoutedEventArgs e)
        {
            HaClient.Clear();
            UrlBox.Text = ""; TokenBox.Clear();
            Msg.Text = "נותק. החלפת מצב תרוץ מקומית בלבד, בלי תאורה.";
        }

        void OnCloseBtn(object sender, RoutedEventArgs e) => Close();
    }
}
