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
            EventText.Text = "Reading logs... (up to 30 seconds)";
            string t = await System.Threading.Tasks.Task.Run(() => EventSummary.Build(14));
            EventText.Text = t;
            BtnEvents.IsEnabled = true;
        }

        int _sensorTick;
        bool _sensorBusy;

        async void OnSensorsRefresh(object sender, RoutedEventArgs e)
        {
            if (!Elevation.Has(Elevation.CapSensors)) { SensorStatus.Text = "Elevate permissions with 'Hardware sensors' checked (or SUPER POWER)."; return; }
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
                if (r[0] != "OK") { SensorStatus.Text = "Reading the sensors failed. The hardware may be unsupported or the driver was blocked."; return; }
                var rows = (r.Length > 1 ? r[1] : "").Split(new[] { '~' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Split('^')).Where(f => f.Length == 4)
                    .Where(f => !f[2].Contains("Warning Temperature") && !f[2].Contains("Critical Temperature"))   // static thresholds, not live readings
                    .Where(f => !f[2].Contains("Distance to TjMax") && !f[2].Contains("Sensor Resolution") && !f[2].Contains("Thermal Sensor"))   // derived values / DIMM limits
                    .Where(f => !(f[1] == "Power" && f[3] == "0"))                                             // 0 W = driver not reading
                    .Select(f => new SensorRow
                    {
                        Group = f[0] + " · " + (f[1] == "Temperature" ? "Temperature" : f[1] == "Fan" ? "Fan" : "Power"),
                        Name = f[2],
                        Value = "" + f[3] + (f[1] == "Temperature" ? " °C" : f[1] == "Fan" ? " RPM" : " W")
                    }).ToList();
                var view = new System.Windows.Data.ListCollectionView(rows);
                view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("Group"));
                SensorList.ItemsSource = view;
                bool hasCpuTemp = rows.Any(x => x.Group.Contains("Intel") || x.Group.Contains("AMD") || x.Group.Contains("Ryzen") || x.Group.Contains("Core"));
                bool pawn = false;
                try { using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO")) pawn = k != null; } catch { }
                if (!hasCpuTemp && !pawn)
                {
                    SensorStatus.Text = "Disks are read, but CPU temperature, fans and the motherboard require the PawnIO driver (read-only, signed), which is not installed on this PC. Without it Windows does not let the app read them.";
                }
                else SensorStatus.Text = rows.Count == 0 ? "No supported sensors found." : "" + rows.Count + " sensors, refreshing every 3 seconds. Runs only while elevated permissions are active.";
            }
            finally { _sensorBusy = false; }
        }
    }
}
