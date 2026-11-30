using System.Runtime.InteropServices;

namespace WallLift.Services;

internal static class ProcessErrorMode
{
    private const uint SemFailCriticalErrors = 0x0001;
    private const uint SemNoGpfaultErrorBox = 0x0002;
    private const uint SemNoAlignmentFaultExcept = 0x0004;
    private const uint SemNoOpenFileErrorBox = 0x8000;

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    public static void SuppressDialogs()
    {
        SetErrorMode(SemFailCriticalErrors | SemNoGpfaultErrorBox |
                     SemNoAlignmentFaultExcept | SemNoOpenFileErrorBox);
    }
}
