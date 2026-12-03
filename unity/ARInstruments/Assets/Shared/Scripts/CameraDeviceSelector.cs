using System;
using UnityEngine;

/// <summary>
/// Shared camera device priority matcher for both Tracking and Presentation modules.
/// Priority when automatic or when a saved device is offline:
/// 1) DroidCam (preferring "DroidCam Video" / "DroidCam Source")
/// 2) Iriun, EpocCam, Camo
/// 3) First non-empty available device
/// </summary>
public static class CameraDeviceSelector
{
    public static bool TryResolvePreferredDevice(
        WebCamDevice[] devices,
        string requestedDeviceName,
        out string resolvedDeviceName,
        out bool fellBackToAuto)
    {
        resolvedDeviceName = string.Empty;
        fellBackToAuto = false;

        if (devices == null || devices.Length == 0)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(requestedDeviceName))
        {
            for (int i = 0; i < devices.Length; i++)
            {
                if (string.Equals(devices[i].name, requestedDeviceName, StringComparison.Ordinal))
                {
                    resolvedDeviceName = devices[i].name;
                    return true;
                }
            }

            fellBackToAuto = true;
        }

        string autoDevice = ResolveAutoDeviceName(devices);
        if (string.IsNullOrEmpty(autoDevice))
        {
            return false;
        }

        resolvedDeviceName = autoDevice;
        return true;
    }

    public static string ResolveAutoDeviceName(WebCamDevice[] devices)
    {
        if (devices == null || devices.Length == 0)
        {
            return string.Empty;
        }

        string bestName = string.Empty;
        int bestScore = -1;

        for (int i = 0; i < devices.Length; i++)
        {
            string name = devices[i].name;
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            int score = ScoreDeviceName(name);
            if (score > bestScore)
            {
                bestScore = score;
                bestName = name;
            }
        }

        return bestName;
    }

    public static int ScoreDeviceName(string deviceName)
    {
        if (string.IsNullOrEmpty(deviceName))
        {
            return -1;
        }

        if (ContainsIgnoreCase(deviceName, "DroidCam"))
        {
            if (ContainsIgnoreCase(deviceName, "DroidCam Video"))
            {
                return 100;
            }

            if (ContainsIgnoreCase(deviceName, "DroidCam Source"))
            {
                return 95;
            }

            return 90;
        }

        if (ContainsIgnoreCase(deviceName, "Iriun"))
        {
            return 60;
        }

        if (ContainsIgnoreCase(deviceName, "EpocCam"))
        {
            return 50;
        }

        if (ContainsIgnoreCase(deviceName, "Camo"))
        {
            return 40;
        }

        return 10;
    }

    private static bool ContainsIgnoreCase(string source, string value)
    {
        return source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
