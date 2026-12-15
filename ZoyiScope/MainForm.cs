using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Windows.Forms;

namespace ZoyiScope
{
    public class MainForm : Form
    {
        private readonly MeterLink meterLink = new MeterLink();
        private readonly System.Windows.Forms.Timer heartbeatTimer; // writes %TEMP%\ZoyiScope.heartbeat
        private readonly System.Windows.Forms.Timer screenTimer; // asks for the live meter screen
        private int screenReadBusy;
        private Panel toolbarPanel;
        private ComboBox portCombo;
        private Button connectButton;
        private Label identityLabel;
        private Label statusLabel;
        private Label timebaseLabel;
        private Label channelOneLabel;
        private Label channelTwoLabel;
        private Label measureLabel;
        private ScopeScreen scopeScreen;

        public MainForm()
        {
            Text = RevisionHistory.TitleBar; /* caption from revisionHistory.h */
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None; /* keep the scope window at the size set below */
            BackColor = Color.FromArgb(11, 17, 32);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(980, 560);

            BuildControls();
            ClientSize = new Size(1240, 760);

            heartbeatTimer = new System.Windows.Forms.Timer();
            heartbeatTimer.Interval = 1000;
            heartbeatTimer.Tick += HeartbeatTimer_Tick;
            heartbeatTimer.Start();

            screenTimer = new System.Windows.Forms.Timer();
            screenTimer.Interval = 400;
            screenTimer.Tick += ScreenTimer_Tick;

            WriteHeartbeat();
            RefreshPorts();
            ApplyLinkColor();
            ShowMeterDiskNote();
        }

        private void BuildControls()
        {
            toolbarPanel = new Panel();
            toolbarPanel.Height = 44;
            toolbarPanel.BackColor = Color.FromArgb(13, 23, 38);

            Label portLabel = new Label();
            portLabel.Text = "Port";
            portLabel.ForeColor = Color.White;
            portLabel.AutoSize = true;
            portLabel.Location = new Point(12, 14);

            portCombo = new ComboBox();
            portCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            portCombo.Location = new Point(48, 10);
            portCombo.Width = 140;

            Button refreshButton = new Button();
            refreshButton.Text = "Refresh";
            refreshButton.Location = new Point(198, 8);
            refreshButton.Size = new Size(80, 28);
            refreshButton.Click += RefreshButton_Click;

            connectButton = new Button();
            connectButton.Text = "Connect";
            connectButton.Location = new Point(286, 8);
            connectButton.Size = new Size(100, 28);
            connectButton.FlatStyle = FlatStyle.Flat; /* BackColor is ignored while visual styles paint the button */
            connectButton.Click += ConnectButton_Click;

            identityLabel = new Label();
            identityLabel.ForeColor = Color.FromArgb(226, 232, 240);
            identityLabel.AutoSize = false;
            identityLabel.AutoEllipsis = true;
            identityLabel.Location = new Point(398, 14);
            identityLabel.Height = 20;
            identityLabel.Text = "Not connected.";

            toolbarPanel.Controls.Add(portLabel);
            toolbarPanel.Controls.Add(portCombo);
            toolbarPanel.Controls.Add(refreshButton);
            toolbarPanel.Controls.Add(connectButton);
            toolbarPanel.Controls.Add(identityLabel);
            toolbarPanel.Resize += ToolbarPanel_Resize;
            toolbarPanel.Dock = DockStyle.Top;

            statusLabel = new Label();
            statusLabel.Height = 28;
            statusLabel.ForeColor = Color.FromArgb(148, 163, 184);
            statusLabel.BackColor = Color.FromArgb(11, 17, 32);
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusLabel.Padding = new Padding(8, 0, 8, 0);
            statusLabel.Dock = DockStyle.Bottom;

            scopeScreen = new ScopeScreen();
            scopeScreen.Dock = DockStyle.Fill;

            Panel sidePanel = BuildSidePanel();
            measureLabel = new Label();
            measureLabel.Dock = DockStyle.Bottom;
            measureLabel.Height = 36;
            measureLabel.ForeColor = Color.FromArgb(226, 232, 240);
            measureLabel.BackColor = Color.FromArgb(13, 23, 38);
            measureLabel.Font = new Font("Consolas", 9f);
            measureLabel.TextAlign = ContentAlignment.MiddleLeft;
            measureLabel.Padding = new Padding(12, 0, 8, 0);
            measureLabel.Text = "Waiting for a frame.";

            Controls.Add(scopeScreen);
            Controls.Add(sidePanel);
            Controls.Add(measureLabel);
            Controls.Add(toolbarPanel);
            Controls.Add(statusLabel);
            LayoutIdentityLabel();
        }

        private Panel BuildSidePanel()
        {
            Panel sidePanel = new Panel();
            sidePanel.Width = 210;
            sidePanel.Dock = DockStyle.Left;
            sidePanel.BackColor = Color.FromArgb(13, 23, 38);

            timebaseLabel = MakeReadout("Timebase\r\n—", new Point(12, 16), Color.FromArgb(226, 232, 240));
            channelOneLabel = MakeReadout("CH1\r\n—", new Point(12, 88), Color.FromArgb(250, 204, 21));
            channelTwoLabel = MakeReadout("CH2\r\n—", new Point(12, 168), Color.FromArgb(56, 189, 248));

            Label noteLabel = new Label();
            noteLabel.Text = "Scales follow the meter.\r\nThis window only reads the trace.";
            noteLabel.ForeColor = Color.FromArgb(148, 163, 184);
            noteLabel.Location = new Point(12, 250);
            noteLabel.Size = new Size(186, 48);

            sidePanel.Controls.Add(timebaseLabel);
            sidePanel.Controls.Add(channelOneLabel);
            sidePanel.Controls.Add(channelTwoLabel);
            sidePanel.Controls.Add(noteLabel);
            return sidePanel;
        }

        private Label MakeReadout(string text, Point location, Color color)
        {
            Label readout = new Label();
            readout.Text = text;
            readout.ForeColor = color;
            readout.BackColor = Color.FromArgb(13, 23, 38);
            readout.Font = new Font("Consolas", 12f, FontStyle.Bold);
            readout.Location = location;
            readout.Size = new Size(186, 64);
            return readout;
        }

        protected override void OnShown(EventArgs shownArgs)
        {
            base.OnShown(shownArgs);
            if (Width < MinimumSize.Width || Height < MinimumSize.Height) Size = new Size(1280, 800); /* Windows restored a smaller window */
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (identityLabel == null) return; /* form can resize before the toolbar exists */
            LayoutIdentityLabel();
        }

        private void ToolbarPanel_Resize(object sender, EventArgs e)
        {
            LayoutIdentityLabel();
        }

        private void LayoutIdentityLabel()
        {
            if (identityLabel == null || toolbarPanel == null) return;
            identityLabel.Width = Math.Max(40, toolbarPanel.ClientSize.Width - identityLabel.Left - 12);
        }

        private void RefreshButton_Click(object sender, EventArgs e)
        {
            RefreshPorts();
            if (!meterLink.IsOpen) ShowMeterDiskNote();
        }

        private void ConnectButton_Click(object sender, EventArgs e)
        {
            if (meterLink.IsOpen)
            {
                CloseMeter();
                return;
            }

            string portName = portCombo.SelectedItem as string;
            if (string.IsNullOrEmpty(portName)) return;
            if (portName.StartsWith("(", StringComparison.Ordinal)) return; /* placeholder, not a port */

            UseWaitCursor = true;
            try
            {
                string identity = meterLink.Identify(portName);
                connectButton.Text = "Disconnect";
                identityLabel.Text = identity;
                scopeScreen.StatusText = "waiting for frames...";
                statusLabel.Text = "Connected on " + portName + ". Reading the live trace.";
                ApplyLinkColor();
                screenTimer.Start();
            }
            catch (Exception ex)
            {
                CloseMeter();
                statusLabel.Text = "Connect failed: " + ex.Message;
                scopeScreen.StatusText = "Not connected";
            }
            finally
            {
                UseWaitCursor = false;
            }
        }

        private void CloseMeter()
        {
            screenTimer.Stop();
            meterLink.Close();
            connectButton.Text = "Connect";
            identityLabel.Text = "Not connected.";
            scopeScreen.ClearTraces();
            scopeScreen.StatusText = "Not connected";
            ClearReadouts();
            statusLabel.Text = "Disconnected. The meter was not reconfigured.";
            ApplyLinkColor();
        }

        private void ApplyLinkColor()
        {
            string scopePort = MeterPresence.FindScopePort();
            bool enumerated = scopePort.Length > 0;
            bool connected = meterLink.IsOpen;
            if (enumerated && !connected) SelectPort(scopePort);
            if (connected) connectButton.BackColor = Color.LimeGreen;
            else if (enumerated) connectButton.BackColor = Color.Yellow;
            else connectButton.BackColor = SystemColors.Control;
            connectButton.ForeColor = Color.Black;
        }

        private void SelectPort(string portName)
        {
            for (int portIndex = 0; portIndex < portCombo.Items.Count; portIndex++)
            {
                if (string.Equals(portCombo.Items[portIndex] as string, portName, StringComparison.OrdinalIgnoreCase))
                {
                    portCombo.SelectedIndex = portIndex;
                    return;
                }
            }
        }

        private void ScreenTimer_Tick(object sender, EventArgs e)
        {
            if (!meterLink.IsOpen) return;
            if (Interlocked.Exchange(ref screenReadBusy, 1) == 1) return; /* previous screen read still running */
            ThreadPool.QueueUserWorkItem(ReadScreenWorker);
        }

        private void ReadScreenWorker(object state)
        {
            try
            {
                byte[] payload = meterLink.ReadWaveform();
                List<ScopeTrace> traces = Waveform.Parse(payload);
                if (IsDisposed || !meterLink.IsOpen) return;
                BeginInvoke(new Action<List<ScopeTrace>>(ShowLiveTraces), traces);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && meterLink.IsOpen) BeginInvoke(new Action<string>(ShowScreenError), ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref screenReadBusy, 0);
            }
        }

        private void ShowLiveTraces(List<ScopeTrace> traces)
        {
            if (IsDisposed || !meterLink.IsOpen) return;
            if (traces == null) traces = new List<ScopeTrace>();
            scopeScreen.ShowTraces(traces);
            scopeScreen.StatusText = string.Empty;
            timebaseLabel.Text = "Timebase\r\n" + Waveform.TimebaseText(traces);
            channelOneLabel.Text = Waveform.ChannelCard(traces, 0);
            channelTwoLabel.Text = Waveform.ChannelCard(traces, 1);
            measureLabel.Text = Waveform.MeasureBar(traces);
            int pointCount = 0;
            foreach (ScopeTrace trace in traces)
            {
                if (trace != null && trace.LowVolts != null && trace.LowVolts.Length > pointCount) pointCount = trace.LowVolts.Length;
            }
            statusLabel.Text = "Live trace on " + meterLink.PortName + ", " + pointCount.ToString() + " points.";
        }

        private void ClearReadouts()
        {
            if (timebaseLabel != null) timebaseLabel.Text = "Timebase\r\n—";
            if (channelOneLabel != null) channelOneLabel.Text = "CH1\r\n—";
            if (channelTwoLabel != null) channelTwoLabel.Text = "CH2\r\n—";
            if (measureLabel != null) measureLabel.Text = "Waiting for a frame.";
        }

        private void ShowScreenError(string message)
        {
            if (IsDisposed) return;
            statusLabel.Text = "Trace read failed: " + message;
        }

        private void RefreshPorts()
        {
            string selectedName = portCombo.SelectedItem as string;
            string[] portNames = SerialPort.GetPortNames();
            Array.Sort(portNames, StringComparer.OrdinalIgnoreCase);
            portCombo.Items.Clear();
            if (portNames.Length == 0)
            {
                portCombo.Items.Add("(no COM ports)");
                portCombo.SelectedIndex = 0;
                if (!meterLink.IsOpen) connectButton.Enabled = false;
                return;
            }

            connectButton.Enabled = true;
            int selectedIndex = 0;
            for (int portIndex = 0; portIndex < portNames.Length; portIndex++)
            {
                portCombo.Items.Add(portNames[portIndex]);
                if (string.Equals(portNames[portIndex], selectedName, StringComparison.OrdinalIgnoreCase)) selectedIndex = portIndex;
            }
            portCombo.SelectedIndex = selectedIndex;
        }

        private void ShowMeterDiskNote()
        {
            string pictureFolder = FindMeterPictureFolder();
            if (pictureFolder.Length == 0)
            {
                statusLabel.Text = "Pick the meter's COM port. Connect sends *IDN? only.";
                return;
            }
            statusLabel.Text = "Saved pictures are on " + pictureFolder + ". Live view uses the COM port. This app does not write to that disk.";
        }

        private static string FindMeterPictureFolder()
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                if (drive.DriveType != DriveType.Removable) continue;
                string pictureFolder = Path.Combine(drive.RootDirectory.FullName, "pic");
                if (Directory.Exists(pictureFolder)) return pictureFolder;
            }
            return string.Empty;
        }

        private void HeartbeatTimer_Tick(object sender, EventArgs e)
        {
            WriteHeartbeat();
            if (!meterLink.IsOpen) RefreshPorts();
            ApplyLinkColor();
        }

        private static void WriteHeartbeat()
        {
            string heartbeatPath = Path.Combine(Path.GetTempPath(), "ZoyiScope.heartbeat");
            try
            {
                File.WriteAllText(heartbeatPath, DateTime.UtcNow.ToString("o"));
            }
            catch (Exception)
            {
                // a failed heartbeat must not close the window
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            screenTimer.Stop();
            screenTimer.Dispose();
            heartbeatTimer.Stop();
            heartbeatTimer.Dispose();
            meterLink.Dispose();
            base.OnFormClosed(e);
        }
    }
}
