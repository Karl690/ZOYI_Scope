using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ZoyiScope
{
    // Hosts the reusable ZoyiScopeControl. Everything about the meter lives in that control.
    public class MainForm : Form
    {
        private readonly System.Windows.Forms.Timer heartbeatTimer; // writes %TEMP%\ZoyiScope.heartbeat
        private readonly ZoyiScopeControl scopeControl;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public MainForm()
        {
            Text = RevisionHistory.TitleBar; /* caption from revisionHistory.h */
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None; /* keep the scope window at the size set below */
            BackColor = ScopeTheme.Background;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1000, 620);

            scopeControl = new ZoyiScopeControl();
            scopeControl.Dock = DockStyle.Fill;
            scopeControl.MeterIdentityChanged += ScopeControl_MeterIdentityChanged;
            Controls.Add(scopeControl);
            ClientSize = new Size(1280, 800);

            heartbeatTimer = new System.Windows.Forms.Timer();
            heartbeatTimer.Interval = 1000;
            heartbeatTimer.Tick += HeartbeatTimer_Tick;
            heartbeatTimer.Start();
            WriteHeartbeat();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            try
            {
                DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); /* dark title bar on Windows 10 2004+ / 11 */
            }
            catch (Exception)
            {
                // older Windows keeps the light title bar
            }
        }

        protected override void OnShown(EventArgs shownArgs)
        {
            base.OnShown(shownArgs);
            if (Width < MinimumSize.Width || Height < MinimumSize.Height) Size = new Size(1300, 840); /* Windows restored a smaller window */
        }

        // Title: "ZOYI Scope V1.004 - <meter *IDN? reply>" while connected, the plain title otherwise.
        private void ScopeControl_MeterIdentityChanged(object sender, string identity)
        {
            Text = string.IsNullOrEmpty(identity) ? RevisionHistory.TitleBar : RevisionHistory.TitleBar + " - " + identity;
        }

        private void HeartbeatTimer_Tick(object sender, EventArgs e)
        {
            WriteHeartbeat();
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
            heartbeatTimer.Stop();
            heartbeatTimer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
