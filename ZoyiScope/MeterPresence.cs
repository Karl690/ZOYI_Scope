using System;
using System.Management;
using System.Text.RegularExpressions;

namespace ZoyiScope
{
    internal static class MeterPresence
    {
        private static readonly Regex ComName = new Regex(@"\((COM\d+)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // The scope's CDC interface. VID 0483 is ST, PID 572A is this meter.
        public static string FindScopePort()
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT Name FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_0483&PID_572A&MI_01%'"))
                {
                    foreach (ManagementObject device in searcher.Get())
                    {
                        string name = device["Name"] as string;
                        if (string.IsNullOrEmpty(name)) continue;
                        Match match = ComName.Match(name);
                        if (match.Success) return match.Groups[1].Value.ToUpperInvariant();
                    }
                }
            }
            catch (Exception)
            {
                // WMI can be busy; the next poll will try again
            }
            return string.Empty;
        }
    }
}
