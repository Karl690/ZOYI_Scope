using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace ZoyiScope
{
    // Multimeter view and the Scope | DMM | SIG switch. Method from zoyi_gui (mainwindow.cpp, dmmpanel.cpp):
    // - From the scope USB profile (*IDN? DS1052), SYST:PAR ON lets one session serve scope, DMM and generator, so
    //   SYST:MODE DMM / GEN / SCOP change only the meter's screen and the COM port stays up.
    //   Parallel mode is turned off again on Disconnect, only when this app turned it on.
    // - Connected while the meter was already in DMM mode (*IDN? XDM1041): DMM view only, no SYST:PAR.
    // - Polls SYST:DMM:RES? every 250 ms, SYST:DMM:STAT? every fourth poll, SYST:DMM:RANG:LIST? when the function changes.
    // - Every meter command goes through the background reader, so a busy meter never freezes the window.
    // - Each new reading also goes into the strip-chart log (DmmLog), in both the Meter and the Chart layout.
    public partial class ZoyiScopeControl
    {
        private const int ViewScope = 0;
        private const int ViewDmm = 1;

        private volatile int activeView = ViewScope;  /* what the background reader polls */
        private volatile string pendingMode;           /* "DMM", "GEN" or "SCOP": switch the meter before the next poll */
        private volatile bool parallelOurs;            /* this app turned SYST:PAR on */
        private bool dmmProfile;                       /* connected with the meter already in DMM mode */
        private int shownView = ViewScope;             /* which panels are on screen */
        private readonly ConcurrentQueue<string> meterCommands = new ConcurrentQueue<string>();
        private int dmmTick;                           /* background reader only */
        private int lastDmmFunction = -1;              /* background reader only */
        private readonly DmmLog dmmLog = new DmmLog(); /* UI thread */

        private Button scopeModeButton;
        private Button dmmModeButton;
        private ComboBox dmmFunctionCombo;
        private DmmScreen dmmScreen;
        private TableLayoutPanel dmmKeysPanel;
        private SoftKey dmmFunctionKey;
        private SoftKey dmmRangeKey;
        private SoftKey dmmHoldKey;
        private SoftKey dmmRelKey;
        private SoftKey dmmResetKey;
        private SoftKey dmmPeriodKey;
        private SoftKey dmmZoomKey;
        private SoftKey dmmClearKey;
        private SoftKey dmmSaveKey;
        private SoftKey dmmViewKey;
        private int dmmWheelRemainder;

        private void BuildDmmControls()
        {
            scopeModeButton = MakeToolbarButton("Scope", new Point(0, 0), new Size(80, 30));
            scopeModeButton.Font = new Font("Segoe UI Semibold", 9.5f);
            scopeModeButton.Click += ScopeModeButton_Click;
            toolTip.SetToolTip(scopeModeButton, "Oscilloscope view. Switches the meter to the scope screen.");

            dmmModeButton = MakeToolbarButton("DMM", new Point(0, 0), new Size(80, 30));
            dmmModeButton.Font = new Font("Segoe UI Semibold", 9.5f);
            dmmModeButton.Click += DmmModeButton_Click;
            toolTip.SetToolTip(dmmModeButton, "Multimeter view. Switches the meter to the multimeter screen (SYST:PAR ON keeps the USB link).");

            dmmFunctionCombo = new ComboBox();
            dmmFunctionCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            dmmFunctionCombo.FlatStyle = FlatStyle.Flat;
            dmmFunctionCombo.BackColor = ScopeTheme.PanelRaised;
            dmmFunctionCombo.ForeColor = ScopeTheme.Text;
            dmmFunctionCombo.DrawMode = DrawMode.OwnerDrawFixed;
            dmmFunctionCombo.DrawItem += PortCombo_DrawItem; /* same dark drawing as the port box */
            dmmFunctionCombo.MaxDropDownItems = Dmm.Functions.Length;
            foreach (DmmFunction function in Dmm.Functions) dmmFunctionCombo.Items.Add(function.Label);
            dmmFunctionCombo.SelectionChangeCommitted += DmmFunctionCombo_SelectionChangeCommitted; /* user picks only */
            dmmFunctionCombo.Visible = false;
            toolTip.SetToolTip(dmmFunctionCombo, "Pick the meter function.");

            dmmScreen = new DmmScreen();
            dmmScreen.Dock = DockStyle.Fill;
            dmmScreen.Visible = false;
            dmmScreen.Log = dmmLog;
            dmmScreen.MouseWheel += DmmScreen_MouseWheel;
            dmmScreen.MouseEnter += DmmScreen_MouseEnter;

            dmmKeysPanel = new TableLayoutPanel();
            dmmKeysPanel.Dock = DockStyle.Bottom;
            dmmKeysPanel.Height = S(70);
            dmmKeysPanel.BackColor = ScopeTheme.Background;
            dmmKeysPanel.Padding = new Padding(S(6), S(4), S(6), S(6));
            dmmKeysPanel.ColumnCount = 7;
            dmmKeysPanel.RowCount = 1;
            dmmKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18f));
            dmmKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18f));
            dmmKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14f));
            dmmKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14f));
            dmmKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12f));
            dmmKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12f));
            dmmKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12f));
            dmmKeysPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            dmmKeysPanel.Visible = false;

            dmmFunctionKey = MakeKey("Function", "—", DmmScreen.Digits, true);
            dmmFunctionKey.SetGlyphs("◀", "▶");
            dmmFunctionKey.Activated += DmmFunctionKey_Activated;
            dmmFunctionKey.StepLower += DmmFunctionKey_StepLower;
            dmmFunctionKey.StepUpper += DmmFunctionKey_StepUpper;
            toolTip.SetToolTip(dmmFunctionKey, "◀ ▶ step the meter function. Click the tile for the list.");

            dmmRangeKey = MakeKey("Range", "—", ScopeTheme.Channel2, true);
            dmmRangeKey.Activated += DmmRangeKey_Activated;
            dmmRangeKey.StepLower += DmmRangeKey_StepLower;
            dmmRangeKey.StepUpper += DmmRangeKey_StepUpper;
            toolTip.SetToolTip(dmmRangeKey, "▼ ▲ manual range. Click the tile for Auto range.");

            dmmHoldKey = MakeKey("Hold", "Off", ScopeTheme.Hold, false);
            dmmHoldKey.Activated += DmmHoldKey_Activated;
            toolTip.SetToolTip(dmmHoldKey, "Hold the reading on the meter (SYST:DMM:HOLD).");

            dmmRelKey = MakeKey("Relative", "Off", ScopeTheme.Channel2, false);
            dmmRelKey.Activated += DmmRelKey_Activated;
            toolTip.SetToolTip(dmmRelKey, "Relative reading: zero on the present value (SYST:DMM:REL).");

            dmmResetKey = MakeKey("Statistics", "Reset", ScopeTheme.Trigger, false);
            dmmResetKey.Activated += DmmResetKey_Activated;
            toolTip.SetToolTip(dmmResetKey, "Reset MIN / MAX / AVG on the meter (SYST:DMM:STAT:RES).");

            dmmPeriodKey = MakeKey("Point every", DmmLog.PeriodText(dmmLog.Period), DmmScreen.Digits, true);
            dmmPeriodKey.StepLower += DmmPeriodKey_StepLower;
            dmmPeriodKey.StepUpper += DmmPeriodKey_StepUpper;
            toolTip.SetToolTip(dmmPeriodKey, "Measurement period of one chart point (0.25 s .. 5 min). A point keeps the average, min and max of its readings.");

            dmmZoomKey = MakeKey("Span", DmmLog.SpanText(dmmScreen.ChartSpan), ScopeTheme.Text, true);
            dmmZoomKey.StepLower += DmmZoomKey_StepLower;
            dmmZoomKey.StepUpper += DmmZoomKey_StepUpper;
            toolTip.SetToolTip(dmmZoomKey, "▼ zoom in, ▲ zoom out (10 s .. 24 h across the chart). The mouse wheel over the chart does the same.");

            dmmClearKey = MakeKey("Chart", "Clear", ScopeTheme.Trigger, false);
            dmmClearKey.Activated += DmmClearKey_Activated;
            toolTip.SetToolTip(dmmClearKey, "Clear the strip-chart log on the PC.");

            dmmSaveKey = MakeKey("Log", "Save CSV", ScopeTheme.Trigger, false);
            dmmSaveKey.Activated += DmmSaveKey_Activated;
            toolTip.SetToolTip(dmmSaveKey, "Save the strip-chart log as CSV in the capture folder (Ctrl+S).");

            dmmViewKey = MakeKey("View", "Meter", ScopeTheme.Live, false);
            dmmViewKey.Activated += DmmViewKey_Activated;
            toolTip.SetToolTip(dmmViewKey, "Switch between the big meter reading and the strip chart.");

            dmmKeysPanel.Controls.Add(dmmFunctionKey, 0, 0);
            dmmKeysPanel.Controls.Add(dmmRangeKey, 1, 0);
            dmmKeysPanel.Controls.Add(dmmSaveKey, 5, 0);
            dmmKeysPanel.Controls.Add(dmmViewKey, 6, 0);
            SetDmmLayout(false);
            StyleModeButtons();
        }

        // Meter layout: Hold, Relative, Statistics in columns 2..4. Chart layout: Point every, Span, Clear.
        private void SetDmmLayout(bool chart)
        {
            dmmKeysPanel.SuspendLayout();
            Control[] meterKeys = { dmmHoldKey, dmmRelKey, dmmResetKey };
            Control[] chartKeys = { dmmPeriodKey, dmmZoomKey, dmmClearKey };
            Control[] remove = chart ? meterKeys : chartKeys;
            Control[] add = chart ? chartKeys : meterKeys;
            foreach (Control key in remove)
            {
                if (dmmKeysPanel.Controls.Contains(key)) dmmKeysPanel.Controls.Remove(key);
            }
            for (int index = 0; index < add.Length; index++)
            {
                if (!dmmKeysPanel.Controls.Contains(add[index])) dmmKeysPanel.Controls.Add(add[index], 2 + index, 0);
            }
            dmmKeysPanel.ResumeLayout(true);
            dmmScreen.ChartMode = chart;
            dmmViewKey.ValueText = chart ? "Chart" : "Meter";
            dmmViewKey.Selected = chart;
        }

        // ---------- view switching ----------

        private void ScopeModeButton_Click(object sender, EventArgs e)
        {
            RequestView(ViewScope);
        }

        private void DmmModeButton_Click(object sender, EventArgs e)
        {
            RequestView(ViewDmm);
        }

        private static string ModeCommandName(int view)
        {
            return view == ViewDmm ? "DMM" : (view == ViewGen ? "GEN" : "SCOP");
        }

        private static string ViewName(int view)
        {
            return view == ViewDmm ? "multimeter" : (view == ViewGen ? "signal generator" : "scope");
        }

        private void RequestView(int view)
        {
            if (view == shownView) return;
            if (!meterLink.IsOpen)
            {
                ShowView(view); /* offline: only the panels change; Connect switches the meter */
                return;
            }
            if (view != ViewDmm && dmmProfile)
            {
                statusLabel.Text = "The meter was in multimeter mode at Connect. Set it to the scope on the meter, then press Connect again.";
                return;
            }
            ShowView(view);
            string waiting = "switching the meter to the " + ViewName(view) + "...";
            if (view == ViewDmm)
            {
                dmmScreen.State = ScreenState.Waiting;
                dmmScreen.StatusText = waiting;
            }
            else if (view == ViewGen)
            {
                genScreen.State = ScreenState.Waiting;
                genScreen.StatusText = waiting;
            }
            else
            {
                scopeScreen.State = ScreenState.Waiting;
                scopeScreen.StatusText = waiting;
            }
            pendingMode = ModeCommandName(view);
            statusLabel.Text = "Switching the meter to the " + ViewName(view) + "...";
        }

        private void ShowView(int view)
        {
            shownView = view;
            bool dmm = view == ViewDmm;
            bool gen = view == ViewGen;
            bool scope = !dmm && !gen;
            SuspendLayout();
            scopeScreen.Visible = scope;
            scopeKeysPanel.Visible = scope;
            dmmScreen.Visible = dmm;
            dmmKeysPanel.Visible = dmm;
            genScreen.Visible = gen;
            genKeysPanel.Visible = gen;
            ResumeLayout(true);
            dmmFunctionCombo.Visible = dmm;
            genWaveCombo.Visible = gen;
            genFrequencyBox.Visible = gen;
            screenTimer.Interval = dmm ? 250 : (gen ? 500 : 400);
            StyleModeButtons();
            LayoutToolbar();
            SaveSetting("LastView", view.ToString(CultureInfo.InvariantCulture));
        }

        private void StyleModeButtons()
        {
            StyleModeButton(scopeModeButton, shownView == ViewScope, ScopeTheme.Channel1);
            StyleModeButton(dmmModeButton, shownView == ViewDmm, DmmScreen.Digits);
            StyleModeButton(sigModeButton, shownView == ViewGen, ScopeTheme.Channel2);
        }

        private static void StyleModeButton(Button button, bool selected, Color accent)
        {
            if (button == null) return;
            button.BackColor = selected ? accent : ScopeTheme.PanelRaised;
            button.ForeColor = selected ? ScopeTheme.Ink : ScopeTheme.Text;
            button.FlatAppearance.MouseOverBackColor = selected ? ScopeTheme.Blend(accent, Color.White, 0.85f) : ScopeTheme.PanelHover;
        }

        // Called on Connect, after *IDN?.
        private void StartViewAfterConnect()
        {
            dmmProfile = meterIdentity.IndexOf("XDM1041", StringComparison.OrdinalIgnoreCase) >= 0;
            parallelOurs = false;
            lastDmmFunction = -1;
            pendingMode = null;
            string command;
            while (meterCommands.TryDequeue(out command)) { }
            if (dmmProfile)
            {
                activeView = ViewDmm; /* the session is the DMM profile: no scope commands */
                ShowView(ViewDmm);
                dmmScreen.State = ScreenState.Waiting;
                dmmScreen.StatusText = "waiting for a reading...";
                return;
            }
            activeView = ViewScope;
            if (shownView != ViewScope)
            {
                int wanted = shownView;
                shownView = ViewScope; /* let RequestView do the switch */
                RequestView(wanted);
            }
        }

        // Called on Disconnect and when the control closes, while the port is still open.
        private void LeaveParallelMode()
        {
            if (!parallelOurs || !meterLink.IsOpen) return;
            parallelOurs = false;
            try
            {
                /* Scope screen first: after SYST:PAR OFF the USB profile follows the screen, so the meter
                   stays in the scope profile (DS1052) and the next Connect has Scope, DMM and SIG. */
                meterLink.Send("SYST:MODE SCOP");
                Thread.Sleep(300);
                meterLink.Send("SYST:PAR OFF");
            }
            catch (Exception)
            {
                // the port is closing anyway; parallel mode also ends when the meter restarts
            }
        }

        // ---------- background reader (worker thread) ----------

        private void EnsureParallelMode()
        {
            string parallel = meterLink.Query("SYST:PAR?", 2000).Trim();
            if (parallel == "1") return;
            meterLink.Send("SYST:PAR ON");
            Thread.Sleep(300);
            parallel = meterLink.Query("SYST:PAR?", 2000).Trim();
            if (parallel != "1")
            {
                throw new InvalidOperationException("parallel mode did not turn on (SYST:PAR? answered " + parallel + "). It needs OpenOSC 0.22.10 or later.");
            }
            parallelOurs = true;
        }

        // Returns false when the switch failed; the caller skips this poll.
        private bool ApplyMeterMode(string mode)
        {
            try
            {
                if (mode == "SCOP")
                {
                    meterLink.Send("SYST:MODE SCOP");
                    windowDirty = true;
                    activeView = ViewScope;
                    return true;
                }
                if (!dmmProfile)
                {
                    EnsureParallelMode();
                    meterLink.Send("SYST:MODE " + mode);
                }
                if (mode == "DMM")
                {
                    lastDmmFunction = -1;
                    dmmTick = 0;
                    activeView = ViewDmm;
                }
                else
                {
                    activeView = ViewGen;
                }
                return true;
            }
            catch (Exception ex)
            {
                if (!IsDisposed && meterLink.IsOpen) BeginInvoke(new Action<string, string>(ShowModeFailed), mode, ex.Message);
                return false;
            }
        }

        private void PollDmm()
        {
            string command;
            while (meterCommands.TryDequeue(out command))
            {
                meterLink.Send(command);
            }
            string reply = meterLink.Query("SYST:DMM:RES?", 4000); /* a function change can hold the session for seconds */
            DmmReading reading = DmmReading.Parse(reply);
            double[] ranges = null;
            if (reading != null && reading.Function != lastDmmFunction)
            {
                try
                {
                    ranges = Dmm.ParseRanges(meterLink.Query("SYST:DMM:RANG:LIST?", 2000));
                    lastDmmFunction = reading.Function;
                }
                catch (Exception)
                {
                    // asked again on the next poll
                }
            }
            DmmStats stats = null;
            if ((dmmTick++ & 3) == 0)
            {
                try
                {
                    stats = DmmStats.Parse(meterLink.Query("SYST:DMM:STAT?", 2000));
                }
                catch (Exception)
                {
                    // the next statistics poll tries again
                }
            }
            if (IsDisposed || !meterLink.IsOpen) return;
            BeginInvoke(new Action<DmmReading, double[], DmmStats, string>(ShowDmm), reading, ranges, stats, reply);
        }

        // ---------- UI thread ----------

        private void ShowModeFailed(string mode, string message)
        {
            if (IsDisposed) return;
            ShowView(activeView); /* back to what the meter is serving */
            string name = mode == "DMM" ? "Multimeter" : (mode == "GEN" ? "Signal generator" : "Scope");
            statusLabel.Text = name + " view failed: " + message;
        }

        private void ShowDmm(DmmReading reading, double[] ranges, DmmStats stats, string reply)
        {
            if (IsDisposed || !meterLink.IsOpen || activeView != ViewDmm) return;
            if (reading == null)
            {
                dmmScreen.State = ScreenState.Waiting;
                dmmScreen.StatusText = "waiting for a reading... (" + (reply ?? string.Empty).Trim() + ")";
                return;
            }
            if (ranges != null) dmmScreen.SetRanges(ranges);
            dmmLog.Add(reading, DateTime.Now);
            dmmScreen.SetReading(reading);
            if (stats != null) dmmScreen.SetStats(stats);
            dmmScreen.State = ScreenState.Live;
            dmmScreen.StatusText = string.Empty;

            dmmFunctionKey.ValueText = Dmm.FunctionLabel(reading.Function);
            bool known = reading.Function >= 0 && reading.Function < Dmm.Functions.Length;
            int comboIndex = known ? reading.Function : -1;
            if (!dmmFunctionCombo.DroppedDown && dmmFunctionCombo.SelectedIndex != comboIndex)
            {
                dmmFunctionCombo.SelectedIndex = comboIndex; /* follow the meter; does not raise SelectionChangeCommitted */
            }
            double fullScale = dmmScreen.FullScale();
            string rangeText = "—";
            if (fullScale > 0)
            {
                string number;
                string unit;
                Dmm.Format(fullScale, reading.Function, fullScale, out number, out unit);
                rangeText = number.Trim().TrimStart('0') + " " + unit;
                if (rangeText.StartsWith(".", StringComparison.Ordinal)) rangeText = "0" + rangeText;
            }
            dmmRangeKey.ValueText = (reading.AutoRange == 1 ? "Auto " : string.Empty) + rangeText;
            dmmHoldKey.ValueText = reading.Hold ? "On" : "Off";
            dmmHoldKey.Selected = reading.Hold;
            dmmRelKey.ValueText = reading.Relative ? "On" : "Off";
            dmmRelKey.Selected = reading.Relative;
            statusLabel.Text = "Multimeter live on " + meterLink.PortName + ".";
        }

        private void ClearDmm()
        {
            dmmScreen.Clear();
            dmmScreen.State = ScreenState.Offline;
            dmmScreen.StatusText = "Not connected";
            dmmFunctionKey.ValueText = "—";
            dmmRangeKey.ValueText = "—";
            dmmFunctionCombo.SelectedIndex = -1;
            dmmHoldKey.ValueText = "Off";
            dmmHoldKey.Selected = false;
            dmmRelKey.ValueText = "Off";
            dmmRelKey.Selected = false;
        }

        // ---------- DMM soft keys: each queues one command for the background reader ----------

        private string DmmPrefix()
        {
            return dmmProfile ? string.Empty : "DMM:"; /* scope profile + parallel mode: DMM commands need the prefix */
        }

        private void QueueDmmCommand(string command, string description)
        {
            if (!meterLink.IsOpen || activeView != ViewDmm)
            {
                statusLabel.Text = "Connect and open the DMM view first.";
                return;
            }
            meterCommands.Enqueue(command);
            statusLabel.Text = description;
        }

        private void DmmFunctionCombo_SelectionChangeCommitted(object sender, EventArgs e)
        {
            int index = dmmFunctionCombo.SelectedIndex;
            if (index < 0 || index >= Dmm.Functions.Length) return;
            QueueDmmCommand(DmmPrefix() + Dmm.Functions[index].Command, "Function: " + Dmm.Functions[index].Label);
        }

        private void DmmFunctionKey_Activated(object sender, EventArgs e)
        {
            if (!dmmFunctionCombo.Visible || !dmmFunctionCombo.Enabled) return;
            dmmFunctionCombo.Focus();
            dmmFunctionCombo.DroppedDown = true;
        }

        private void DmmFunctionKey_StepLower(object sender, EventArgs e) { StepDmmFunction(-1); }
        private void DmmFunctionKey_StepUpper(object sender, EventArgs e) { StepDmmFunction(1); }

        private void StepDmmFunction(int direction)
        {
            DmmReading reading = dmmScreen.Reading;
            int current = reading != null && reading.Function >= 0 && reading.Function < Dmm.Functions.Length ? reading.Function : 0;
            int next = (current + direction + Dmm.Functions.Length) % Dmm.Functions.Length;
            QueueDmmCommand(DmmPrefix() + Dmm.Functions[next].Command, "Function: " + Dmm.Functions[next].Label);
        }

        private void DmmRangeKey_Activated(object sender, EventArgs e)
        {
            QueueDmmCommand(DmmPrefix() + "AUTO", "Range: Auto");
        }

        private void DmmRangeKey_StepLower(object sender, EventArgs e) { StepDmmRange(-1); }
        private void DmmRangeKey_StepUpper(object sender, EventArgs e) { StepDmmRange(1); }

        private void StepDmmRange(int direction)
        {
            DmmReading reading = dmmScreen.Reading;
            double[] ranges = dmmScreen.Ranges;
            if (reading == null || ranges.Length == 0)
            {
                statusLabel.Text = "No range list from the meter for this function.";
                return;
            }
            int next = Math.Max(1, Math.Min(ranges.Length, reading.RangeIndex + direction)); /* RANG and RES? count ranges from 1 */
            QueueDmmCommand(DmmPrefix() + "RANG " + next.ToString(CultureInfo.InvariantCulture), "Range " + next.ToString(CultureInfo.InvariantCulture) + " of " + ranges.Length.ToString(CultureInfo.InvariantCulture));
        }

        private void DmmHoldKey_Activated(object sender, EventArgs e)
        {
            DmmReading reading = dmmScreen.Reading;
            bool on = reading == null || !reading.Hold;
            QueueDmmCommand("SYST:DMM:HOLD " + (on ? "ON" : "OFF"), on ? "Hold on." : "Hold off.");
        }

        private void DmmRelKey_Activated(object sender, EventArgs e)
        {
            DmmReading reading = dmmScreen.Reading;
            bool on = reading == null || !reading.Relative;
            QueueDmmCommand("SYST:DMM:REL " + (on ? "ON" : "OFF"), on ? "Relative on." : "Relative off.");
        }

        private void DmmResetKey_Activated(object sender, EventArgs e)
        {
            QueueDmmCommand("SYST:DMM:STAT:RES", "MIN / MAX / AVG reset.");
        }

        // ---------- strip chart (PC side only) ----------

        private void DmmViewKey_Activated(object sender, EventArgs e)
        {
            bool chart = !dmmScreen.ChartMode;
            SetDmmLayout(chart);
            SaveSetting("DmmChart", chart ? "1" : "0");
        }

        private void DmmPeriodKey_StepLower(object sender, EventArgs e) { StepDmmPeriod(-1); }
        private void DmmPeriodKey_StepUpper(object sender, EventArgs e) { StepDmmPeriod(1); }

        private void StepDmmPeriod(int direction)
        {
            SetDmmPeriod(DmmLog.Step(DmmLog.Periods, dmmLog.Period, direction));
            statusLabel.Text = "One chart point every " + DmmLog.PeriodText(dmmLog.Period) + ".";
        }

        private void SetDmmPeriod(double seconds)
        {
            dmmLog.SetPeriod(seconds);
            dmmPeriodKey.ValueText = DmmLog.PeriodText(seconds);
            dmmScreen.Invalidate();
            SaveSetting("ChartPeriod", seconds.ToString("R", CultureInfo.InvariantCulture));
        }

        private void DmmZoomKey_StepLower(object sender, EventArgs e) { StepDmmSpan(-1); }
        private void DmmZoomKey_StepUpper(object sender, EventArgs e) { StepDmmSpan(1); }

        private void StepDmmSpan(int direction)
        {
            SetDmmSpan(DmmLog.Step(DmmLog.Spans, dmmScreen.ChartSpan, direction));
        }

        private void SetDmmSpan(double seconds)
        {
            dmmScreen.ChartSpan = seconds;
            dmmZoomKey.ValueText = DmmLog.SpanText(seconds);
            SaveSetting("ChartSpan", seconds.ToString("R", CultureInfo.InvariantCulture));
        }

        // Wheel over the DMM screen zooms the chart: up = shorter span (zoom in), down = longer.
        private void DmmScreen_MouseWheel(object sender, MouseEventArgs e)
        {
            if (!dmmScreen.ChartMode) return;
            HandledMouseEventArgs handledArgs = e as HandledMouseEventArgs;
            if (handledArgs != null) handledArgs.Handled = true;
            dmmWheelRemainder += e.Delta;
            while (dmmWheelRemainder >= SystemInformation.MouseWheelScrollDelta)
            {
                dmmWheelRemainder -= SystemInformation.MouseWheelScrollDelta;
                StepDmmSpan(-1);
            }
            while (dmmWheelRemainder <= -SystemInformation.MouseWheelScrollDelta)
            {
                dmmWheelRemainder += SystemInformation.MouseWheelScrollDelta;
                StepDmmSpan(1);
            }
        }

        private void DmmScreen_MouseEnter(object sender, EventArgs e)
        {
            if (dmmScreen.ChartMode && !genFrequencyBox.Focused) dmmScreen.Focus(); /* the wheel goes to the focused control */
        }

        private void DmmClearKey_Activated(object sender, EventArgs e)
        {
            dmmLog.Clear();
            dmmScreen.Invalidate();
            statusLabel.Text = "Strip chart cleared.";
        }

        private void DmmSaveKey_Activated(object sender, EventArgs e)
        {
            SaveDmmLog();
        }

        /// <summary>Saves the DMM strip-chart log as CSV in the capture folder. Returns the path, or null.</summary>
        public string SaveDmmLog()
        {
            if (dmmLog.Points.Count == 0)
            {
                statusLabel.Text = "The strip chart has no points to save yet.";
                return null;
            }
            try
            {
                string folder = string.IsNullOrEmpty(CaptureFolder) ? CaptureFiles.DefaultFolder() : CaptureFolder;
                Directory.CreateDirectory(folder);
                string baseName = "DMM_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string path = Path.Combine(folder, baseName + ".csv");
                int suffix = 2;
                while (File.Exists(path))
                {
                    path = Path.Combine(folder, baseName + "_" + suffix.ToString(CultureInfo.InvariantCulture) + ".csv");
                    suffix++;
                }
                dmmLog.SaveCsv(path, meterIdentity);
                statusLabel.Text = "Saved " + dmmLog.Points.Count.ToString(CultureInfo.InvariantCulture) + " points: " + path;
                return path;
            }
            catch (Exception ex)
            {
                statusLabel.Text = "Log was not saved: " + ex.Message;
                return null;
            }
        }
    }
}
