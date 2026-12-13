using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace CampusCommons.Webcam
{
    sealed class DesktopStudyStatus : IDisposable
    {
        Process process;
        string displayed;

        public int ProcessId => process?.Id ?? 0;

        public void Start()
        {
            string app = Path.Combine(StudyRuntimeBootstrap.Root, "app");
            var info = new ProcessStartInfo {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                StandardInputEncoding = new UTF8Encoding(false), WorkingDirectory = app
            };
            switch (StudyRuntimeBootstrap.PlatformId())
            {
                case "macos-arm64":
                    info.FileName = Path.Combine(app, "study-status");
                    break;
                case "windows-x64":
                    info.FileName = StudyRuntimeBootstrap.PythonPath;
                    info.Arguments = "-u \"" + Path.Combine(app, "study_status.py") + "\"";
                    info.EnvironmentVariables["PYTHONUTF8"] = "1";
                    break;
                default: return;
            }
            try { process = Process.Start(info); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is IOException)
            {
                UnityEngine.Debug.LogWarning("Desktop study status is unavailable: " + e.GetType().Name);
            }
        }

        public void Show(string status)
        {
            if (process == null || displayed == status || string.IsNullOrEmpty(status)) return;
            try
            {
                process.StandardInput.WriteLine(status.Replace('\n', ' ').Replace('\r', ' '));
                process.StandardInput.Flush();
                displayed = status;
            }
            catch (IOException) { Dispose(); }
            catch (InvalidOperationException) { Dispose(); }
        }

        public void Dispose()
        {
            if (process == null) return;
            try { process.StandardInput.Close(); }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            process.Dispose();
            process = null;
        }
    }
}
