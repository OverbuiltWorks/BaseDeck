#pragma warning disable 8603 // the tests compile this with null checks, which the setup file's C# doesn't have

namespace BaseDeck.SetupFile
{
    /// <summary>What this setup file can't be used on, and how failures are explained. No Windows calls here, so the tests can try every case.</summary>
    public static class Rules
    {
        public const ushort X86 = 0x014C, X64 = 0x8664, Arm64 = 0xAA64;
        /// <summary>The oldest supported one; and the first that runs x64 programs on ARM.</summary>
        private const int Windows1903 = 18362, Windows11 = 22000;

        /// <summary>Why the program can't run here, or null.</summary>
        /// <param name="machine">The PC's own processor type, whatever this process runs as.</param>
        /// <param name="forArm">This file carries the ARM version.</param>
        public static string WhyNot(int build, ushort machine, bool forArm)
        {
            if (build < Windows1903) return "BaseDeck needs Windows 11, or Windows 10 version 1903 or newer. This PC has an older Windows: update it first.";
            if (machine != X64 && machine != Arm64) return "BaseDeck needs a 64-bit Windows. This PC has a 32-bit one.";
            if (forArm && machine == X64) return "This download is for PCs with an ARM processor. Get the normal one, without \"arm64\" in its name.";
            if (!forArm && machine == Arm64 && build < Windows11) return "This PC has an ARM processor. Get the download with \"arm64\" in its name.";
            return null;
        }

        /// <summary>Room for the unpacked files and the installed copy.</summary>
        public static string NoRoom(long unpacked, string drive)
        {
            return "There isn't enough room on drive " + drive.TrimEnd('\\') + " BaseDeck needs about " + (unpacked * 2 / 1000000 + 1) + " MB while it is installed. Free some space and open this file again.";
        }

        public const string Damaged = "This download is damaged or incomplete. Download it again.";

        /// <summary>What Windows' error means here; null when it has no special meaning.</summary>
        public static string Explain(int win32Error)
        {
            switch (win32Error)
            {
                // Disk full, in its two forms.
                case 39: case 112: return "The drive is full. Free some space and open this file again.";
                // Blocked by a policy, by Smart App Control, or by a virus scanner.
                case 1260: case 4551: return "Windows' app control doesn't allow BaseDeck on this PC, because it is new and not widely known yet. There is no safe way around that.";
                case 225: case 226: return "The virus scanner stopped BaseDeck. Compare this file's SHA-256 with the one on the download page. If they are the same, please report it there.";
                default: return null;
            }
        }
    }
}
