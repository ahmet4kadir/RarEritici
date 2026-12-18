using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RarEritici
{
    /// <summary>Windows dosya sistemi çağrıları: sparse delik açma, disk bilgisi, tanıtıcı arama.</summary>
    internal static class Native
    {
        const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        const uint FSCTL_SET_SPARSE = 0x900C4, FSCTL_SET_ZERO_DATA = 0x980C8;
        const uint FILE_SUPPORTS_SPARSE_FILES = 0x40;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct FileInfoByHandle
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint VolumeSerial, SizeHigh, SizeLow, LinkCount, IndexHigh, IndexLow;
            public bool SameFile(FileInfoByHandle o) =>
                VolumeSerial == o.VolumeSerial && IndexHigh == o.IndexHigh && IndexLow == o.IndexLow;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr template);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, long[] inBuf, int inSize, IntPtr outBuf, int outSize, out int ret, IntPtr ov);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool GetFileInformationByHandle(IntPtr h, out FileInfoByHandle info);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool SetFilePointerEx(IntPtr h, long dist, out long pos, uint method);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetDiskFreeSpaceEx(string dir, out long available, out long total, out long free);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumePathName(string path, StringBuilder root, int len);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetVolumeInformation(string root, StringBuilder label, int labelLen, out uint serial, out uint maxComp, out uint flags, StringBuilder fs, int fsLen);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetCompressedFileSize(string name, out uint high);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern bool CreateHardLink(string newName, string existing, IntPtr sec);
        [DllImport("ntdll")]
        static extern int NtQueryInformationProcess(IntPtr process, int cls, IntPtr buf, int len, out int ret);
        [DllImport("kernel32")]
        internal static extern uint SetThreadExecutionState(uint flags);

        /// <summary>260 karakter sınırını aşmak için \\?\ öneki ekler.</summary>
        internal static string Long(string path)
        {
            if (path.StartsWith(@"\\?\")) return path;
            path = Path.GetFullPath(path);
            return path.StartsWith(@"\\") ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
        }

        internal static SafeFileHandle Open(string path, bool write)
        {
            var h = CreateFile(Long(path), GENERIC_READ | (write ? GENERIC_WRITE : 0), 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) throw Error(Lang.T("Açılamadı: ", "Could not open ") + path);
            return h;
        }

        internal static FileInfoByHandle Info(SafeFileHandle h)
        {
            if (!GetFileInformationByHandle(h.DangerousGetHandle(), out var i)) throw Error(Lang.T("Dosya bilgisi okunamadı", "Could not read file information"));
            return i;
        }

        internal static void SetSparse(SafeFileHandle h)
        {
            if (!DeviceIoControl(h, FSCTL_SET_SPARSE, null, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw Error(Lang.T("Arşiv sparse yapılamadı", "Could not make the archive sparse"));
        }

        /// <summary>[from, to) aralığının diskteki alanını geri verir; dosya boyutu değişmez.</summary>
        internal static void Punch(SafeFileHandle h, long from, long to)
        {
            if (!DeviceIoControl(h, FSCTL_SET_ZERO_DATA, new[] { from, to }, 16, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw Error(Lang.T("Arşivin okunan kısmı boşaltılamadı", "Could not free the part of the archive already read"));
        }

        internal static long Position(IntPtr h)
        {
            if (!SetFilePointerEx(h, 0, out var pos, 1)) throw Error(Lang.T("Arşiv konumu okunamadı", "Could not read the archive position"));
            return pos;
        }

        internal static long AllocatedSize(string path)
        {
            uint low = GetCompressedFileSize(Long(path), out uint high);
            if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) throw Error(Lang.T("Boyut okunamadı: ", "Could not read the size of ") + path);
            return ((long)high << 32) | low;
        }

        internal static long FreeSpace(string dir)
        {
            if (!GetDiskFreeSpaceEx(dir, out var free, out _, out _)) throw Error(Lang.T("Boş alan okunamadı", "Could not read free space"));
            return free;
        }

        internal static (uint Serial, bool Sparse, string FileSystem) Volume(string path)
        {
            var root = new StringBuilder(1024);
            var fs = new StringBuilder(64);
            if (!GetVolumePathName(path, root, root.Capacity) ||
                !GetVolumeInformation(root.ToString(), null, 0, out var serial, out _, out var flags, fs, fs.Capacity))
                throw Error(Lang.T("Disk bilgisi okunamadı", "Could not read drive information"));
            return (serial, (flags & FILE_SUPPORTS_SPARSE_FILES) != 0, fs.ToString());
        }

        /// <summary>
        /// UnRAR kütüphanesinin bu süreçte arşiv için açtığı tanıtıcıyı bulur. Kütüphane okuma konumunu
        /// dışarı vermez; tanıtıcının dosya konumu ise nereye kadar okunduğunu tam olarak söyler.
        /// </summary>
        internal static IntPtr FindReader(string path)
        {
            using (var probe = Open(path, false))
            {
                var target = Info(probe);
                for (int size = 1 << 16; ; size *= 2)
                {
                    IntPtr buf = Marshal.AllocHGlobal(size);
                    try
                    {
                        // 51 = ProcessHandleInformation
                        int st = NtQueryInformationProcess(new IntPtr(-1), 51, buf, size, out _);
                        if (st == unchecked((int)0xC0000004)) continue; // Arabellek küçük
                        if (st != 0) throw new IOException(Lang.T("Süreç tanıtıcıları okunamadı (0x", "Could not read process handles (0x") + st.ToString("X") + ")");

                        const int Entry = 40, First = 16, TypeOffset = 28;
                        long count = Marshal.ReadInt64(buf);
                        int fileType = -1;
                        for (int i = 0; i < count; i++)
                            if (Marshal.ReadIntPtr(buf, First + i * Entry) == probe.DangerousGetHandle())
                                fileType = Marshal.ReadInt32(buf, First + i * Entry + TypeOffset);

                        IntPtr found = IntPtr.Zero;
                        for (int i = 0; i < count; i++)
                        {
                            IntPtr h = Marshal.ReadIntPtr(buf, First + i * Entry);
                            if (h == probe.DangerousGetHandle() || Marshal.ReadInt32(buf, First + i * Entry + TypeOffset) != fileType) continue;
                            if (!GetFileInformationByHandle(h, out var info) || !info.SameFile(target)) continue;
                            if (found != IntPtr.Zero) throw new IOException(Lang.T("Arşiv bu süreçte birden çok kez açık; güvenli biçimde devam edilemiyor.", "The archive is open more than once in this process; can't continue safely."));
                            found = h;
                        }
                        if (found == IntPtr.Zero) throw new IOException(Lang.T("Arşivin okuma konumu bulunamadı.", "Could not find the archive's read position."));
                        return found;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
        }

        /// <summary>"İnternetten indirildi" işaretini okur (yoksa null).</summary>
        internal static byte[] ReadZone(string path)
        {
            using (var h = CreateFile(Long(path) + ":Zone.Identifier", GENERIC_READ, 7, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                using (var f = new FileStream(h, FileAccess.Read))
                {
                    var b = new byte[4096];
                    Array.Resize(ref b, f.Read(b, 0, b.Length));
                    return b;
                }
            }
        }

        internal static void WriteZone(string path, byte[] data)
        {
            using (var h = CreateFile(Long(path) + ":Zone.Identifier", GENERIC_WRITE, 0, IntPtr.Zero, 2, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return;
                using (var f = new FileStream(h, FileAccess.Write)) f.Write(data, 0, data.Length);
            }
        }

        static IOException Error(string what)
        {
            int code = Marshal.GetLastWin32Error();
            return new IOException(what + ": " + new Win32Exception(code).Message, unchecked((int)0x80070000) | code);
        }
    }
}
