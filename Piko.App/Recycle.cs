using System.Runtime.InteropServices;

namespace Piko.App;

/// Sends a file or folder to the Recycle Bin. If Windows cannot recycle it, nothing is deleted.
sealed class RecycleOperation : IDisposable
{
    const uint Delete_ = 3;
    const ushort AllowUndo = 0x40, NoConfirmation = 0x10, Silent = 0x4, WantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Operation
    {
        public nint Window;
        public uint Function;
        public nint From;
        public string? To;
        public ushort Flags;
        public bool Aborted;
        public nint Mappings;
        public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref Operation operation);

    public void Delete(string path)
    {
        // The list of paths ends with two nulls. WantNukeWarning makes Windows ask before any permanent delete.
        if (!System.IO.Path.IsPathFullyQualified(path) || path.IndexOfAny(['*', '?', '\0']) >= 0) throw new IOException("Not a single file or folder.");
        var from = Marshal.StringToHGlobalUni(path + "\0\0");
        try
        {
            var operation = new Operation { Function = Delete_, From = from, Flags = AllowUndo | NoConfirmation | Silent | WantNukeWarning };
            if (SHFileOperationW(ref operation) != 0 || operation.Aborted) throw new IOException("Windows could not move that to the Recycle Bin.");
        }
        finally { Marshal.FreeHGlobal(from); }
    }

    public void Dispose() { }
}
