using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace PCCenter
{
    public class SensorRow
    {
        public string Group { get; set; }
        public string Name { get; set; }
        public string Value { get; set; }
    }

    public partial class MainWindow
    {
        async void OnEventSummary(object sender, RoutedEventArgs e)
        {
            BtnEvents.IsEnabled = false;
            EventText.Text = "קורא יומנים... (עד חצי דקה)";
            string t = await System.Threading.Tasks.Task.Run(() => EventSummary.Build(14));
            EventText.Text = t;
            BtnEvents.IsEnabled = true;
        }

        int _sensorTick;
        bool _sensorBusy;

        async void OnSensorsRefresh(object sender, RoutedEventArgs e)
        {
            if (!Elevation.Has(Elevation.CapSensors)) { SensorStatus.Text = "צריך להרחיב הרשאות עם 'חיישני חומרה' מסומן (או SUPER POWER)."; return; }
            await RefreshSensors();
        }

        // called from the 1 s elevation timer: refresh every 3 s while the capability is active
        async void SensorsTimerTick()
        {
            if (!Elevation.Has(Elevation.CapSensors)) { _sensorTick = 0; return; }
            if (++_sensorTick % 3 == 1) await RefreshSensors();
        }

        async System.Threading.Tasks.Task RefreshSensors()
        {
            if (_sensorBusy) return;
            _sensorBusy = true;
            try
            {
                var r = (await Elevation.Send("SENSORS")).Split('|');
                if (r[0] != "OK") { SensorStatus.Text = "קריאת החיישנים נכשלה. ייתכן שהחומרה לא נתמכת או שהדרייבר נחסם."; return; }
                var rows = (r.Length > 1 ? r[1] : "").Split(new[] { '~' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Split('^')).Where(f => f.Length == 4)
                    .Select(f => new SensorRow
                    {
                        Group = f[0] + " · " + (f[1] == "Temperature" ? "טמפרטורה" : f[1] == "Fan" ? "מאוורר" : "הספק"),
                        Name = f[2],
                        Value = "‎" + f[3] + (f[1] == "Temperature" ? " °C" : f[1] == "Fan" ? " RPM" : " W")
                    }).ToList();
                var view = new System.Windows.Data.ListCollectionView(rows);
                view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("Group"));
                SensorList.ItemsSource = view;
                SensorStatus.Text = rows.Count == 0 ? "לא נמצאו חיישנים נתמכים." : "‎" + rows.Count + " חיישנים, מתרענן כל 3 שניות. מופעל רק בזמן שההרשאות המורחבות פעילות.";
            }
            finally { _sensorBusy = false; }
        }
    }
}
