using System;
using System.Drawing;
using System.Windows.Forms;

namespace ZoyiScope
{
    // Signal generator view (SIG). The meter shows its generator screen (SYST:MODE GEN, parallel mode on).
    // Keys queue SOUR:FUNC / SOUR:FREQ / SOUR:PULS:DCYC / OUTP for the background reader, which also reads the
    // settings back every 500 ms. A readback query the firmware does not answer is not asked again; the view
    // then shows what the PC sent.
    public partial class ZoyiScopeControl
    {
        private const int ViewGen = 2;

        private Button sigModeButton;
        private ComboBox genWaveCombo;
        private TextBox genFrequencyBox;
        private GenScreen genScreen;
        private TableLayoutPanel genKeysPanel;
        private SoftKey genWaveKey;
        private SoftKey genFrequencyKey;
        private SoftKey genDutyKey;
        private SoftKey genOutputKey;
        private GenState genSettings = new GenState(); /* UI thread */
        private readonly bool[] genQueryDead = new bool[4]; /* background reader: readback not answered */

        private static readonly string[] GenQueries = { "SOUR:FUNC?", "SOUR:FREQ?", "SOUR:PULS:DCYC?", "OUTP?" };

        private void BuildGenControls()
        {
            sigModeButton = MakeToolbarButton("SIG", new Point(0, 0), new Size(72, 30));
            sigModeButton.Font = new Font("Segoe UI Semibold", 9.5f);
            sigModeButton.Click += SigModeButton_Click;
            toolTip.SetToolTip(sigModeButton, "Signal generator view. Switches the meter to the generator screen (SYST:PAR ON keeps the USB link).");

            genWaveCombo = new ComboBox();
            genWaveCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            genWaveCombo.FlatStyle = FlatStyle.Flat;
            genWaveCombo.BackColor = ScopeTheme.PanelRaised;
            genWaveCombo.ForeColor = ScopeTheme.Text;
            genWaveCombo.DrawMode = DrawMode.OwnerDrawFixed;
            genWaveCombo.DrawItem += PortCombo_DrawItem;
            genWaveCombo.MaxDropDownItems = Gen.Waves.Length;
            foreach (GenWave wave in Gen.Waves) genWaveCombo.Items.Add(wave.Label);
            genWaveCombo.SelectionChangeCommitted += GenWaveCombo_SelectionChangeCommitted;
            genWaveCombo.Visible = false;
            toolTip.SetToolTip(genWaveCombo, "Pick the generator wave (SOUR:FUNC).");

            genFrequencyBox = new TextBox();
            genFrequencyBox.BorderStyle = BorderStyle.FixedSingle;
            genFrequencyBox.BackColor = ScopeTheme.PanelRaised;
            genFrequencyBox.ForeColor = ScopeTheme.Text;
            genFrequencyBox.Font = new Font("Consolas", 11f);
            genFrequencyBox.Visible = false;
            genFrequencyBox.KeyDown += GenFrequencyBox_KeyDown;
            toolTip.SetToolTip(genFrequencyBox, "Type a frequency and press Enter: 1000, 2.5k, 1 kHz, 1M.");

            genScreen = new GenScreen();
            genScreen.Dock = DockStyle.Fill;
            genScreen.Visible = false;

            genKeysPanel = new TableLayoutPanel();
            genKeysPanel.Dock = DockStyle.Bottom;
            genKeysPanel.Height = S(70);
            genKeysPanel.BackColor = ScopeTheme.Background;
            genKeysPanel.Padding = new Padding(S(6), S(4), S(6), S(6));
            genKeysPanel.ColumnCount = 4;
            genKeysPanel.RowCount = 1;
            genKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            genKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            genKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            genKeysPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            genKeysPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            genKeysPanel.Visible = false;

            genWaveKey = MakeKey("Wave", "—", ScopeTheme.Channel2, true);
            genWaveKey.SetGlyphs("◀", "▶");
            genWaveKey.Activated += GenWaveKey_Activated;
            genWaveKey.StepLower += GenWaveKey_StepLower;
            genWaveKey.StepUpper += GenWaveKey_StepUpper;
            toolTip.SetToolTip(genWaveKey, "◀ ▶ step the wave. Click the tile for the list.");

            genFrequencyKey = MakeKey("Frequency", "—", DmmScreen.Digits, true);
            genFrequencyKey.Activated += GenFrequencyKey_Activated;
            genFrequencyKey.StepLower += GenFrequencyKey_StepLower;
            genFrequencyKey.StepUpper += GenFrequencyKey_StepUpper;
            toolTip.SetToolTip(genFrequencyKey, "▼ ▲ 1-2-5 steps. Click the tile to type a frequency.");

            genDutyKey = MakeKey("Duty (square)", "—", ScopeTheme.Text, true);
            genDutyKey.StepLower += GenDutyKey_StepLower;
            genDutyKey.StepUpper += GenDutyKey_StepUpper;
            toolTip.SetToolTip(genDutyKey, "▼ ▲ duty cycle in 5 % steps (square wave).");

            genOutputKey = MakeKey("Output", "Off", ScopeTheme.Live, false);
            genOutputKey.Activated += GenOutputKey_Activated;
            toolTip.SetToolTip(genOutputKey, "Turn the generator output on or off (OUTP).");

            genKeysPanel.Controls.Add(genWaveKey, 0, 0);
            genKeysPanel.Controls.Add(genFrequencyKey, 1, 0);
            genKeysPanel.Controls.Add(genDutyKey, 2, 0);
            genKeysPanel.Controls.Add(genOutputKey, 3, 0);
        }

        private void SigModeButton_Click(object sender, EventArgs e)
        {
            RequestView(ViewGen);
        }

        // ---------- background reader ----------

        private void PollGen()
        {
            string command;
            while (meterCommands.TryDequeue(out command))
            {
                meterLink.Send(command);
            }
            string[] replies = new string[GenQueries.Length];
            for (int index = 0; index < GenQueries.Length; index++)
            {
                if (genQueryDead[index]) continue;
                try
                {
                    replies[index] = meterLink.Query(GenQueries[index], 1500);
                }
                catch (TimeoutException)
                {
                    genQueryDead[index] = true; /* not answered: show what the PC sent */
                }
                catch (InvalidOperationException)
                {
                    if (!meterLink.IsOpen) return;
                }
            }
            if (IsDisposed || !meterLink.IsOpen) return;
            BeginInvoke(new Action<string[]>(ShowGen), new object[] { replies });
        }

        // ---------- UI thread ----------

        private void ShowGen(string[] replies)
        {
            if (IsDisposed || !meterLink.IsOpen || activeView != ViewGen) return;
            if (replies[0] != null)
            {
                int wave = Gen.WaveIndex(replies[0]);
                if (wave >= 0) genSettings.Wave = wave;
            }
            if (replies[1] != null)
            {
                double frequency = Dmm.ParseDouble(replies[1]);
                if (frequency > 0) genSettings.Frequency = frequency;
            }
            if (replies[2] != null)
            {
                double duty = Dmm.ParseDouble(replies[2]);
                if (duty > 0 && duty < 100) genSettings.Duty = duty;
            }
            if (replies[3] != null)
            {
                string output = replies[3].Trim().ToUpperInvariant();
                if (output == "1" || output == "ON") genSettings.Output = 1;
                else if (output == "0" || output == "OFF") genSettings.Output = 0;
            }
            genScreen.State = ScreenState.Live;
            genScreen.StatusText = string.Empty;
            ShowGenSettings();
            statusLabel.Text = "Signal generator on " + meterLink.PortName + ".";
        }

        private void ShowGenSettings()
        {
            genScreen.Settings = genSettings.Copy();
            genWaveKey.ValueText = Gen.WaveLabel(genSettings.Wave);
            if (!genWaveCombo.DroppedDown && genWaveCombo.SelectedIndex != genSettings.Wave) genWaveCombo.SelectedIndex = genSettings.Wave;
            genFrequencyKey.ValueText = Gen.ShortFrequency(genSettings.Frequency);
            if (!genFrequencyBox.Focused) genFrequencyBox.Text = double.IsNaN(genSettings.Frequency) ? string.Empty : Gen.ShortFrequency(genSettings.Frequency);
            genDutyKey.ValueText = genSettings.Wave == Gen.Square && !double.IsNaN(genSettings.Duty)
                ? genSettings.Duty.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " %" : "—";
            bool on = genSettings.Output == 1;
            genOutputKey.ValueText = genSettings.Output < 0 ? "?" : (on ? "On" : "Off");
            genOutputKey.Selected = on;
        }

        private void ClearGen()
        {
            genSettings = new GenState();
            for (int index = 0; index < genQueryDead.Length; index++) genQueryDead[index] = false;
            genScreen.State = ScreenState.Offline;
            genScreen.StatusText = "Not connected";
            ShowGenSettings();
            genOutputKey.ValueText = "Off";
        }

        private bool QueueGenCommand(string command, string description)
        {
            if (!meterLink.IsOpen || activeView != ViewGen)
            {
                statusLabel.Text = "Connect and open the SIG view first.";
                return false;
            }
            meterCommands.Enqueue(command);
            statusLabel.Text = description;
            return true;
        }

        private void SetGenWave(int wave)
        {
            if (wave < 0 || wave >= Gen.Waves.Length) return;
            if (QueueGenCommand("SOUR:FUNC " + Gen.Waves[wave].Code, "Wave: " + Gen.Waves[wave].Label))
            {
                genSettings.Wave = wave;
                ShowGenSettings();
            }
        }

        private void SetGenFrequency(double hertz)
        {
            if (QueueGenCommand("SOUR:FREQ " + Gen.Number(hertz), "Frequency: " + Gen.ShortFrequency(hertz)))
            {
                genSettings.Frequency = hertz;
                ShowGenSettings();
            }
        }

        private void GenWaveCombo_SelectionChangeCommitted(object sender, EventArgs e)
        {
            SetGenWave(genWaveCombo.SelectedIndex);
        }

        private void GenWaveKey_Activated(object sender, EventArgs e)
        {
            if (!genWaveCombo.Visible || !genWaveCombo.Enabled) return;
            genWaveCombo.Focus();
            genWaveCombo.DroppedDown = true;
        }

        private void GenWaveKey_StepLower(object sender, EventArgs e) { StepGenWave(-1); }
        private void GenWaveKey_StepUpper(object sender, EventArgs e) { StepGenWave(1); }

        private void StepGenWave(int direction)
        {
            int current = genSettings.Wave < 0 ? 0 : genSettings.Wave;
            SetGenWave((current + direction + Gen.Waves.Length) % Gen.Waves.Length);
        }

        private void GenFrequencyKey_Activated(object sender, EventArgs e)
        {
            if (!genFrequencyBox.Visible || !genFrequencyBox.Enabled) return;
            genFrequencyBox.Focus();
            genFrequencyBox.SelectAll();
        }

        private void GenFrequencyKey_StepLower(object sender, EventArgs e) { SetGenFrequency(Gen.StepFrequency(genSettings.Frequency, -1)); }
        private void GenFrequencyKey_StepUpper(object sender, EventArgs e) { SetGenFrequency(Gen.StepFrequency(genSettings.Frequency, 1)); }

        private void GenFrequencyBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                genScreen.Focus();
                ShowGenSettings();
                return;
            }
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            double hertz;
            if (!Gen.TryParseFrequency(genFrequencyBox.Text, out hertz))
            {
                statusLabel.Text = "Not a frequency: \"" + genFrequencyBox.Text + "\". Examples: 1000, 2.5k, 1 kHz, 1M.";
                return;
            }
            genScreen.Focus();
            SetGenFrequency(hertz);
        }

        private void GenDutyKey_StepLower(object sender, EventArgs e) { StepGenDuty(-5); }
        private void GenDutyKey_StepUpper(object sender, EventArgs e) { StepGenDuty(5); }

        private void StepGenDuty(double change)
        {
            if (genSettings.Wave != Gen.Square)
            {
                statusLabel.Text = "Duty applies to the square wave only.";
                return;
            }
            double duty = double.IsNaN(genSettings.Duty) ? 50 : genSettings.Duty;
            duty = Math.Max(5, Math.Min(95, Math.Round((duty + change) / 5) * 5));
            if (QueueGenCommand("SOUR:PULS:DCYC " + Gen.Number(duty), "Duty: " + Gen.Number(duty) + " %"))
            {
                genSettings.Duty = duty;
                ShowGenSettings();
            }
        }

        private void GenOutputKey_Activated(object sender, EventArgs e)
        {
            bool on = genSettings.Output != 1;
            if (QueueGenCommand("OUTP " + (on ? "ON" : "OFF"), on ? "Generator output ON." : "Generator output off."))
            {
                genSettings.Output = on ? 1 : 0;
                ShowGenSettings();
            }
        }
    }
}
