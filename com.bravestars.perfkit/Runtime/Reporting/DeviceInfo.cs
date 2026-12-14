using System;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>Device description for meta.json and free disk space lookup.</summary>
    internal static class DeviceInfo
    {
        public static void WriteJson(PerfJsonWriter w)
        {
            w.BeginObject()
                .Prop("model", SystemInfo.deviceModel)
                .Prop("deviceName", SystemInfo.deviceName)
                .Prop("deviceType", SystemInfo.deviceType.ToString())
                .Prop("os", SystemInfo.operatingSystem)
                .PropOptional("apiLevel", AndroidApiLevel())
                .Prop("processor", SystemInfo.processorType)
                .Name("chipset").Value(AndroidBuildString("SOC_MODEL") ?? AndroidBuildString("HARDWARE"))
                .Prop("processorCount", SystemInfo.processorCount)
                .Prop("processorFrequencyMHz", SystemInfo.processorFrequency)
                .Prop("systemMemoryMB", SystemInfo.systemMemorySize)
                .Prop("gpu", SystemInfo.graphicsDeviceName)
                .Prop("gpuVendor", SystemInfo.graphicsDeviceVendor)
                .Prop("graphicsApi", SystemInfo.graphicsDeviceType.ToString())
                .Prop("graphicsVersion", SystemInfo.graphicsDeviceVersion)
                .Prop("graphicsMemoryMB", SystemInfo.graphicsMemorySize)
                .Prop("screenWidth", Screen.width)
                .Prop("screenHeight", Screen.height)
                .Prop("dpi", Screen.dpi)
                .Prop("refreshRateHz", Screen.currentResolution.refreshRateRatio.value)
                .Prop("targetFrameRate", Application.targetFrameRate)
                .Prop("vSyncCount", QualitySettings.vSyncCount)
                .Prop("qualityLevel", QualitySettings.names.Length > 0 ? QualitySettings.names[QualitySettings.GetQualityLevel()] : "")
                .EndObject();
        }

        /// <summary>Free bytes on the volume holding <paramref name="path"/>, or -1 when unknown.</summary>
        public static long FreeDiskBytes(string path)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var statFs = new AndroidJavaObject("android.os.StatFs", path))
                    return statFs.Call<long>("getAvailableBytes");
            }
            catch (Exception)
            {
                return -1;
            }
#else
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                return string.IsNullOrEmpty(root) ? -1 : new DriveInfo(root).AvailableFreeSpace;
            }
            catch (Exception)
            {
                return -1;
            }
#endif
        }

        static long AndroidApiLevel()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                    return version.GetStatic<int>("SDK_INT");
            }
            catch (Exception)
            {
                // fall through to parsing
            }
#endif
            var match = Regex.Match(SystemInfo.operatingSystem ?? "", @"API-(\d+)");
            return match.Success ? long.Parse(match.Groups[1].Value) : -1;
        }

        static string AndroidBuildString(string field)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var build = new AndroidJavaClass("android.os.Build"))
                {
                    var value = build.GetStatic<string>(field);
                    return string.IsNullOrEmpty(value) || value == "unknown" ? null : value;
                }
            }
            catch (Exception)
            {
                return null; // SOC_MODEL needs API 31+
            }
#else
            return null;
#endif
        }
    }
}
