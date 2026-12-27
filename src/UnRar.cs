using System;
using System.Runtime.InteropServices;

namespace RarEritici
{
    internal sealed class RarEntry
    {
        public string Name, RedirName;
        public uint Flags, HostOS, UnpVer, Attributes, RedirType;
        public long Size, MTime, CTime, ATime;
        public bool IsDirectory => (Flags & 0x20) != 0;
        public bool SplitBefore => (Flags & 0x01) != 0;
        public bool Solid => (Flags & 0x10) != 0;
        public bool Encrypted => (Flags & 0x04) != 0;
        public bool SizeKnown => Size >= 0 && Size < 0x7fffffff00000000;
    }

    /// <summary>Motorun iki geçişte de kullandığı ortak okuyucu. Dönüş değerleri UnRAR kodlarıdır.</summary>
    internal interface IArchiveReader : IDisposable
    {
        int ReadHeader(out RarEntry e);
        int Process();
    }

    /// <summary>RARLAB'ın resmi UnRAR64.dll kütüphanesi için ince sarmalayıcı.</summary>
    internal sealed class UnRar : IArchiveReader
    {
        internal const int EndArchive = 10, BadData = 12, MissingPassword = 22, BadPassword = 24;
        internal const int MsgProcessData = 1, MsgVolume = 3, MsgPassword = 4, MsgLargeDict = 5;
        const int HeaderSize = 10244, NameChars = 32768;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate int Callback(uint msg, IntPtr user, IntPtr p1, IntPtr p2);

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct OpenData
        {
            public IntPtr ArcName, ArcNameW;
            public uint OpenMode, OpenResult;
            public IntPtr CmtBuf;
            public uint CmtBufSize, CmtSize, CmtState, Flags;
            public IntPtr Callback, UserData;
            public uint OpFlags;
            public IntPtr CmtBufW, Motw;
            public uint MaxDiskWrite, MaxAllocate, MaxRuntime;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)] public uint[] Reserved;
        }

        [DllImport("UnRAR64.dll")] static extern IntPtr RAROpenArchiveEx(ref OpenData d);
        [DllImport("UnRAR64.dll")] static extern int RARCloseArchive(IntPtr h);
        [DllImport("UnRAR64.dll")] static extern int RARReadHeaderEx(IntPtr h, IntPtr header);
        [DllImport("UnRAR64.dll")] static extern int RARProcessFileW(IntPtr h, int op, IntPtr path, IntPtr name);

        readonly Callback callback; // Yerel kod kullandığı sürece çöp toplayıcıdan korunur.
        readonly byte[] zeros = new byte[HeaderSize];
        IntPtr handle, header, name, redir;

        public int OpenResult { get; }
        public uint Flags { get; }

        public UnRar(string path, Callback cb)
        {
            callback = cb;
            IntPtr pathPtr = Marshal.StringToHGlobalUni(path);
            try
            {
                var d = new OpenData
                {
                    ArcNameW = pathPtr,
                    OpenMode = 1,  // RAR_OM_EXTRACT
                    OpFlags = 2,   // ROADOF_SHARED: okunurken delik açabilmek için
                    Callback = Marshal.GetFunctionPointerForDelegate(cb),
                    Reserved = new uint[20],
                };
                handle = RAROpenArchiveEx(ref d);
                OpenResult = handle == IntPtr.Zero && d.OpenResult == 0 ? 21 : (int)d.OpenResult;
                Flags = d.Flags;
            }
            finally { Marshal.FreeHGlobal(pathPtr); }
            header = Marshal.AllocHGlobal(HeaderSize);
            name = Marshal.AllocHGlobal(NameChars * 2);
            redir = Marshal.AllocHGlobal(NameChars * 2);
        }

        /// <summary>Sonraki kaydı okur. Sayılar, unrar.h'deki RARHeaderDataEx alanlarının (pack 1, x64) konumlarıdır.</summary>
        public int ReadHeader(out RarEntry e)
        {
            e = null;
            Marshal.Copy(zeros, 0, header, HeaderSize);
            Marshal.WriteInt16(name, 0);
            Marshal.WriteInt16(redir, 0);
            Marshal.WriteIntPtr(header, 6252, redir);
            Marshal.WriteInt32(header, 6260, NameChars);
            Marshal.WriteIntPtr(header, 6304, name);
            Marshal.WriteInt32(header, 6312, NameChars);
            int r = RARReadHeaderEx(handle, header);
            if (r != 0) return r;
            e = new RarEntry
            {
                Name = Marshal.PtrToStringUni(name),
                RedirName = Marshal.PtrToStringUni(redir),
                Flags = U(6144), Size = L(6156), HostOS = U(6164), UnpVer = U(6176), Attributes = U(6184), RedirType = U(6248),
                MTime = L(6268), CTime = L(6276), ATime = L(6284),
            };
            return 0;
        }

        /// <summary>
        /// Geçerli kaydı her zaman TEST modunda işler: veri geri çağrıyla gelir, diske biz yazarız.
        /// EXTRACT modu hedef dosyanın tamamını önceden ayırdığı için iki kat alan isterdi.
        /// </summary>
        public int Process() => RARProcessFileW(handle, 1, IntPtr.Zero, IntPtr.Zero);

        /// <summary>Geçerli kaydı okumadan geçer.</summary>
        public int Skip() => RARProcessFileW(handle, 0, IntPtr.Zero, IntPtr.Zero);

        uint U(int off) => (uint)Marshal.ReadInt32(header, off);
        long L(int off) => Marshal.ReadInt64(header, off);

        public void Dispose()
        {
            if (handle != IntPtr.Zero) RARCloseArchive(handle);
            handle = IntPtr.Zero;
            Marshal.FreeHGlobal(header); Marshal.FreeHGlobal(name); Marshal.FreeHGlobal(redir);
            header = name = redir = IntPtr.Zero;
            GC.KeepAlive(callback);
        }

        internal static string Describe(int code)
        {
            switch (code)
            {
                case 11: return Lang.T("Bellek yetersiz.", "Not enough memory.");
                case 12: return Lang.T("Arşiv bozuk (sağlama hatası).", "The archive is corrupt (checksum error).");
                case 13: case 14: return Lang.T("Bu dosya geçerli bir RAR arşivi değil.", "This file is not a valid RAR archive.");
                case 15: return Lang.T("Arşiv ya da sonraki parçası açılamadı. Bütün parçalar aynı klasörde mi?", "The archive or its next part could not be opened. Are all parts in the same folder?");
                case 18: return Lang.T("Arşiv okunurken disk hatası oluştu.", "A disk error occurred while reading the archive.");
                case 24: return Lang.T("Parola yanlış.", "Wrong password.");
                case 25: return Lang.T("Arşivin sözlük boyutu çok büyük.", "The archive's dictionary size is too large.");
                default: return Lang.T("UnRAR hatası (kod ", "UnRAR error (code ") + code + ").";
            }
        }
    }
}
