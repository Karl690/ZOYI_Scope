using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Windows.Forms;

namespace ZoyiScope
{
    // Settings kept between runs (%APPDATA%\ZoyiScope\settings.txt, key=value lines) and auto-connect:
    // at startup, connect to the last COM port that worked. One attempt at once, then every 5 s,
    // 5 attempts in all. An attempt only opens the port when Windows lists it. Pressing Connect or
    // Disconnect stops the attempts.
    public partial class ZoyiScopeControl
    {
        private const int AutoConnectAttempts = 5;
        private const int AutoConnectIntervalMs = 5000;

        private System.Windows.Forms.Timer autoConnectTimer;
        private int autoConnectTries;
        private string autoConnectPort = string.Empty;
        private Dictionary<string, string> settings;

        /// <summary>Connect to the last used COM port at startup (5 attempts, 5 s apart).</summary>
        [Category("Behavior")]
        [DefaultValue(true)]
        [Description("Connect to the last used COM port at startup: 5 attempts, 5 s apart.")]
        public bool AutoConnect { get; set; } = true;

        private void StartAutoConnect()
        {
            RestoreSettings();
            if (!AutoConnect || meterLink.IsOpen) return;
            autoConnectPort = LoadSetting("LastPort");
            if (autoConnectPort.Length == 0) return;
            autoConnectTries = 0;
            if (autoConnectTimer == null)
            {
                autoConnectTimer = new System.Windows.Forms.Timer();
                autoConnectTimer.Interval = AutoConnectIntervalMs;
                autoConnectTimer.Tick += AutoConnectTimer_Tick;
            }
            autoConnectTimer.Start();
            BeginInvoke(new Action(TryAutoConnect)); /* first attempt once the window is up */
        }

        private void StopAutoConnect()
        {
            if (autoConnectTimer == null) return;
            autoConnectTimer.Stop();
        }

        private void AutoConnectTimer_Tick(object sender, EventArgs e)
        {
            TryAutoConnect();
        }

        private void TryAutoConnect()
        {
            if (IsDisposed || autoConnectTimer == null || !autoConnectTimer.Enabled) return;
            if (meterLink.IsOpen)
            {
                StopAutoConnect();
                return;
            }
            autoConnectTries++;
            string attempt = "Auto-connect " + autoConnectTries.ToString(CultureInfo.InvariantCulture) + " of " + AutoConnectAttempts.ToString(CultureInfo.InvariantCulture);
            bool listed = Array.Exists(SerialPort.GetPortNames(), name => string.Equals(name, autoConnectPort, StringComparison.OrdinalIgnoreCase));
            if (listed)
            {
                RefreshPorts();
                SelectPort(autoConnectPort);
                statusLabel.Text = attempt + ": connecting on " + autoConnectPort + "...";
                statusLabel.Refresh();
                if (Connect(autoConnectPort))
                {
                    StopAutoConnect();
                    return;
                }
                statusLabel.Text = attempt + " failed. " + statusLabel.Text;
            }
            else
            {
                statusLabel.Text = attempt + ": " + autoConnectPort + " is not on USB.";
            }
            if (autoConnectTries >= AutoConnectAttempts)
            {
                StopAutoConnect();
                statusLabel.Text += " Auto-connect stopped after " + AutoConnectAttempts.ToString(CultureInfo.InvariantCulture) + " attempts. Press Connect.";
            }
        }

        private void SaveLastPort(string portName)
        {
            SaveSetting("LastPort", portName);
        }

        // Restores the last view and the strip-chart period and span (no meter traffic).
        private void RestoreSettings()
        {
            double period;
            if (double.TryParse(LoadSetting("ChartPeriod"), NumberStyles.Float, CultureInfo.InvariantCulture, out period) && Array.IndexOf(DmmLog.Periods, period) >= 0)
            {
                SetDmmPeriod(period);
            }
            double span;
            if (double.TryParse(LoadSetting("ChartSpan"), NumberStyles.Float, CultureInfo.InvariantCulture, out span) && Array.IndexOf(DmmLog.Spans, span) >= 0)
            {
                SetDmmSpan(span);
            }
            if (LoadSetting("DmmChart") == "1") SetDmmLayout(true);
            int view;
            if (int.TryParse(LoadSetting("LastView"), NumberStyles.Integer, CultureInfo.InvariantCulture, out view) && view >= ViewScope && view <= ViewGen)
            {
                ShowView(view);
            }
        }

        // ---------- settings file ----------

        private static string SettingsPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZoyiScope", "settings.txt");
        }

        private string LoadSetting(string key)
        {
            EnsureSettingsLoaded();
            string value;
            return settings.TryGetValue(key, out value) ? value : string.Empty;
        }

        private void SaveSetting(string key, string value)
        {
            if (DesignMode) return;
            EnsureSettingsLoaded();
            string existing;
            if (settings.TryGetValue(key, out existing) && existing == value) return;
            settings[key] = value;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath()));
                StringBuilder text = new StringBuilder();
                foreach (KeyValuePair<string, string> pair in settings) text.Append(pair.Key).Append('=').Append(pair.Value).AppendLine();
                File.WriteAllText(SettingsPath(), text.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // settings are a convenience; the app works without them
            }
        }

        private void EnsureSettingsLoaded()
        {
            if (settings != null) return;
            settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(SettingsPath())) return;
                foreach (string line in File.ReadAllLines(SettingsPath()))
                {
                    int equals = line.IndexOf('=');
                    if (equals <= 0) continue;
                    settings[line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
                }
            }
            catch (Exception)
            {
                // unreadable settings: start with defaults
            }
        }
    }
}
