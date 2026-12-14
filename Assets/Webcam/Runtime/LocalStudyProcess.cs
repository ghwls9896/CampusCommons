using System;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace CampusCommons.Webcam
{
    // Owns only the process it starts. No global process-name termination.
    public sealed class LocalStudyProcess : IDisposable
    {
        Process process;
        FileStream usage;
        readonly ConcurrentQueue<string> startupEvents = new ConcurrentQueue<string>();
        public bool TryReadStartupEvent(out string line) => startupEvents.TryDequeue(out line);
        public int? ExitCode
        {
            get { try { return process != null && process.HasExited ? (int?)process.ExitCode : null; }
                  catch (InvalidOperationException) { return null; } }
        }
        public string Origin {get; private set;}
        public string Token {get; private set;}
        public bool Alive {get {try{return process!=null && !process.HasExited;}catch{return false;}}}
        public static string RuntimeDirectory => StudyRuntimeBootstrap.Root;
        public void Start(bool enableScreen, int statusPid, bool primeCamera = false)
        {
            if(process!=null)throw new InvalidOperationException("Already started");
            string root=RuntimeDirectory;
            if(!StudyRuntimeBootstrap.Ready)throw new InvalidOperationException("공부 인식을 준비하고 있습니다. 잠시 기다려 주세요.");
            string python=StudyRuntimeBootstrap.PythonPath;
            string script=Path.Combine(root,"app","live.py");
#if UNITY_EDITOR
            // Pulling new classifiers should not require reinstalling the local model.
            string source = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "..", "Tools", "webcam", "live.py"));
            if (!StudyRuntimeBootstrap.Packaged && File.Exists(source)) script = source;
#endif
            if(!File.Exists(python)||!File.Exists(script))throw new FileNotFoundException("공부 인식 파일이 없습니다. 다시 준비하기를 눌러 주세요.");
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
            int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
            Origin="http://127.0.0.1:"+port;Token=Guid.NewGuid().ToString("N")+Guid.NewGuid().ToString("N");
            var info=new ProcessStartInfo(python) {UseShellExecute=false,CreateNoWindow=true,
                WorkingDirectory=root,RedirectStandardOutput=true,RedirectStandardError=true,
                Arguments="-u "+Quote(script)+" --unity-study --model-dir "+Quote(Path.Combine(root,"model"))+" --cache-dir "+Quote(Path.Combine(root,"hf-cache","hub"))+" --port "+port+
                    (enableScreen ? " --auto-screen" : "")};
            info.EnvironmentVariables["QEV_SESSION_TOKEN"]=Token;
            info.EnvironmentVariables["QEV_PARENT_PID"]=Process.GetCurrentProcess().Id.ToString();
            info.EnvironmentVariables["CAMPUS_QEV_PRIME_CAMERA"] = primeCamera ? "1" : "0";
            if (statusPid > 0) info.EnvironmentVariables["CAMPUS_STATUS_PID"] = statusPid.ToString();
            info.EnvironmentVariables.Remove("PYTHONHOME");
            info.EnvironmentVariables.Remove("PYTHONPATH");
            info.EnvironmentVariables.Remove("CAMPUS_STUDY_HELPER_DIR");
#if UNITY_EDITOR
            if (script == source) info.EnvironmentVariables["CAMPUS_STUDY_HELPER_DIR"] = Path.Combine(root, "app");
#endif
            info.EnvironmentVariables["PYTHONNOUSERSITE"]="1";
            info.EnvironmentVariables["PYTHONUTF8"]="1";
            info.EnvironmentVariables["PYTORCH_ENABLE_MPS_FALLBACK"]="1";
            info.EnvironmentVariables["HF_HUB_OFFLINE"]="1";
            info.EnvironmentVariables["TRANSFORMERS_OFFLINE"]="1";
            process=new Process {StartInfo=info};
            // Drain both pipes; image payloads are never written to them or to files.
            process.OutputDataReceived += (sender, args) => {
                string line = args.Data;
                if (line != null && line.Length <= 128 &&
                    (line.StartsWith("STUDY_STAGE ", StringComparison.Ordinal) || line.StartsWith("STUDY_ERROR ", StringComparison.Ordinal)))
                    startupEvents.Enqueue(line);
            };
            process.ErrorDataReceived += (sender, args) => { };
            try {
                if(StudyRuntimeBootstrap.Packaged) usage=RuntimePackageInstaller.AcquireUsage(root);
                process.Start();process.BeginOutputReadLine();process.BeginErrorReadLine();
            } catch { Dispose(); throw; }
        }
        static string Quote(string s)=>"\""+s.Replace("\"","\\\"")+"\"";
        public void Dispose()
        {
            if(process==null){usage?.Dispose();usage=null;return;}
            try {if(!process.HasExited){process.Kill();process.WaitForExit(5000);}}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            // Keep the lease until the child actually exits, including a delayed OS termination.
            if(Alive && usage!=null) {
                var remaining=usage;usage=null;
                var child=process;process=null;
                System.Threading.Tasks.Task.Run(()=>{try{child.WaitForExit();}finally{remaining.Dispose();child.Dispose();}});
            } else {process.Dispose();process=null;usage?.Dispose();usage=null;}
        }
    }
}
