#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace CampusCommons.Webcam
{
    internal sealed class MacStudyCamera : IDisposable
    {
        const string LibSystem = "/usr/lib/libSystem.B.dylib";
        [DllImport(LibSystem)] static extern IntPtr dlopen(string path, int flags);
        [DllImport(LibSystem)] static extern IntPtr dlsym(IntPtr library, string symbol);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr OpenCamera();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ReadCamera(IntPtr camera, ref long sequence,
            out double age, IntPtr destination, int capacity);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void CloseCamera(IntPtr camera);
        static IntPtr library;
        static OpenCamera open;
        static ReadCamera read;
        static CloseCamera close;
        const int Capacity = 512 * 1024;
        IntPtr camera, buffer;
        long sequence;
        double nextRead;
        public byte[] Jpeg { get; private set; }
        public Texture2D Preview { get; private set; }
        public bool Playing => camera != IntPtr.Zero;

        public void Start()
        {
            if (library == IntPtr.Zero)
                library = dlopen(Path.Combine(StudyRuntimeBootstrap.Root, "app", "libstudy_camera.dylib"), 2);
            if (library == IntPtr.Zero) throw new DllNotFoundException("libstudy_camera.dylib");
            open = open ?? Marshal.GetDelegateForFunctionPointer<OpenCamera>(dlsym(library, "study_camera_open"));
            read = read ?? Marshal.GetDelegateForFunctionPointer<ReadCamera>(dlsym(library, "study_camera_read"));
            close = close ?? Marshal.GetDelegateForFunctionPointer<CloseCamera>(dlsym(library, "study_camera_close"));
            if (buffer == IntPtr.Zero) buffer = Marshal.AllocHGlobal(Capacity);
            camera = open();
            if (!Playing) throw new InvalidOperationException("Camera unavailable");
            sequence = 0;
            nextRead = 0;
        }

        public bool Poll(bool showPreview, double now, out double captured)
        {
            captured = 0;
            if (!Playing || now < nextRead) return false;
            nextRead = now + (showPreview ? .12 : .2);
            int size = read(camera, ref sequence, out double age, buffer, Capacity);
            if (size <= 0 || age < 0 || age > 1.5) return false;
            captured = now - age;
            Jpeg = new byte[size];
            Marshal.Copy(buffer, Jpeg, 0, size);
            if (showPreview)
            {
                if (!Preview) Preview = new Texture2D(2, 2, TextureFormat.RGB24, false);
                Preview.LoadImage(Jpeg);
            }
            return true;
        }

        public void Stop()
        {
            if (Playing) close(camera);
            camera = IntPtr.Zero;
            Jpeg = null;
        }

        public void Dispose()
        {
            Stop();
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            buffer = IntPtr.Zero;
            if (Preview) UnityEngine.Object.Destroy(Preview);
            Preview = null;
        }
    }
}
#endif
