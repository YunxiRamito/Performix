using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PreySense.Core.Diagnostics;

internal static unsafe class CpuMsrTrust
{
    // SHA-256 of namazso.eu's Authenticode public key (X509Certificate.GetPublicKey).
    // Supports updates signed with the same key. Revalidate upstream before key rotation.
    private const string PublisherKey = "5DB8DFB5F6E84A05C4B6240720355138FE539B84967E2A33C2A8A90DDBEC372C";

    internal static bool IsPublisherTrusted(string path, nint handle)
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // GENERIC_VERIFY_V2
        fixed (char* name = path)
        {
            var file = new TrustFile { Size = (uint)sizeof(TrustFile), Path = name, Handle = handle };
            var data = new TrustData
            {
                Size = (uint)sizeof(TrustData),
                UiChoice = 2, // WTD_UI_NONE
                Choice = 1, // WTD_CHOICE_FILE
                File = &file,
                StateAction = 1, // WTD_STATEACTION_VERIFY
                Flags = 0x1000 | 0x10 // CACHE_ONLY_URL_RETRIEVAL, REVOCATION_CHECK_NONE
            };
            try
            {
                if (WinVerifyTrust(-1, &action, &data) != 0 || data.State == 0) return false;
                // Read the leaf from the chain that Windows actually validated.
                nint provider = WTHelperProvDataFromStateData(data.State);
                if (provider == 0) return false;
                nint signer = WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
                if (signer == 0) return false;
                var leaf = WTHelperGetProvCertFromChain(signer, 0);
                if (leaf == null || leaf->Context == 0) return false;
                using var cert = new X509Certificate2(leaf->Context);
                return Convert.ToHexString(SHA256.HashData(cert.GetPublicKey())) == PublisherKey;
            }
            finally
            {
                data.StateAction = 2; // WTD_STATEACTION_CLOSE
                WinVerifyTrust(-1, &action, &data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile
    {
        public uint Size;
        public char* Path;
        public nint Handle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint Policy, Sip;
        public uint UiChoice, Revocation, Choice;
        public TrustFile* File;
        public uint StateAction;
        public nint State, Url;
        public uint Flags, UiContext;
        public nint SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertPrefix
    {
        public uint Size;
        public nint Context;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(nint window, Guid* action, TrustData* data);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint WTHelperProvDataFromStateData(nint state);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint WTHelperGetProvSignerFromChain(nint provider, uint index, int counter, uint counterIndex);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern ProviderCertPrefix* WTHelperGetProvCertFromChain(nint signer, uint index);
}
