using System.ComponentModel;
using System.Runtime.InteropServices;

internal static partial class Checks
{
    // Windows SDK PSS_HANDLE_ENTRY layout for this x64 test project.
    [StructLayout(LayoutKind.Explicit, Size = 136)]
    struct HandleEntry
    {
        [FieldOffset(12)]
        public int ObjectType;
    }

    [DllImport("kernel32.dll")]
    static extern int PssCaptureSnapshot(nint process, uint flags, uint context, out nint snapshot);

    [DllImport("kernel32.dll")]
    static extern int PssFreeSnapshot(nint process, nint snapshot);

    [DllImport("kernel32.dll")]
    static extern int PssWalkMarkerCreate(nint allocator, out nint marker);

    [DllImport("kernel32.dll")]
    static extern int PssWalkMarkerFree(nint marker);

    [DllImport("kernel32.dll")]
    static extern int PssWalkSnapshot(
        nint snapshot,
        int information,
        nint marker,
        out HandleEntry entry,
        int size
    );

    static int SemaphoreCount()
    {
        const int WalkHandles = 2,
            Semaphore = 6,
            NoMoreItems = 259;
        const uint CaptureHandleDetails = 0x04 | 0x10 | 0x20;
        int error = PssCaptureSnapshot(-1, CaptureHandleDetails, 0, out var snapshot);
        if (error != 0)
            throw new Win32Exception(error);
        try
        {
            error = PssWalkMarkerCreate(0, out var marker);
            if (error != 0)
                throw new Win32Exception(error);
            try
            {
                int count = 0;
                while (
                    (
                        error = PssWalkSnapshot(
                            snapshot,
                            WalkHandles,
                            marker,
                            out var entry,
                            Marshal.SizeOf<HandleEntry>()
                        )
                    ) == 0
                )
                    if (entry.ObjectType == Semaphore)
                        count++;
                if (error != NoMoreItems)
                    throw new Win32Exception(error);
                if (count == 0)
                    throw new InvalidOperationException(
                        "Snapshot contains no typed semaphore handles."
                    );
                return count;
            }
            finally
            {
                PssWalkMarkerFree(marker);
            }
        }
        finally
        {
            PssFreeSnapshot(-1, snapshot);
        }
    }
}
