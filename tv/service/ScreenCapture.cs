using System;
using System.Runtime.InteropServices;

namespace Service
{
    // ARM32 layout reported for Tizen 6.0 in lowryn/HyperTizen#2 and
    // exzos28/tizen-os-ambilight#55. The video_main header is different.
    sealed unsafe class ScreenCapture : IVideoPlaneSource
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int CaptureScreen(int width, int height, IntPtr info);
        private readonly CaptureScreen _call;
        private readonly Buffer _header = new Buffer(256);
        private readonly Buffer _y = new Buffer(1024 * 1024);
        private readonly Buffer _uv = new Buffer(2 * 1024 * 1024);
        private bool _blocked;

        // Like SecVideoPlane, keep one instance and stable pointers for the process.
        private sealed class Buffer
        {
            private const int Guard = 128;
            private readonly int _size;
            public readonly IntPtr Pointer;
            public Span<byte> Data => new Span<byte>((void*)Pointer, _size);

            public Buffer(int size)
            {
                _size = size;
                var start = Marshal.AllocHGlobal(size + 2 * Guard);
                Pointer = start + Guard;
                new Span<byte>((void*)start, size + 2 * Guard).Fill(0xa5);
                Data.Clear();
            }

            public bool Intact()
            {
                var p = (byte*)Pointer;
                for (int i = 0; i < Guard; i++)
                    if (p[i - Guard] != 0xa5 || p[_size + i] != 0xa5) return false;
                return true;
            }
        }

        private ScreenCapture(CaptureScreen call) => _call = call;
        public ReadOnlySpan<byte> Y => _y.Data;
        public ReadOnlySpan<byte> C => _uv.Data;

        public static ScreenCapture Load()
        {
            if (IntPtr.Size != 4 || RuntimeInformation.ProcessArchitecture != Architecture.Arm ||
                !Tizen.System.Information.TryGetValue("http://tizen.org/feature/platform.version", out string version) ||
                !(version == "6.0" || version.StartsWith("6.0.", StringComparison.Ordinal)))
                throw new PlatformNotSupportedException("Capture Screen требует Tizen 6.0 ARM32");
            const string lib = "libsec-video-capture.so.0";
            if (!NativeLibrary.TryLoad(lib, out var handle) && !NativeLibrary.TryLoad("/usr/lib/" + lib, out handle))
                throw new DllNotFoundException(lib);
            if (!NativeLibrary.TryGetExport(handle, "secvideo_api_capture_screen", out var entry))
            {
                NativeLibrary.Free(handle);
                throw new EntryPointNotFoundException("secvideo_api_capture_screen");
            }
            return new ScreenCapture(Marshal.GetDelegateForFunctionPointer<CaptureScreen>(entry));
        }

        public int Capture(int width, int height, out int w, out int h, out int yp, out int cp)
        {
            w = h = yp = cp = 0;
            if (_blocked) throw new InvalidOperationException("Capture Screen отключён после ошибки буфера");
            _header.Data.Clear();
            var ptr = _header.Pointer;
            // Test the caller-sized NV12 layout from lowryn/HyperTizen#2 only
            // below the smallest full-frame size observed on LS03A. Retain the
            // large physical allocations and guards if firmware ignores the sizes.
            bool small = width < 240;
            int pixels = checked(width * height);
            Marshal.WriteInt32(ptr, 0, small ? pixels : _y.Data.Length);
            Marshal.WriteInt32(ptr, 4, small ? pixels / 2 : _uv.Data.Length);
            Marshal.WriteIntPtr(ptr, 16, _y.Pointer);
            Marshal.WriteIntPtr(ptr, 20, _uv.Pointer);
            int rc = _call(width, height, ptr);
            if (!_header.Intact() || !_y.Intact() || !_uv.Intact())
            {
                _blocked = true;
                throw new InvalidOperationException("Capture Screen: несовместимый буфер");
            }
            if (rc != 0) return rc;
            if (Marshal.ReadInt32(ptr, 28) != 0) return VideoPlaneCapture.Protected;
            w = Marshal.ReadInt32(ptr, 8);
            h = Marshal.ReadInt32(ptr, 12);
            if (Marshal.ReadInt32(ptr, 24) != 0 || (w & 1) != 0 || (h & 1) != 0 ||
                w < Nv12.MinW || w > Nv12.MaxW || h < Nv12.MinH || h > Nv12.MaxH)
                throw new InvalidOperationException($"Capture Screen: неизвестный формат {w}×{h}");
            if (small && w * h > pixels)
                throw new InvalidOperationException($"Capture Screen: ответ {w}×{h} превышает запрос. Выберите 240×136");
            yp = cp = w;
            return 0;
        }
    }
}
