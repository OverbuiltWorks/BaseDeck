using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

#pragma warning disable 8600, 8603, 8604, 8625 // the tests compile this with null checks, which C# 5 doesn't have

namespace BaseDeck.SetupFile
{
    /// <summary>
    /// The program's files packed into one: a list of names, lengths and contents, cut into blocks that Windows' own
    /// compression (LZMS, in every Windows since 8) makes small. Used by the setup file, by tools/Make-Release.ps1 and by the
    /// tests. PowerShell 5.1 has to compile it, so it keeps to C# 5.
    /// </summary>
    public static class Payload
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("PACKED01");
        private const int BlockSize = 64 * 1024 * 1024;

        // ---- Packing -----------------------------------------------------------------------------

        /// <summary>Packs a folder. The same files give the same result, whatever their dates.</summary>
        public static void Pack(string folder, string packed)
        {
            string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (string f in files) total += new FileInfo(f).Length;
            using (FileStream target = new FileStream(packed, FileMode.CreateNew))
            {
                target.Write(Magic, 0, Magic.Length);
                using (BlockWriter blocks = new BlockWriter(target))
                using (BinaryWriter w = new BinaryWriter(blocks, new UTF8Encoding(false)))
                {
                    w.Write(files.Length);
                    w.Write(total);
                    foreach (string f in files)
                    {
                        using (FileStream s = File.OpenRead(f))
                        {
                            w.Write(f.Substring(root.Length));
                            w.Write(s.Length);
                            w.Flush();
                            s.CopyTo(blocks);
                        }
                    }
                }
            }
        }

        public static string Sha256(Stream s)
        {
            using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        // ---- Unpacking ---------------------------------------------------------------------------

        /// <summary>
        /// Unpacks into a new folder, after checking that the packed data is what it was when it was made.
        /// The files are written here, so none of them carries the mark of a download.
        /// </summary>
        /// <param name="start">Told how many bytes the files take, before the first one is written; may refuse with an exception of its own.</param>
        /// <param name="progress">Told how much is done, from 0 to 1; returns false to stop.</param>
        /// <exception cref="InvalidDataException">The data is damaged, or a name leads out of the folder.</exception>
        /// <exception cref="OperationCanceledException"/>
        public static void Unpack(Stream packed, string sha256, string folder, Action<long> start, Func<double, bool> progress)
        {
            packed.Position = 0;
            if (!string.Equals(Sha256(packed), sha256.Trim(), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The checksum is wrong.");
            string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            if (Directory.Exists(root)) throw new IOException(root + " already exists.");
            using (BinaryReader r = Open(packed))
            {
                int count = r.ReadInt32();
                long rawTotal = r.ReadInt64();
                if (count < 0 || rawTotal < 0) throw new InvalidDataException("The data is damaged.");
                long total = Math.Max(1, rawTotal), done = 0;
                if (start != null) start(total);
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Directory.CreateDirectory(root);
                byte[] buffer = new byte[1 << 20];
                for (int i = 0; i < count; i++)
                {
                    string path = SafePath(root, r.ReadString());
                    if (!seen.Add(path)) throw new InvalidDataException("A file is there twice.");
                    long left = r.ReadInt64();
                    if (left < 0) throw new InvalidDataException("The data is damaged.");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (FileStream f = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    {
                        while (left > 0)
                        {
                            if (progress != null && !progress((double)done / total)) throw new OperationCanceledException();
                            int n = r.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                            if (n <= 0) throw new InvalidDataException("The data ends too early.");
                            f.Write(buffer, 0, n);
                            left -= n;
                            done += n;
                        }
                    }
                }
            }
        }

        private static BinaryReader Open(Stream packed)
        {
            packed.Position = 0;
            byte[] magic = new byte[Magic.Length];
            if (packed.Read(magic, 0, magic.Length) != magic.Length || Encoding.ASCII.GetString(magic) != Encoding.ASCII.GetString(Magic)) throw new InvalidDataException("Not packed data.");
            return new BinaryReader(new BlockReader(packed), new UTF8Encoding(false));
        }

        /// <summary>Only plain names inside the folder: nothing absolute, no "..", no streams, no devices.</summary>
        internal static string SafePath(string root, string name)
        {
            bool bad = name.Length == 0 || name.Length > 200 || name.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|', '/', '\0' }) >= 0;
            foreach (string part in name.Split('\\')) bad |= part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal);
            string path = bad ? null : Path.GetFullPath(Path.Combine(root, name));
            if (path == null || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unexpected file name: " + name);
            return path;
        }

        // ---- Blocks ------------------------------------------------------------------------------

        /// <summary>Each block: its size, its packed size, the packed bytes. A size of 0 ends the data.</summary>
        private sealed class BlockWriter : OneWayStream
        {
            private readonly Stream _to;
            private readonly byte[] _block = new byte[BlockSize];
            private int _used;
            private bool _closed;

            public BlockWriter(Stream to) { _to = to; }
            public override bool CanWrite { get { return true; } }
            public override void Flush() { }

            public override void Write(byte[] b, int offset, int count)
            {
                while (count > 0)
                {
                    int n = Math.Min(count, _block.Length - _used);
                    Buffer.BlockCopy(b, offset, _block, _used, n);
                    _used += n; offset += n; count -= n;
                    if (_used == _block.Length) WriteBlock();
                }
            }

            private void WriteBlock()
            {
                if (_used == 0) return;
                IntPtr handle, size;
                if (!Native.CreateCompressor(Native.Lzms, IntPtr.Zero, out handle)) throw new Win32Exception();
                try
                {
                    // More room than the data itself, for data that can't be made smaller.
                    byte[] packed = new byte[_used + _used / 8 + 65536];
                    if (!Native.Compress(handle, _block, (IntPtr)_used, packed, (IntPtr)packed.Length, out size)) throw new Win32Exception();
                    _to.Write(BitConverter.GetBytes(_used), 0, 4);
                    _to.Write(BitConverter.GetBytes((int)size), 0, 4);
                    _to.Write(packed, 0, (int)size);
                }
                finally { Native.CloseCompressor(handle); }
                _used = 0;
            }

            protected override void Dispose(bool disposing)
            {
                if (!_closed) { _closed = true; WriteBlock(); _to.Write(new byte[8], 0, 8); }
                base.Dispose(disposing);
            }
        }

        private sealed class BlockReader : OneWayStream
        {
            private readonly Stream _from;
            private byte[] _block = new byte[0];
            private int _at;
            private bool _ended;

            public BlockReader(Stream from) { _from = from; }
            public override bool CanRead { get { return true; } }

            public override int Read(byte[] b, int offset, int count)
            {
                if (_at == _block.Length && !_ended) ReadBlock();
                int n = Math.Min(count, _block.Length - _at);
                Buffer.BlockCopy(_block, _at, b, offset, n);
                _at += n;
                return n;
            }

            private void ReadBlock()
            {
                byte[] head = Exactly(8);
                int size = BitConverter.ToInt32(head, 0), packedSize = BitConverter.ToInt32(head, 4);
                _at = 0;
                _block = new byte[0];
                if (size == 0) { _ended = true; return; }
                if (size < 0 || size > BlockSize || packedSize <= 0 || packedSize > BlockSize + BlockSize / 8 + 65536) throw new InvalidDataException("The data is damaged.");
                byte[] packed = Exactly(packedSize), block = new byte[size];
                IntPtr handle, got;
                if (!Native.CreateDecompressor(Native.Lzms, IntPtr.Zero, out handle)) throw new Win32Exception();
                try
                {
                    if (!Native.Decompress(handle, packed, (IntPtr)packed.Length, block, (IntPtr)block.Length, out got) || (int)got != size) throw new InvalidDataException("The data is damaged.");
                }
                finally { Native.CloseDecompressor(handle); }
                _block = block;
            }

            private byte[] Exactly(int count)
            {
                byte[] b = new byte[count];
                for (int at = 0; at < count; )
                {
                    int n = _from.Read(b, at, count - at);
                    if (n <= 0) throw new InvalidDataException("The data ends too early.");
                    at += n;
                }
                return b;
            }
        }

        private abstract class OneWayStream : Stream
        {
            public override bool CanRead { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }

        // Never from the folder this program is in: for the setup file that is the download folder, where a file of this name could be a trap.
        private static class Native
        {
            public const uint Lzms = 5;
            [DllImport("cabinet.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] public static extern bool CreateCompressor(uint algorithm, IntPtr allocation, out IntPtr handle);
            [DllImport("cabinet.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] public static extern bool Compress(IntPtr handle, byte[] data, IntPtr size, byte[] packed, IntPtr room, out IntPtr packedSize);
            [DllImport("cabinet.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] public static extern bool CloseCompressor(IntPtr handle);
            [DllImport("cabinet.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] public static extern bool CreateDecompressor(uint algorithm, IntPtr allocation, out IntPtr handle);
            [DllImport("cabinet.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] public static extern bool Decompress(IntPtr handle, byte[] packed, IntPtr size, byte[] data, IntPtr room, out IntPtr unpackedSize);
            [DllImport("cabinet.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] public static extern bool CloseDecompressor(IntPtr handle);
        }
    }
}
