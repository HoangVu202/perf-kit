using System;
using System.IO;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Android 10+: copies the exported zip into Download/PerfKit through MediaStore (visible to the user and to any
    /// file manager, no permission needed) and opens the system share sheet with that content URI.
    /// Main thread only (JNI from the Unity main thread).
    /// </summary>
    internal static class AndroidShare
    {
        const int ChunkBytes = 512 * 1024;

        static bool? supported;

        /// <summary>Cached: the overlay asks every OnGUI.</summary>
        public static bool Supported
        {
            get
            {
                if (supported == null)
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                        supported = version.GetStatic<int>("SDK_INT") >= 29;
#else
                    supported = false;
#endif
                }
                return supported.Value;
            }
        }

        /// <returns>A message for the overlay.</returns>
        public static string SaveToDownloadsAndShare(string zipPath)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Supported)
                return "Share cần Android 10 trở lên. File: " + zipPath;

            var name = Path.GetFileName(zipPath);
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var resolver = activity.Call<AndroidJavaObject>("getContentResolver"))
            using (var values = new AndroidJavaObject("android.content.ContentValues"))
            using (var downloads = new AndroidJavaClass("android.provider.MediaStore$Downloads"))
            using (var collection = downloads.GetStatic<AndroidJavaObject>("EXTERNAL_CONTENT_URI"))
            {
                values.Call("put", "_display_name", name);
                values.Call("put", "mime_type", "application/zip");
                values.Call("put", "relative_path", "Download/PerfKit");

                using (var uri = resolver.Call<AndroidJavaObject>("insert", collection, values))
                {
                    if (uri == null)
                        return "Không tạo được file trong Download. File: " + zipPath;

                    using (var output = resolver.Call<AndroidJavaObject>("openOutputStream", uri))
                    using (var input = File.OpenRead(zipPath))
                    {
                        var buffer = new byte[ChunkBytes];
                        var signed = new sbyte[ChunkBytes];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            Buffer.BlockCopy(buffer, 0, signed, 0, read);
                            if (read == ChunkBytes)
                            {
                                output.Call("write", signed);
                            }
                            else
                            {
                                var last = new sbyte[read];
                                Buffer.BlockCopy(buffer, 0, last, 0, read);
                                output.Call("write", last);
                            }
                        }
                        output.Call("close");
                    }

                    using (var intent = new AndroidJavaObject("android.content.Intent", "android.intent.action.SEND"))
                    {
                        intent.Call<AndroidJavaObject>("setType", "application/zip");
                        intent.Call<AndroidJavaObject>("putExtra", "android.intent.extra.STREAM", uri);
                        intent.Call<AndroidJavaObject>("addFlags", 1); // FLAG_GRANT_READ_URI_PERMISSION
                        using (var intentClass = new AndroidJavaClass("android.content.Intent"))
                        using (var chooser = intentClass.CallStatic<AndroidJavaObject>("createChooser", intent, "PerfKit " + name))
                            activity.Call("startActivity", chooser);
                    }
                }
            }
            return "Đã lưu Download/PerfKit/" + name;
#else
            return "Share chỉ có trên Android. File: " + zipPath;
#endif
        }
    }
}
