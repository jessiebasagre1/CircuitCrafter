#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using UnityEngine.Android;

namespace CircuitCrafter.Assessment
{
    /// <summary>
    /// Saves a CSV where a student can actually find it on an Android phone:
    ///   Files app > Downloads > CircuitCrafter
    ///
    /// WHY THIS EXISTS
    /// Application.persistentDataPath on Android is Android/data/{package}/files. Since Android 11
    /// no file manager can open that folder, so an export written there is saved but unreachable.
    ///
    /// HOW IT SAVES
    ///   Android 10 and newer (API 29+)  MediaStore.Downloads with RELATIVE_PATH. Android creates
    ///                                   the CircuitCrafter folder itself and no storage permission
    ///                                   is needed for a file the app creates.
    ///   Android 9 and older (API 23-28) MediaStore.Downloads does not exist, so the file is written
    ///                                   straight into the public Download folder. That needs the
    ///                                   WRITE_EXTERNAL_STORAGE permission, asked for the first time.
    ///
    /// The whole class is compiled out everywhere except a real Android build, so the Editor and
    /// desktop builds are unaffected. No plugin is needed - it talks to Android through
    /// AndroidJavaObject.
    ///
    /// Never throws: any failure is logged and reported through LastError.
    /// </summary>
    internal static class AndroidPublicExport
    {
        private const string FolderName = "CircuitCrafter";

        /// <summary>Why the last SaveCsv returned null, worded for the learner to read.</summary>
        internal static string LastError { get; private set; }

        /// <summary>Saves the text as a CSV in Downloads/CircuitCrafter. Returns a path to show
        /// the learner, or null if it could not be saved (see LastError).</summary>
        internal static string SaveCsv(string fileName, string content)
        {
            LastError = null;

            try
            {
                return SdkInt() >= 29
                    ? SaveWithMediaStore(fileName, content)
                    : SaveLegacy(fileName, content);
            }
            catch (Exception e)
            {
                Debug.LogError($"[AndroidPublicExport] Couldn't save '{fileName}': {e}");
                LastError = "Couldn't save the CSV to the Downloads folder - see the console for details.";
                return null;
            }
        }

        // ------------------------------------------------------------------
        // Android 10+ : MediaStore
        // ------------------------------------------------------------------

        private static string SaveWithMediaStore(string fileName, string content)
        {
            // MediaStore wants a stream, so the text goes to a temp file first and Android copies
            // it across. That avoids marshalling a byte[] through AndroidJavaObject, which is
            // fiddly, and the copy itself is one call.
            string tempPath = Path.Combine(Application.temporaryCachePath, fileName);
            File.WriteAllText(tempPath, content);

            try
            {
                using (var activity = CurrentActivity())
                using (var resolver = activity.Call<AndroidJavaObject>("getContentResolver"))
                using (var values = new AndroidJavaObject("android.content.ContentValues"))
                using (var downloads = new AndroidJavaClass("android.provider.MediaStore$Downloads"))
                using (var collection = downloads.GetStatic<AndroidJavaObject>("EXTERNAL_CONTENT_URI"))
                {
                    // Android creates "CircuitCrafter" under Download if it does not exist yet.
                    values.Call("put", "_display_name", fileName);
                    values.Call("put", "mime_type", "text/csv");
                    values.Call("put", "relative_path", "Download/" + FolderName);

                    using (var uri = resolver.Call<AndroidJavaObject>("insert", collection, values))
                    {
                        if (uri == null)
                            throw new IOException("MediaStore.insert returned null - Android refused to create the file.");

                        using (var input = new AndroidJavaObject("java.io.FileInputStream", tempPath))
                        using (var output = resolver.Call<AndroidJavaObject>("openOutputStream", uri))
                        using (var fileUtils = new AndroidJavaClass("android.os.FileUtils"))
                        {
                            try
                            {
                                fileUtils.CallStatic<long>("copy", input, output);
                                output.Call("flush");
                            }
                            finally
                            {
                                // Disposing the C# wrapper does NOT close the Java stream.
                                input.Call("close");
                                output.Call("close");
                            }
                        }
                    }
                }
            }
            finally
            {
                try { File.Delete(tempPath); } catch (Exception) { /* a leftover cache file is harmless */ }
            }

            return "Downloads/" + FolderName + "/" + fileName;
        }

        // ------------------------------------------------------------------
        // Android 9 and older : direct write
        // ------------------------------------------------------------------

        private static string SaveLegacy(string fileName, string content)
        {
            if (!Permission.HasUserAuthorizedPermission(Permission.ExternalStorageWrite))
            {
                // The answer arrives after the learner taps Allow, which is too late for this call
                // to wait on - so this export stops here and the next tap goes through.
                Permission.RequestUserPermission(Permission.ExternalStorageWrite);
                LastError = "Allow storage access when asked, then tap Export again.";
                return null;
            }

            string downloads;
            using (var env = new AndroidJavaClass("android.os.Environment"))
            using (var dir = env.CallStatic<AndroidJavaObject>("getExternalStoragePublicDirectory", "Download"))
                downloads = dir.Call<string>("getAbsolutePath");

            string folder = Path.Combine(downloads, FolderName);
            Directory.CreateDirectory(folder);

            string path = Path.Combine(folder, fileName);
            File.WriteAllText(path, content);

            TryScan(path);
            return path;
        }

        /// <summary>Tells Android a new file exists, so it shows up in a PC's file browser over USB
        /// without a restart. Cosmetic - a failure here does not matter.</summary>
        private static void TryScan(string path)
        {
            try
            {
                using (var activity = CurrentActivity())
                using (var scanner = new AndroidJavaClass("android.media.MediaScannerConnection"))
                {
                    scanner.CallStatic("scanFile", activity, new[] { path }, new[] { "text/csv" }, null);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[AndroidPublicExport] Saved, but couldn't refresh the media index: {e.Message}");
            }
        }

        // ------------------------------------------------------------------

        private static int SdkInt()
        {
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                return version.GetStatic<int>("SDK_INT");
        }

        private static AndroidJavaObject CurrentActivity()
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                return player.GetStatic<AndroidJavaObject>("currentActivity");
        }
    }
}
#endif
