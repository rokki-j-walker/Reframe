using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace WallLift.Services;

public static class AuthenticodeService
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    // SEC-05: chain revocation must be checked; only the "cannot reach the
    // revocation server" HRESULTs degrade to a warning instead of a failure.
    private const uint WtdRevokeWholeChain = 2;
    private const uint CryptERevoked = 0x80092000;
    private const uint CryptENoRevocationCheck = 0x80092010;
    private const uint CryptERevocationOffline = 0x80092012;

    /// <param name="RevocationOffline">
    /// The signature is valid but the revocation server could not be reached;
    /// the caller must surface this as an explicit warning (SEC-05).
    /// </param>
    /// <param name="RevocationNotConfigured">
    /// SEC-13: the certificate carries no revocation endpoints at all
    /// (CRYPT_E_NO_REVOCATION_CHECK) — revocation can never be evaluated for
    /// it. Distinct from a temporary outage so the policy is visible.
    /// </param>
    /// <param name="Thumbprint">SHA1 thumbprint of the signer certificate (SEC-14).</param>
    public sealed record AuthenticodeResult(
        bool Ok, string Subject, string Error,
        bool RevocationOffline = false, bool RevocationNotConfigured = false,
        string Thumbprint = "");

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

    public static AuthenticodeResult Verify(string path)
    {
        if (!System.IO.File.Exists(path))
            return new AuthenticodeResult(false, "", "File was not found.");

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
                UiChoice = 2,                  // WTD_UI_NONE
                RevocationChecks = WtdRevokeWholeChain, // SEC-05: was NONE
                UnionChoice = 1,               // WTD_CHOICE_FILE
                File = filePtr,
                StateAction = 1,               // WTD_STATEACTION_VERIFY
            };
            Marshal.StructureToPtr(data, dataPtr, false);

            var result = WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, dataPtr);

            data = Marshal.PtrToStructure<WintrustData>(dataPtr);
            data.StateAction = 2;              // WTD_STATEACTION_CLOSE
            Marshal.StructureToPtr(data, dataPtr, false);
            WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, dataPtr);

            var subject = "";
            var thumbprint = "";
            try
            {
                using var certificate = X509Certificate.CreateFromSignedFile(path);
                subject = certificate.Subject;
                // SEC-14: the thumbprint lets the caller pin the exact
                // certificate instead of trusting the subject string alone.
                thumbprint = certificate.GetCertHashString();
            }
            catch { }

            if (result == 0)
                return new AuthenticodeResult(true, subject, "", Thumbprint: thumbprint);

            // SEC-05: an unreachable revocation endpoint is not proof of
            // forgery — accept it with an explicit warning. A revoked
            // certificate (CRYPT_E_REVOKED) still fails hard.
            if (result == CryptERevocationOffline)
            {
                LogService.Warning(
                    $"Authenticode: revocation status unavailable for {path} (0x{result:X8}); " +
                    "accepting the signature with a warning.");
                return new AuthenticodeResult(true, subject,
                    $"Revocation status unavailable (0x{result:X8}).",
                    RevocationOffline: true, Thumbprint: thumbprint);
            }

            // SEC-13: 0x80092010 is not "temporarily offline" — the
            // certificate has no CRL/AIA at all, so the status can never be
            // checked. Explicit policy: accept with its *own* warning instead
            // of silently reusing the offline one (rejecting would block
            // updates permanently for certificates without revocation
            // endpoints); the UI shows a separate message for it.
            if (result == CryptENoRevocationCheck)
            {
                LogService.Warning(
                    $"Authenticode: certificate has no revocation information for {path} (0x{result:X8}); " +
                    "SEC-13 policy: accepted with a dedicated warning because revocation " +
                    "can never be evaluated for this certificate.");
                return new AuthenticodeResult(true, subject,
                    $"Certificate carries no revocation information (0x{result:X8}).",
                    RevocationNotConfigured: true, Thumbprint: thumbprint);
            }

            return new AuthenticodeResult(false, subject,
                $"WinVerifyTrust returned 0x{result:X8}.");
        }
        catch (Exception ex)
        {
            return new AuthenticodeResult(false, "", ex.Message);
        }
        finally
        {
            Marshal.FreeHGlobal(filePtr);
            Marshal.FreeHGlobal(dataPtr);
        }
    }
}
