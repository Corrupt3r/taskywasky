using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace taskywasky
{
    // Read-only: sends the same "get fan speed" request Windows' own Surface driver uses,
    // and reads back a 2-byte value. Nothing is ever written to the fan or the EC.
    static class SurfaceFan
    {
        const string DevicePath = @"\\?\ACPI#MSHW0084#2&daba3ff&0#{99bbc337-05d6-4819-b648-39589febb93e}";
        const uint IoctlCode = 0x04001C48;
        static readonly byte[] Request = { 0x05, 0x01, 0x01, 0x01, 0x01, 0x00, 0x00 };

        static SafeFileHandle handle;
        static DateTime nextOpenTry = DateTime.MinValue;

        public static string LastError = "";

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share,
            IntPtr securityAttributes, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, uint inLen,
            byte[] outBuf, uint outLen, out uint bytesReturned, IntPtr overlapped);

        public static bool TryRead(out int rpm)
        {
            rpm = 0;

            if (handle == null || handle.IsInvalid || handle.IsClosed)
            {
                if (DateTime.UtcNow < nextOpenTry) return false;
                nextOpenTry = DateTime.UtcNow.AddSeconds(5);

                SafeFileHandle h = CreateFileW(DevicePath, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid)
                {
                    int e1 = Marshal.GetLastWin32Error();
                    h = CreateFileW(DevicePath, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (h.IsInvalid)
                    {
                        LastError = "open failed, error " + e1 + "/" + Marshal.GetLastWin32Error();
                        return false;
                    }
                }
                handle = h;
            }

            byte[] resp = new byte[2];
            uint got;
            bool ok = DeviceIoControl(handle, IoctlCode, Request, 7, resp, 2, out got, IntPtr.Zero);
            if (!ok)
            {
                LastError = "read failed, error " + Marshal.GetLastWin32Error();
                handle.Dispose();
                handle = null;
                return false;
            }

            rpm = BitConverter.ToUInt16(resp, 0);
            LastError = "";
            return true;
        }
    }
}