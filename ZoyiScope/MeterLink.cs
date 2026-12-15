using System;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Threading;

namespace ZoyiScope
{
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

        // Opens the port and sends *IDN? only. No settings, remote, or flash commands.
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
                    return identity;
                }
                catch
                {
                    openedPort.Dispose();
                    throw;
                }
            }
        }

        // WAV:VIEW? is a query. It returns the on-screen trace and does not change meter settings.
        public byte[] ReadWaveform()
        {
            return ReadBlock("WAV:VIEW? 800\n", 32, 2000000, 2500);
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
