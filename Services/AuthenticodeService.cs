using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace WallLift.Services;

public static class AuthenticodeService
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WintrustFileInfo
    {
        public uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WintrustData
    {
        public uint Size;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProvFlags;
        public uint UiContext;
    }

    [DllImport("wintrust.dll", PreserveSig = true, SetLastError = false)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid actionId,
        IntPtr data);

    public static (bool Ok, string Subject, string Error) Verify(string path)
    {
        if (!System.IO.File.Exists(path))
            return (false, "", "File was not found.");

        var fileInfo = new WintrustFileInfo
        {
            Size = (uint)Marshal.SizeOf<WintrustFileInfo>(),
            FilePath = path,
        };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
        var dataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustData>());
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            var data = new WintrustData
            {
                Size = (uint)Marshal.SizeOf<WintrustData>(),
                UiChoice = 2,             // WTD_UI_NONE
                RevocationChecks = 0,     // WTD_REVOKE_NONE
                UnionChoice = 1,          // WTD_CHOICE_FILE
                File = filePtr,
                StateAction = 1,          // WTD_STATEACTION_VERIFY
            };
            Marshal.StructureToPtr(data, dataPtr, false);

            var result = WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, dataPtr);

            data = Marshal.PtrToStructure<WintrustData>(dataPtr);
            data.StateAction = 2;         // WTD_STATEACTION_CLOSE
            Marshal.StructureToPtr(data, dataPtr, false);
            WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, dataPtr);

            var subject = "";
            try
            {
                using var certificate = X509Certificate.CreateFromSignedFile(path);
                subject = certificate.Subject;
            }
            catch { }

            return result == 0
                ? (true, subject, "")
                : (false, subject, $"WinVerifyTrust returned 0x{result:X8}.");
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
        finally
        {
            Marshal.FreeHGlobal(filePtr);
            Marshal.FreeHGlobal(dataPtr);
        }
    }
}
