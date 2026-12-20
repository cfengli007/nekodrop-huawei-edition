// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json;

namespace NekoDrop;

/// <summary>The device name follows the Windows name until the user types one (#479). In memory only.</summary>
static class DeviceNameSelfTest
{
    public static int Run()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        static Settings Stored(string json) => JsonSerializer.Deserialize<Settings>(json)!;

        var s = Stored("{\"DeviceName\":\"GT37\"}");
        Check(s.FollowPcName("GT37") && s.DeviceNameFromPc == "GT37", "an older file with the Windows name is recognized");
        Check(!s.FollowPcName("GT37"), "nothing to save the second time");
        s = Stored(JsonSerializer.Serialize(s));
        Check(s.FollowPcName("LAPTOP") && s.DeviceName == "LAPTOP" && s.DeviceNameFromPc == "LAPTOP", "renamed PC or copied settings");

        s = Stored("{\"DeviceName\":\"Kitchen\"}");
        Check(!s.FollowPcName("GT37") && s.DeviceName == "Kitchen", "a name the user typed stays");
        s.SetDeviceName("", "GT37");
        Check(s.DeviceName == "GT37" && s.DeviceNameFromPc == "GT37", "an empty box goes back to the Windows name");
        s.SetDeviceName("Desk", "GT37");
        Check(!s.FollowPcName("LAPTOP") && s.DeviceName == "Desk" && s.DeviceNameFromPc is null, "a typed name does not follow");

        foreach (var f in failures) Console.WriteLine("device-name-selftest: FAILED " + f);
        if (failures.Count == 0) Console.WriteLine("device-name-selftest: ok");
        return failures.Count == 0 ? 0 : 1;
    }
}
