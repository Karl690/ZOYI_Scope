using System;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Threading;

namespace ZoyiScope
{
    internal sealed class ScreenWindow
    {
        public double SecondsPerDivision;
        public double TriggerPercent;
        public int RecordPoints;
        public double SampleInterval;
        public int Start;
        public int Stop;
    }

    internal sealed class MeterLink : IDisposable
    {
        private readonly object portLock = new object();
        private SerialPort meterPort;

        public bool IsOpen
        {
            get
            {
                lock (portLock) return meterPort != null && meterPort.IsOpen;
            }
        }

        public string PortName
        {
            get
            {
                lock (portLock) return meterPort == null ? string.Empty : meterPort.PortName;
            }
        }

        // Opens the port and sends *IDN? only. Scale buttons send CHAN:SCAL or TIM:SCAL later.
        public string Identify(string portName)
        {
            lock (portLock)
            {
                CloseUnlocked();
                SerialPort openedPort = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One);
                openedPort.NewLine = "\n";
                openedPort.ReadTimeout = 1500;
                openedPort.WriteTimeout = 1000;
                openedPort.Handshake = Handshake.None;
                openedPort.DtrEnable = true; /* USB serial sees a host terminal */
                openedPort.RtsEnable = true;
                try
                {
                    openedPort.Open();
                    Thread.Sleep(100); /* let the USB serial port finish opening */
                    openedPort.DiscardInBuffer();
                    openedPort.Write("*IDN?\n");
                    string identity = ReadReplyLine(openedPort);
                    if (identity.Length == 0) throw new TimeoutException("The meter sent an empty reply.");
                    meterPort = openedPort;
                    viewBuckets = 800;
                    return identity;
                }
                catch
                {
                    openedPort.Dispose();
                    throw;
                }
            }
        }

        // One step of CHANn:SCAL. Returns the displayed volts/div. Does not change offset or coupling.
        public double StepChannelScale(int channel, int direction)
        {
            if (channel < 1 || channel > 2) throw new ArgumentOutOfRangeException("channel");
            double probe = QueryNumber("CHAN" + channel.ToString() + ":PROB?");
            if (probe <= 0) probe = 1; /* a missing probe factor is 1x */
            double currentScale = QueryNumber("CHAN" + channel.ToString() + ":SCAL?");
            if (currentScale <= 0) throw new InvalidOperationException("The meter did not report a channel scale.");
            double displayed = currentScale / probe;
            double nextDisplayed = ScaleLadder.StepVolts(displayed, direction);
            if (SameStep(displayed, nextDisplayed)) return displayed;
            Command("CHAN" + channel.ToString() + ":SCAL " + (nextDisplayed * probe).ToString("G6", CultureInfo.InvariantCulture));
            return nextDisplayed;
        }

        // One step of TIM:SCAL. Left is direction -1 (faster). Does not change trigger position.
        public double StepTimebase(int direction)
        {
            double current = QueryNumber("TIM:SCAL?");
            if (current <= 0) throw new InvalidOperationException("The meter did not report a timebase.");
            double next = ScaleLadder.StepTime(current, direction);
            if (SameStep(current, next)) return current;
            Command("TIM:SCAL " + next.ToString("E2", CultureInfo.InvariantCulture));
            return next;
        }

        // TIM:SCAL? is a query. Returns the meter's seconds/div; changes nothing.
        public double QueryTimebase()
        {
            return QueryNumber("TIM:SCAL?");
        }

        // Moves the trigger to percent (0 = left edge, 100 = right edge) of the 10-division screen.
        // OpenOSC ties TIM:OFFS and TRIG:POS together: offset = (0.5 - POS/100) x 10 x s/div (zoyi_gui framepump.cpp).
        // Same setting as the meter's horizontal position. Returns the offset sent, in seconds.
        public double SetTriggerPosition(double percent)
        {
            lock (portLock)
            {
                double clamped = Math.Max(0, Math.Min(100, percent));
                double secondsPerDivision = QueryNumber("TIM:SCAL?");
                if (secondsPerDivision <= 0) throw new InvalidOperationException("The meter did not report a timebase.");
                double offset = (0.5 - clamped / 100.0) * 10.0 * secondsPerDivision;
                Command("TIM:OFFS " + offset.ToString("E6", CultureInfo.InvariantCulture));
                return offset;
            }
        }

        private int viewBuckets = 800;

        // Points the record down to what the meter has on screen (method from zoyi_gui framepump.cpp):
        // the screen is 10 divisions of TIM:SCAL with the trigger at TRIG:POS percent across it, and the
        // record holds the trigger at the same percent of its own length. WAV:POIN/STAR/STOP only set what
        // this USB session transfers; they do not change the meter's settings or its display.
        public ScreenWindow SelectScreenWindow()
        {
            lock (portLock)
            {
                double secondsPerDivision = QueryNumber("TIM:SCAL?");
                if (secondsPerDivision <= 0) throw new InvalidOperationException("The meter did not report a timebase.");
                double triggerPercent = QueryNumber("TRIG:POS?");
                if (double.IsNaN(triggerPercent)) triggerPercent = 50;
                triggerPercent = Math.Max(0, Math.Min(100, triggerPercent));

                Command("WAV:SOUR CHAN1");
                Command("WAV:MODE RAW");
                Command("WAV:FORM BYTE");
                Command("WAV:POIN 0"); /* no reduction: PRE? then describes the whole record */
                int recordPoints = 0;
                double sampleInterval = 0;
                string[] preamble = QueryLine("WAV:PRE?", 3000).Split(',');
                if (preamble.Length >= 10)
                {
                    int.TryParse(preamble[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out recordPoints);
                    double.TryParse(preamble[4], NumberStyles.Float, CultureInfo.InvariantCulture, out sampleInterval);
                }
                if (recordPoints <= 0 || !(sampleInterval > 0))
                {
                    /* slow timebases can answer NAN to PRE?; zoyi_gui falls back to depth and rate */
                    recordPoints = (int)QueryNumber("ACQ:MDEP?");
                    double sampleRate = QueryNumber("ACQ:SRAT?");
                    sampleInterval = sampleRate > 0 ? 1.0 / sampleRate : 0;
                }
                if (recordPoints <= 1 || !(sampleInterval > 0)) throw new InvalidOperationException("The meter did not report its record length.");

                double screenPoints = 10.0 * secondsPerDivision / sampleInterval;
                int count = (int)Math.Round(Math.Max(1.0, Math.Min(screenPoints, recordPoints)));
                int start = 1 + (int)Math.Round(triggerPercent / 100.0 * (recordPoints - count)); /* STAR is 1-based */
                int stop = Math.Min(recordPoints, start + count - 1);
                Command("WAV:STAR " + start.ToString(CultureInfo.InvariantCulture));
                Command("WAV:STOP " + stop.ToString(CultureInfo.InvariantCulture));
                viewBuckets = Math.Max(100, Math.Min(800, stop - start + 1)); /* VIEW? takes 100..1024 buckets */

                ScreenWindow window = new ScreenWindow();
                window.SecondsPerDivision = secondsPerDivision;
                window.TriggerPercent = triggerPercent;
                window.RecordPoints = recordPoints;
                window.SampleInterval = sampleInterval;
                window.Start = start;
                window.Stop = stop;
                return window;
            }
        }

        // WAV:VIEW? is a query. It returns min/max buckets of the WAV:STAR..STOP window
        // (the screen after SelectScreenWindow, the whole record before it). It does not change meter settings.
        public byte[] ReadWaveform()
        {
            int buckets;
            lock (portLock) buckets = viewBuckets;
            return ReadBlock("WAV:VIEW? " + buckets.ToString(CultureInfo.InvariantCulture) + "\n", 32, 2000000, 2500);
        }

        // One query line for the DMM view (SYST:DMM:RES?, SYST:DMM:STAT?, SYST:PAR?, SYST:MODE?...).
        public string Query(string command, int timeoutMs)
        {
            return QueryLine(command, timeoutMs);
        }

        // One command with no reply (SYST:PAR ON, SYST:MODE DMM, DMM:CONF:...). Callers name each command they send.
        public void Send(string command)
        {
            Command(command);
        }

        private string QueryLine(string command, int timeoutMs)
        {
            lock (portLock)
            {
                if (meterPort == null || !meterPort.IsOpen) throw new InvalidOperationException("Not connected.");
                int previousTimeout = meterPort.ReadTimeout;
                meterPort.ReadTimeout = timeoutMs;
                try
                {
                    meterPort.DiscardInBuffer();
                    meterPort.Write(command + "\n");
                    return ReadReplyLine(meterPort);
                }
                finally
                {
                    if (meterPort != null) meterPort.ReadTimeout = previousTimeout;
                }
            }
        }

        private byte[] ReadBlock(string command, int minimumLength, int maximumLength, int timeoutMs)
        {
            lock (portLock)
            {
                if (meterPort == null || !meterPort.IsOpen) throw new InvalidOperationException("Not connected.");
                int previousTimeout = meterPort.ReadTimeout;
                meterPort.ReadTimeout = timeoutMs;
                try
                {
                    meterPort.DiscardInBuffer();
                    meterPort.Write(command);
                    int marker = meterPort.ReadByte();
                    if (marker == 'N') throw new InvalidOperationException(ReadRestOfLine(meterPort, "N"));
                    if (marker != '#') throw new InvalidOperationException("The waveform reply had no block header.");

                    int digitCount = meterPort.ReadByte() - '0';
                    if (digitCount < 1 || digitCount > 9) throw new InvalidOperationException("The waveform block length was not a number.");
                    byte[] lengthBytes = new byte[digitCount];
                    ReadExact(meterPort, lengthBytes, 0, digitCount);
                    int length;
                    if (!int.TryParse(Encoding.ASCII.GetString(lengthBytes), NumberStyles.None, CultureInfo.InvariantCulture, out length))
                    {
                        throw new InvalidOperationException("The waveform block length was not a number.");
                    }
                    if (length < minimumLength || length > maximumLength) throw new InvalidOperationException("The waveform block length was unexpected.");

                    byte[] payload = new byte[length];
                    ReadExact(meterPort, payload, 0, length);
                    try
                    {
                        meterPort.ReadByte(); /* trailing LF after the block */
                    }
                    catch (TimeoutException)
                    {
                        // some replies end on the last data byte
                    }
                    return payload;
                }
                catch
                {
                    try
                    {
                        if (meterPort != null && meterPort.IsOpen) meterPort.DiscardInBuffer();
                    }
                    catch (Exception)
                    {
                        // a dropped port must not hide the original error
                    }
                    throw;
                }
                finally
                {
                    if (meterPort != null) meterPort.ReadTimeout = previousTimeout;
                }
            }
        }

        public void Close()
        {
            lock (portLock) CloseUnlocked();
        }

        public void Dispose()
        {
            Close();
        }

        private void CloseUnlocked()
        {
            if (meterPort == null) return;
            try
            {
                if (meterPort.IsOpen) meterPort.Close();
            }
            catch (Exception)
            {
                // a dropped USB cable must not kill the window
            }
            meterPort.Dispose();
            meterPort = null;
        }

        private double QueryNumber(string command)
        {
            lock (portLock)
            {
                if (meterPort == null || !meterPort.IsOpen) throw new InvalidOperationException("Not connected.");
                int previousTimeout = meterPort.ReadTimeout;
                meterPort.ReadTimeout = 1500;
                try
                {
                    meterPort.DiscardInBuffer();
                    meterPort.Write(command + "\n");
                    return ParseReplyNumber(ReadReplyLine(meterPort));
                }
                finally
                {
                    if (meterPort != null) meterPort.ReadTimeout = previousTimeout;
                }
            }
        }

        private void Command(string command)
        {
            lock (portLock)
            {
                if (meterPort == null || !meterPort.IsOpen) throw new InvalidOperationException("Not connected.");
                meterPort.DiscardInBuffer();
                meterPort.Write(command + "\n");
            }
        }

        private static bool SameStep(double current, double next)
        {
            double span = Math.Max(Math.Abs(current), Math.Abs(next));
            if (span <= 0) return true;
            return Math.Abs(current - next) <= span * 1e-6;
        }

        private static double ParseReplyNumber(string reply)
        {
            string text = (reply ?? string.Empty).Trim();
            if (text.EndsWith("x", StringComparison.OrdinalIgnoreCase)) text = text.Substring(0, text.Length - 1).Trim();
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                throw new InvalidOperationException("The meter replied: " + reply);
            }
            return value;
        }

        private static string ReadReplyLine(SerialPort openedPort)
        {
            StringBuilder reply = new StringBuilder();
            while (reply.Length < 240)
            {
                int nextByte = openedPort.ReadByte();
                if (nextByte < 0) break;
                char nextChar = (char)nextByte;
                if (nextChar == '\n' || nextChar == '\r')
                {
                    if (reply.Length > 0) break;
                    continue; /* skip a leading CR */
                }
                reply.Append(nextChar);
            }
            return reply.ToString().Trim();
        }

        private static string ReadRestOfLine(SerialPort openedPort, string alreadyRead)
        {
            return (alreadyRead + ReadReplyLine(openedPort)).Trim();
        }

        private static void ReadExact(SerialPort openedPort, byte[] buffer, int offset, int count)
        {
            int filled = 0;
            while (filled < count)
            {
                int got = openedPort.Read(buffer, offset + filled, count - filled);
                if (got <= 0) throw new TimeoutException("The meter stopped sending the trace.");
                filled += got;
            }
        }
    }
}
