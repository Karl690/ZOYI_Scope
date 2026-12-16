using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Windows.Forms;

namespace ZoyiScope
{
    // The whole ZT-703S (OpenOSC) scope in one control: port bar, live screen, soft keys, status line.
    // Drop it on any form and set Dock = Fill. It talks to the meter only after the user presses Connect.
    // Keys: Up/Down step the selected channel's volts/div, Left/Right step the timebase,
    // Space toggles Live/Hold (PC side only), Ctrl+S saves a capture.
    public partial class ZoyiScopeControl : UserControl
    {
        private readonly MeterLink meterLink = new MeterLink();
        private readonly System.Windows.Forms.Timer presenceTimer; // finds the meter's COM port once a second
        private readonly System.Windows.Forms.Timer screenTimer; // asks for the live trace
        private int screenReadBusy;
        private bool holding;
        private int selectedChannel = 1; /* 1 or 2, the channel the Up/Down keys change */
        private string meterIdentity = string.Empty;
        private DateTime lastTimebaseRead = DateTime.MinValue; /* worker thread only */
        private int wheelRemainder; /* Ctrl + wheel delta not yet turned into a timebase step */
        private volatile bool windowDirty = true; /* re-read the meter's screen window before the next frame */

        private Panel toolbarPanel;
        private ComboBox portCombo;
        private Button connectButton;
        private Button snapshotButton;
        private Label statusLabel;
        private ScopeScreen scopeScreen;
        private SoftKey channelOneKey;
        private SoftKey channelTwoKey;
        private SoftKey timebaseKey;
        private SoftKey acquireKey;
        private SoftKey captureKey;
        private TableLayoutPanel scopeKeysPanel;
        private ToolTip toolTip;

        public ZoyiScopeControl()
        {
            DoubleBuffered = true;
            BackColor = ScopeTheme.Background;
            ForeColor = ScopeTheme.Text;
            Font = new Font("Segoe UI", 9.5f);

            BuildControls();

            presenceTimer = new System.Windows.Forms.Timer();
            presenceTimer.Interval = 1000;
            presenceTimer.Tick += PresenceTimer_Tick;

            screenTimer = new System.Windows.Forms.Timer();
            screenTimer.Interval = 400;
            screenTimer.Tick += ScreenTimer_Tick;

            CaptureFolder = CaptureFiles.DefaultFolder();
        }

        /// <summary>Folder for Capture (PNG + CSV). Default: Documents\ZoyiScope.</summary>
        [Category("Behavior")]
        [Description("Folder where Capture writes the PNG and CSV files.")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string CaptureFolder { get; set; }

        [Browsable(false)]
        public bool IsConnected
        {
            get { return meterLink.IsOpen; }
        }

        /// <summary>Raised after a capture is written. The argument is the PNG path.</summary>
        public event EventHandler<string> CaptureSaved;

        /// <summary>Raised after Connect (the meter's *IDN? reply) and after Disconnect (empty).</summary>
        public event EventHandler<string> MeterIdentityChanged;

        [Browsable(false)]
        public string MeterIdentity
        {
            get { return meterIdentity; }
        }

        private void BuildControls()
        {
            toolTip = new ToolTip();

            toolbarPanel = new Panel();
            toolbarPanel.Height = 48;
            toolbarPanel.Dock = DockStyle.Top;
            toolbarPanel.BackColor = ScopeTheme.Panel;
            toolbarPanel.Paint += ToolbarPanel_Paint;

            Label brandLabel = new Label();
            brandLabel.Text = "ZT-703S";
            brandLabel.Font = new Font("Segoe UI Semibold", 12f);
            brandLabel.ForeColor = ScopeTheme.Channel1;
            brandLabel.AutoSize = true;
            brandLabel.Location = new Point(14, 12);

            Label portLabel = new Label();
            portLabel.Text = "Port";
            portLabel.ForeColor = ScopeTheme.TextDim;
            portLabel.AutoSize = true;
            portLabel.Location = new Point(112, 15);

            portCombo = new ComboBox();
            portCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            portCombo.FlatStyle = FlatStyle.Flat;
            portCombo.BackColor = ScopeTheme.PanelRaised;
            portCombo.ForeColor = ScopeTheme.Text;
            portCombo.Location = new Point(146, 11);
            portCombo.Width = 120;
            portCombo.DrawMode = DrawMode.OwnerDrawFixed; /* a flat ComboBox still paints white unless we draw the items */
            portCombo.ItemHeight = 20;
            portCombo.DrawItem += PortCombo_DrawItem;

            connectButton = MakeToolbarButton("Connect", new Point(316, 9), new Size(116, 30));
            connectButton.Font = new Font("Segoe UI Semibold", 9.5f);
            connectButton.Click += ConnectButton_Click;
            toolTip.SetToolTip(connectButton, "Connect sends *IDN? only. It does not change meter settings.");

            snapshotButton = MakeToolbarButton("", new Point(444, 9), new Size(44, 30)); /* Camera icon */
            snapshotButton.Font = new Font("Segoe MDL2 Assets", 12f);
            snapshotButton.Click += SnapshotButton_Click;
            snapshotButton.MouseUp += SnapshotButton_MouseUp;
            toolTip.SetToolTip(snapshotButton, "Left click: snapshot to Pictures\\Scope\\pic####.png. Right click: open that folder.");

            toolbarPanel.Controls.Add(brandLabel);
            toolbarPanel.Controls.Add(portLabel);
            toolbarPanel.Controls.Add(portCombo);
            toolbarPanel.Controls.Add(connectButton);
            BuildDmmControls();
            BuildGenControls();
            toolbarPanel.Controls.Add(scopeModeButton);
            toolbarPanel.Controls.Add(dmmModeButton);
            toolbarPanel.Controls.Add(sigModeButton);
            toolbarPanel.Controls.Add(dmmFunctionCombo);
            toolbarPanel.Controls.Add(genWaveCombo);
            toolbarPanel.Controls.Add(genFrequencyBox);
            toolbarPanel.Controls.Add(snapshotButton);
            toolbarPanel.Resize += ToolbarPanel_Resize;

            scopeScreen = new ScopeScreen();
            scopeScreen.Dock = DockStyle.Fill;
            scopeScreen.MouseWheel += ScopeScreen_MouseWheel;
            scopeScreen.TriggerPositionChanged += ScopeScreen_TriggerPositionChanged;
            toolTip.SetToolTip(scopeScreen, "Ctrl + mouse wheel: zoom the timebase. Drag the orange trigger arrow to move the view.");

            TableLayoutPanel keysPanel = new TableLayoutPanel();
            scopeKeysPanel = keysPanel;
            keysPanel.Dock = DockStyle.Bottom;
            keysPanel.Height = S(70);
            keysPanel.BackColor = ScopeTheme.Background;
            keysPanel.Padding = new Padding(S(6), S(4), S(6), S(6));
            keysPanel.ColumnCount = 5;
            keysPanel.RowCount = 1;
            keysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23f));
            keysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23f));
            keysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23f));
            keysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 15.5f));
            keysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 15.5f));
            keysPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            channelOneKey = MakeKey("Scale CH1", "—", ScopeTheme.Channel1, true);
            channelOneKey.Activated += ChannelOneKey_Activated;
            channelOneKey.StepLower += ChannelOneKey_StepLower;
            channelOneKey.StepUpper += ChannelOneKey_StepUpper;
            toolTip.SetToolTip(channelOneKey, "▼ smaller volts/div (zoom in), ▲ larger. Click the tile to select CH1 for the Up/Down keys.");

            channelTwoKey = MakeKey("Scale CH2", "—", ScopeTheme.Channel2, true);
            channelTwoKey.Activated += ChannelTwoKey_Activated;
            channelTwoKey.StepLower += ChannelTwoKey_StepLower;
            channelTwoKey.StepUpper += ChannelTwoKey_StepUpper;
            toolTip.SetToolTip(channelTwoKey, "▼ smaller volts/div (zoom in), ▲ larger. Click the tile to select CH2 for the Up/Down keys.");

            timebaseKey = MakeKey("Timebase", "—", ScopeTheme.Text, true);
            timebaseKey.SetGlyphs("◀", "▶");
            timebaseKey.StepLower += TimebaseKey_StepLower;
            timebaseKey.StepUpper += TimebaseKey_StepUpper;
            toolTip.SetToolTip(timebaseKey, "◀ faster (smaller time/div), ▶ slower. Left/Right arrow keys do the same.");

            acquireKey = MakeKey("Acquire", "Live", ScopeTheme.Live, false);
            acquireKey.Activated += AcquireKey_Activated;
            toolTip.SetToolTip(acquireKey, "Freeze the PC view (Space). The meter keeps running.");

            captureKey = MakeKey("Capture", "PNG + CSV", ScopeTheme.Trigger, false);
            captureKey.Activated += CaptureKey_Activated;
            toolTip.SetToolTip(captureKey, "Save the screen and the waveform data (Ctrl+S).");

            keysPanel.Controls.Add(channelOneKey, 0, 0);
            keysPanel.Controls.Add(channelTwoKey, 1, 0);
            keysPanel.Controls.Add(timebaseKey, 2, 0);
            keysPanel.Controls.Add(acquireKey, 3, 0);
            keysPanel.Controls.Add(captureKey, 4, 0);

            statusLabel = new Label();
            statusLabel.Dock = DockStyle.Bottom;
            statusLabel.Height = S(26);
            statusLabel.ForeColor = ScopeTheme.TextDim;
            statusLabel.BackColor = ScopeTheme.Panel;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusLabel.Padding = new Padding(10, 0, 10, 0);
            statusLabel.AutoEllipsis = true;

            /* the last control added docks first, so the status line ends up at the very bottom */
            Controls.Add(scopeScreen);
            Controls.Add(dmmScreen);
            Controls.Add(genScreen);
            Controls.Add(keysPanel);
            Controls.Add(dmmKeysPanel);
            Controls.Add(genKeysPanel);
            Controls.Add(statusLabel);
            Controls.Add(toolbarPanel);
            LayoutToolbar();
            UpdateSelection();
        }

        private SoftKey MakeKey(string title, string value, Color accent, bool arrows)
        {
            SoftKey key = new SoftKey();
            key.Title = title;
            key.ValueText = value;
            key.Accent = accent;
            key.ShowArrows = arrows;
            key.Dock = DockStyle.Fill;
            key.Margin = new Padding(4, 2, 4, 2);
            key.BackColor = ScopeTheme.Background;
            return key;
        }

        private static Button MakeToolbarButton(string text, Point location, Size size)
        {
            Button button = new Button();
            button.Text = text;
            button.Location = location;
            button.Size = size;
            button.FlatStyle = FlatStyle.Flat; /* BackColor is ignored while visual styles paint the button */
            button.FlatAppearance.BorderColor = ScopeTheme.Border;
            button.FlatAppearance.MouseOverBackColor = ScopeTheme.PanelHover;
            button.BackColor = ScopeTheme.PanelRaised;
            button.ForeColor = ScopeTheme.Text;
            button.Cursor = Cursors.Hand;
            return button;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (DesignMode || LicenseManager.UsageMode == LicenseUsageMode.Designtime) return; /* no WMI or ports in the designer */
            RefreshPorts();
            ApplyLinkState();
            ShowMeterDiskNote();
            presenceTimer.Start();
            StartAutoConnect();
        }

        // ---------- keyboard ----------

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (portCombo.Focused) return base.ProcessCmdKey(ref msg, keyData); /* arrows pick a port there */
            if (genFrequencyBox.Focused) return base.ProcessCmdKey(ref msg, keyData); /* typing a frequency */
            if (shownView == ViewDmm && keyData == (Keys.Control | Keys.S))
            {
                SaveDmmLog();
                return true;
            }
            if (shownView != ViewScope) return base.ProcessCmdKey(ref msg, keyData); /* scope keys only in the scope view */
            switch (keyData)
            {
                case Keys.Up:
                    StepChannel(selectedChannel, 1);
                    return true;
                case Keys.Down:
                    StepChannel(selectedChannel, -1);
                    return true;
                case Keys.Left:
                    StepTimebase(-1);
                    return true;
                case Keys.Right:
                    StepTimebase(1);
                    return true;
                case Keys.Space:
                    ToggleHold();
                    return true;
                case Keys.Control | Keys.S:
                    SaveCapture();
                    return true;
                case Keys.D1:
                    SelectChannel(1);
                    return true;
                case Keys.D2:
                    SelectChannel(2);
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ---------- soft keys ----------

        private void ChannelOneKey_Activated(object sender, EventArgs e) { SelectChannel(1); }
        private void ChannelOneKey_StepLower(object sender, EventArgs e) { SelectChannel(1); StepChannel(1, -1); }
        private void ChannelOneKey_StepUpper(object sender, EventArgs e) { SelectChannel(1); StepChannel(1, 1); }
        private void ChannelTwoKey_Activated(object sender, EventArgs e) { SelectChannel(2); }
        private void ChannelTwoKey_StepLower(object sender, EventArgs e) { SelectChannel(2); StepChannel(2, -1); }
        private void ChannelTwoKey_StepUpper(object sender, EventArgs e) { SelectChannel(2); StepChannel(2, 1); }
        private void TimebaseKey_StepLower(object sender, EventArgs e) { StepTimebase(-1); /* faster */ }
        private void TimebaseKey_StepUpper(object sender, EventArgs e) { StepTimebase(1); /* slower */ }
        private void AcquireKey_Activated(object sender, EventArgs e) { ToggleHold(); }
        private void CaptureKey_Activated(object sender, EventArgs e) { SaveCapture(); }

        // Ctrl + wheel over the screen steps the meter's timebase, one ladder step per wheel notch.
        // Wheel up zooms in (faster, like ◀), wheel down zooms out (like ▶). TIM:SCAL keeps the meter's
        // trigger offset, so the view zooms about trigger zero. Touchpads send small deltas, so they add up.
        private void ScopeScreen_MouseWheel(object sender, MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != Keys.Control)
            {
                wheelRemainder = 0;
                return;
            }
            HandledMouseEventArgs handledArgs = e as HandledMouseEventArgs;
            if (handledArgs != null) handledArgs.Handled = true;
            wheelRemainder += e.Delta;
            while (wheelRemainder >= SystemInformation.MouseWheelScrollDelta)
            {
                wheelRemainder -= SystemInformation.MouseWheelScrollDelta;
                StepTimebase(-1);
            }
            while (wheelRemainder <= -SystemInformation.MouseWheelScrollDelta)
            {
                wheelRemainder += SystemInformation.MouseWheelScrollDelta;
                StepTimebase(1);
            }
        }

        // The trigger arrow was dropped at percent of the screen: move the meter's horizontal position there.
        private void ScopeScreen_TriggerPositionChanged(object sender, double percent)
        {
            if (!meterLink.IsOpen)
            {
                statusLabel.Text = "Connect first. The trigger position was not changed.";
                return;
            }
            try
            {
                double offset = meterLink.SetTriggerPosition(percent);
                windowDirty = true; /* the screen now covers a different stretch of the record */
                statusLabel.Text = "Trigger at " + percent.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    + " % of the screen (TIM:OFFS " + Waveform.FormatTime(offset) + ").";
            }
            catch (Exception ex)
            {
                statusLabel.Text = "Trigger position was not changed: " + ex.Message;
            }
        }

        private void SelectChannel(int channel)
        {
            selectedChannel = channel == 2 ? 2 : 1;
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            channelOneKey.Selected = selectedChannel == 1;
            channelTwoKey.Selected = selectedChannel == 2;
        }

        private void StepChannel(int channel, int direction)
        {
            if (!meterLink.IsOpen)
            {
                statusLabel.Text = "Connect first. The scale was not changed.";
                return;
            }
            try
            {
                double voltsPerDivision = meterLink.StepChannelScale(channel, direction);
                SoftKey key = channel == 1 ? channelOneKey : channelTwoKey;
                key.ValueText = Waveform.FormatVolts(voltsPerDivision) + "/div";
                statusLabel.Text = "CH" + channel.ToString() + " set to " + Waveform.FormatVolts(voltsPerDivision) + "/div.";
            }
            catch (Exception ex)
            {
                statusLabel.Text = "Scale was not changed: " + ex.Message;
            }
        }

        private void StepTimebase(int direction)
        {
            if (!meterLink.IsOpen)
            {
                statusLabel.Text = "Connect first. The timebase was not changed.";
                return;
            }
            try
            {
                double secondsPerDivision = meterLink.StepTimebase(direction);
                scopeScreen.SecondsPerDivision = secondsPerDivision;
                windowDirty = true; /* the screen covers a new stretch of the record */
                timebaseKey.ValueText = Waveform.FormatTime(secondsPerDivision) + "/div";
                statusLabel.Text = "Timebase set to " + Waveform.FormatTime(secondsPerDivision) + "/div.";
            }
            catch (Exception ex)
            {
                statusLabel.Text = "Timebase was not changed: " + ex.Message;
            }
        }

        private void ToggleHold()
        {
            if (!meterLink.IsOpen)
            {
                statusLabel.Text = "Connect first.";
                return;
            }
            holding = !holding;
            acquireKey.ValueText = holding ? "Hold" : "Live";
            acquireKey.Accent = holding ? ScopeTheme.Hold : ScopeTheme.Live;
            acquireKey.Selected = holding;
            scopeScreen.State = holding ? ScreenState.Hold : (scopeScreen.Traces.Count > 0 ? ScreenState.Live : ScreenState.Waiting);
            statusLabel.Text = holding
                ? "Hold: the PC view is frozen. The meter keeps running. Capture saves this frame."
                : "Live: reading the trace again.";
        }

        // Saves the current PC view as PNG and the trace points as CSV. Returns the PNG path, or null.
        public string SaveCapture()
        {
            IList<ScopeTrace> traces = scopeScreen.Traces;
            if (traces.Count == 0)
            {
                statusLabel.Text = "No trace to save yet.";
                return null;
            }
            try
            {
                string folder = string.IsNullOrEmpty(CaptureFolder) ? CaptureFiles.DefaultFolder() : CaptureFolder;
                Directory.CreateDirectory(folder);
                DateTime when = scopeScreen.LastFrame == DateTime.MinValue ? DateTime.Now : scopeScreen.LastFrame;
                string baseName = "ZT703S_" + when.ToString("yyyyMMdd_HHmmss");
                string pngPath = Path.Combine(folder, baseName + ".png");
                string csvPath = Path.Combine(folder, baseName + ".csv");
                int suffix = 2;
                while (File.Exists(pngPath) || File.Exists(csvPath))
                {
                    pngPath = Path.Combine(folder, baseName + "_" + suffix.ToString() + ".png");
                    csvPath = Path.Combine(folder, baseName + "_" + suffix.ToString() + ".csv");
                    suffix++;
                }
                using (Bitmap image = scopeScreen.RenderBitmap(Math.Max(1280, scopeScreen.Width), Math.Max(720, scopeScreen.Height)))
                {
                    image.Save(pngPath, ImageFormat.Png);
                }
                CaptureFiles.SaveCsv(csvPath, traces, meterIdentity, when, scopeScreen.SecondsPerDivision);
                statusLabel.Text = "Saved " + Path.GetFileName(pngPath) + " and " + Path.GetFileName(csvPath) + " in " + folder;
                if (CaptureSaved != null) CaptureSaved(this, pngPath);
                return pngPath;
            }
            catch (Exception ex)
            {
                statusLabel.Text = "Capture was not saved: " + ex.Message;
                return null;
            }
        }

        // ---------- connection ----------

        private void ConnectButton_Click(object sender, EventArgs e)
        {
            StopAutoConnect(); /* the user took over */
            if (meterLink.IsOpen)
            {
                Disconnect();
                return;
            }
            string portName = portCombo.SelectedItem as string;
            if (string.IsNullOrEmpty(portName)) return;
            if (portName.StartsWith("(", StringComparison.Ordinal)) return; /* placeholder, not a port */
            Connect(portName);
        }

        /// <summary>Opens the port and sends *IDN? only. Returns true when the meter answered.</summary>
        public bool Connect(string portName)
        {
            UseWaitCursor = true;
            try
            {
                meterIdentity = meterLink.Identify(portName);
                SetIdentity(meterIdentity);
                holding = false;
                acquireKey.ValueText = "Live";
                acquireKey.Accent = ScopeTheme.Live;
                acquireKey.Selected = false;
                scopeScreen.PortText = portName;
                scopeScreen.State = ScreenState.Waiting;
                scopeScreen.StatusText = "waiting for frames...";
                statusLabel.Text = "Connected on " + portName + ". Reading the live trace.";
                SaveLastPort(portName);
                StartViewAfterConnect();
                ApplyLinkState();
                screenTimer.Start();
                return true;
            }
            catch (Exception ex)
            {
                Disconnect();
                statusLabel.Text = "Connect failed: " + ex.Message;
                return false;
            }
            finally
            {
                UseWaitCursor = false;
            }
        }

        public void Disconnect()
        {
            screenTimer.Stop();
            pendingMode = null;
            LeaveParallelMode();
            meterLink.Close();
            activeView = ViewScope;
            ClearDmm();
            ClearGen();
            holding = false;
            meterIdentity = string.Empty;
            SetIdentity(string.Empty);
            scopeScreen.ClearTraces();
            scopeScreen.SecondsPerDivision = 0;
            lastTimebaseRead = DateTime.MinValue;
            windowDirty = true;
            scopeScreen.PortText = string.Empty;
            scopeScreen.State = ScreenState.Offline;
            scopeScreen.StatusText = "Not connected";
            ClearReadouts();
            statusLabel.Text = "Disconnected. The meter was not reconfigured.";
            ApplyLinkState();
        }

        private void ApplyLinkState()
        {
            string scopePort = MeterPresence.FindScopePort();
            bool enumerated = scopePort.Length > 0;
            bool connected = meterLink.IsOpen;
            if (enumerated && !connected) SelectPort(scopePort);

            if (connected)
            {
                connectButton.Text = "Disconnect";
                connectButton.BackColor = ScopeTheme.Live;
                connectButton.ForeColor = ScopeTheme.Ink;
                connectButton.FlatAppearance.MouseOverBackColor = ScopeTheme.Blend(ScopeTheme.Live, Color.White, 0.85f);
            }
            else if (enumerated)
            {
                connectButton.Text = "Connect";
                connectButton.BackColor = ScopeTheme.Wait; /* meter is on USB, not opened yet */
                connectButton.ForeColor = ScopeTheme.Ink;
                connectButton.FlatAppearance.MouseOverBackColor = ScopeTheme.Blend(ScopeTheme.Wait, Color.White, 0.85f);
            }
            else
            {
                connectButton.Text = "Connect";
                connectButton.BackColor = ScopeTheme.PanelRaised;
                connectButton.ForeColor = ScopeTheme.Text;
                connectButton.FlatAppearance.MouseOverBackColor = ScopeTheme.PanelHover;
            }

            channelOneKey.Enabled = connected;
            channelTwoKey.Enabled = connected;
            timebaseKey.Enabled = connected;
            acquireKey.Enabled = connected;
            dmmFunctionKey.Enabled = connected;
            dmmRangeKey.Enabled = connected;
            dmmHoldKey.Enabled = connected;
            dmmRelKey.Enabled = connected;
            dmmResetKey.Enabled = connected;
            dmmFunctionCombo.Enabled = connected;
            portCombo.Enabled = !connected;
            genWaveKey.Enabled = connected;
            genFrequencyKey.Enabled = connected;
            genDutyKey.Enabled = connected;
            genOutputKey.Enabled = connected;
            genWaveCombo.Enabled = connected;
            genFrequencyBox.Enabled = connected;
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

        private void PresenceTimer_Tick(object sender, EventArgs e)
        {
            if (!meterLink.IsOpen) RefreshPorts();
            ApplyLinkState();
        }

        // ---------- live trace ----------

        private void ScreenTimer_Tick(object sender, EventArgs e)
        {
            if (!meterLink.IsOpen) return;
            if (holding && activeView == ViewScope && pendingMode == null) return;
            if (Interlocked.Exchange(ref screenReadBusy, 1) == 1) return; /* previous read still running */
            ThreadPool.QueueUserWorkItem(ReadScreenWorker);
        }

        private void ReadScreenWorker(object state)
        {
            try
            {
                string mode = pendingMode;
                if (mode != null)
                {
                    pendingMode = null;
                    if (!ApplyMeterMode(mode)) return;
                }
                if (activeView == ViewDmm)
                {
                    PollDmm();
                    return;
                }
                if (activeView == ViewGen)
                {
                    PollGen();
                    return;
                }
                double secondsPerDivision = 0; /* 0 = not read this frame */
                if (windowDirty || DateTime.UtcNow - lastTimebaseRead > TimeSpan.FromSeconds(2))
                {
                    /* every 2 s also catches a timebase or trigger position changed with the meter's own keys */
                    lastTimebaseRead = DateTime.UtcNow;
                    windowDirty = false;
                    try
                    {
                        ScreenWindow window = meterLink.SelectScreenWindow();
                        secondsPerDivision = window.SecondsPerDivision;
                    }
                    catch (Exception ex)
                    {
                        // keep the last window; the trace still shows
                        if (!IsDisposed && meterLink.IsOpen) BeginInvoke(new Action<string>(ShowScreenError), "screen window: " + ex.Message);
                    }
                }
                byte[] payload = meterLink.ReadWaveform();
                List<ScopeTrace> traces = Waveform.Parse(payload);
                if (IsDisposed || !meterLink.IsOpen) return;
                BeginInvoke(new Action<List<ScopeTrace>, double>(ShowLiveTraces), traces, secondsPerDivision);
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

        private void ShowLiveTraces(List<ScopeTrace> traces, double secondsPerDivision)
        {
            if (IsDisposed || !meterLink.IsOpen || holding || activeView != ViewScope) return; /* a frame in flight when Hold or DMM was pressed */
            if (traces == null) traces = new List<ScopeTrace>();
            if (secondsPerDivision > 0) scopeScreen.SecondsPerDivision = secondsPerDivision;
            scopeScreen.ShowTraces(traces);
            scopeScreen.StatusText = string.Empty;
            scopeScreen.State = traces.Count > 0 ? ScreenState.Live : ScreenState.Waiting;
            timebaseKey.ValueText = scopeScreen.TimebaseLabel();
            channelOneKey.ValueText = Waveform.ScaleText(traces, 0);
            channelTwoKey.ValueText = Waveform.ScaleText(traces, 1);
            statusLabel.Text = "Live trace on " + meterLink.PortName + ".";
        }

        private void ShowScreenError(string message)
        {
            if (IsDisposed) return;
            statusLabel.Text = "Trace read failed: " + message;
        }

        private void ClearReadouts()
        {
            channelOneKey.ValueText = "—";
            channelTwoKey.ValueText = "—";
            timebaseKey.ValueText = "—";
            acquireKey.ValueText = "Live";
            acquireKey.Accent = ScopeTheme.Live;
            acquireKey.Selected = false;
        }

        private void ShowMeterDiskNote()
        {
            string pictureFolder = FindMeterPictureFolder();
            if (pictureFolder.Length == 0)
            {
                statusLabel.Text = "Pick the meter's COM port and press Connect. Connect sends *IDN? only.";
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

        // ---------- layout ----------

        private void ToolbarPanel_Resize(object sender, EventArgs e)
        {
            LayoutToolbar();
        }

        private int S(int pixels)
        {
            return ScopeTheme.Scale(this, pixels);
        }

        // Places the toolbar items left to right from their real sizes, so the bar holds at 125 % / 150 % scaling.
        private void LayoutToolbar()
        {
            if (snapshotButton == null || toolbarPanel == null) return;
            int barHeight = S(48);
            if (toolbarPanel.Height != barHeight) toolbarPanel.Height = barHeight;
            int buttonHeight = S(30);
            int x = S(14);
            foreach (Control item in toolbarPanel.Controls)
            {
                if (item == snapshotButton) continue; /* placed at the right edge below */
                if (item == dmmFunctionCombo && shownView != ViewDmm) continue; /* DMM view only */
                if ((item == genWaveCombo || item == genFrequencyBox) && shownView != ViewGen) continue; /* SIG view only */
                if (item is Button)
                {
                    int textWidth = TextRenderer.MeasureText(item.Text, item.Font).Width;
                    bool modeButton = item == scopeModeButton || item == dmmModeButton || item == sigModeButton;
                    int minimum = modeButton ? S(72) : S(96); /* Connect / Disconnect: 96 */
                    if (item == dmmModeButton || item == sigModeButton) x -= S(8); /* Scope | DMM | SIG read as one switch */
                    if (item == scopeModeButton) x += S(10);
                    item.Size = new Size(Math.Max(minimum, textWidth + (modeButton ? S(24) : S(16))), buttonHeight);
                }
                else if (item == portCombo)
                {
                    portCombo.ItemHeight = portCombo.Font.Height + S(4);
                    portCombo.Width = S(120);
                }
                else if (item == dmmFunctionCombo)
                {
                    dmmFunctionCombo.ItemHeight = dmmFunctionCombo.Font.Height + S(4);
                    dmmFunctionCombo.Width = S(150);
                    x += S(6);
                }
                else if (item == genWaveCombo)
                {
                    genWaveCombo.ItemHeight = genWaveCombo.Font.Height + S(4);
                    genWaveCombo.Width = S(120);
                    x += S(6);
                }
                else if (item == genFrequencyBox)
                {
                    genFrequencyBox.Width = S(110);
                }
                item.Left = x;
                item.Top = (barHeight - item.Height) / 2;
                x = item.Right + (item is Label ? S(8) : S(10));
                if (item is Label && item.Text == "ZT-703S") x += S(14); /* gap after the brand */
            }
            snapshotButton.Size = new Size(S(44), buttonHeight);
            snapshotButton.Top = (barHeight - buttonHeight) / 2;
            snapshotButton.Left = Math.Max(x, toolbarPanel.ClientSize.Width - snapshotButton.Width - S(14));
        }

        // Saves the whole scope (bar, screen, soft keys, status line) as Pictures\Scope\pic####.png,
        // the next free number. Returns the path, or null when nothing was saved.
        public string SaveSnapshot()
        {
            try
            {
                string folder = SnapshotFolder();
                Directory.CreateDirectory(folder);
                int next = 1;
                foreach (string existing in Directory.GetFiles(folder, "pic*.png"))
                {
                    string digits = Path.GetFileNameWithoutExtension(existing).Substring(3);
                    int number;
                    if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number >= next) next = number + 1;
                }
                string path = Path.Combine(folder, "pic" + next.ToString("0000", CultureInfo.InvariantCulture) + ".png");
                using (Bitmap image = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height)))
                {
                    DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                    image.Save(path, ImageFormat.Png);
                }
                statusLabel.Text = "Snapshot saved: " + path;
                return path;
            }
            catch (Exception ex)
            {
                statusLabel.Text = "Snapshot was not saved: " + ex.Message;
                return null;
            }
        }

        public static string SnapshotFolder()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Scope");
        }

        private void SnapshotButton_Click(object sender, EventArgs e)
        {
            SaveSnapshot(); /* Click fires for the left button only */
        }

        // Right click on the camera: open the snapshot folder in Explorer.
        private void SnapshotButton_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            try
            {
                string folder = SnapshotFolder();
                Directory.CreateDirectory(folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
                statusLabel.Text = "Opened " + folder;
            }
            catch (Exception ex)
            {
                statusLabel.Text = "Could not open the snapshot folder: " + ex.Message;
            }
        }

        private void SetIdentity(string identity)
        {
            meterIdentity = identity ?? string.Empty;
            if (MeterIdentityChanged != null) MeterIdentityChanged(this, meterIdentity);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            LayoutToolbar();
            PerformLayout();
        }

        private void PortCombo_DrawItem(object sender, DrawItemEventArgs e)
        {
            bool highlighted = (e.State & DrawItemState.Selected) == DrawItemState.Selected && (e.State & DrawItemState.ComboBoxEdit) == 0;
            Color back = highlighted ? ScopeTheme.PanelHover : ScopeTheme.PanelRaised;
            ComboBox box = (ComboBox)sender;
            Color fore = box.Enabled ? ScopeTheme.Text : ScopeTheme.TextDim;
            using (Brush backBrush = new SolidBrush(back))
            {
                e.Graphics.FillRectangle(backBrush, e.Bounds);
            }
            if (e.Index < 0) return;
            string text = box.Items[e.Index] as string ?? string.Empty;
            Rectangle textBounds = new Rectangle(e.Bounds.Left + 6, e.Bounds.Top, e.Bounds.Width - 6, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, text, box.Font, textBounds, fore, back,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        private void ToolbarPanel_Paint(object sender, PaintEventArgs e)
        {
            using (Pen linePen = new Pen(ScopeTheme.Border))
            {
                e.Graphics.DrawLine(linePen, 0, toolbarPanel.Height - 1, toolbarPanel.Width, toolbarPanel.Height - 1);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                screenTimer.Stop();
                screenTimer.Dispose();
                presenceTimer.Stop();
                presenceTimer.Dispose();
                StopAutoConnect();
                LeaveParallelMode();
                meterLink.Dispose();
                if (toolTip != null) toolTip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
