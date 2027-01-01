// .NET Framework 4.x, x64. Use only the public Intel SDK from the installed
// driver package. No driver setup, privilege requests or service changes.
using System;
using System.Collections;
using PreySense.Core.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Performix.XtuBridge
{
    internal sealed class Program
    {
        private const string SdkHash = "9D8CC72110BB0F77FAD7F2131A79AE0C32416AE8321975EF3099E4828A8B1C63";
        private const string Namespace = "Intel.Overclocking.SDK.Tuning.";
        private static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        private static IntelController Connect()
        {
            const string root = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\";
            Require(Environment.Is64BitProcess &&
                (string)Registry.GetValue(root + "BIOS", "SystemProductName", "") == "Predator PH317-55" &&
                (string)Registry.GetValue(root + "BIOS", "BaseBoardProduct", "") == "RAV4_TLS" &&
                ((string)Registry.GetValue(root + @"CentralProcessor\0", "ProcessorNameString", "")).Contains("i9-11900H"),
                "Unsupported system. Requires PH317-55 with i9-11900H.");

            // Despite its location this particular Intel package is AMD64.
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
            Require(!String.IsNullOrEmpty(folder), "Intel SDK directory missing.");
            string path = Path.Combine(folder, "IntelOverclockingSDK.dll");
            Require(File.Exists(path), "Intel XTU SDK missing.");
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create())
            {
                Require(BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") == SdkHash,
                    "Unsupported Intel XTU SDK. Requires the validated 7.14.2.14 package.");
                var sdk = Assembly.LoadFrom(path);
                Require(String.Equals(sdk.Location, path, StringComparison.OrdinalIgnoreCase), "Unexpected Intel SDK path.");
                var contract = sdk.GetType(Namespace + "ITuningLibrary", true);
                var proposal = sdk.GetType(Namespace + "ClientTuningProposal", true);
                var library = sdk.GetType(Namespace + "TuningLibrary", true).GetProperty("Instance").GetValue(null, null);
                contract.GetMethod("Initialize").Invoke(library, null);
                Require((bool)contract.GetMethod("InitializeCheck").Invoke(library, null) &&
                    ((IList)contract.GetMethod("GetAvailableControls").Invoke(library, null)).Count != 0,
                    "Intel XTU service unavailable or access denied. Check XTU3SERVICE and administrator access.");
                return new IntelController(library, contract, proposal, GuardWrite, Prepare);
            }
        }

        // The parent records the pre-write values and the exact SDK-rounded
        // proposal before acknowledging. A closed pipe or timeout cannot commit.
        private static void Prepare(string before, string target)
        {
            Require(Console.IsInputRedirected && Console.IsOutputRedirected, "Performix confirmation required.");
            Console.WriteLine("READY " + before + "|" + target);
            Console.Out.Flush();
            var reply = System.Threading.Tasks.Task.Factory.StartNew(() => Console.ReadLine());
            Require(reply.Wait(TimeSpan.FromSeconds(10)) && reply.Result == "COMMIT", "CPU change cancelled.");
        }

        private static void GuardWrite(bool requireAc)
        {
            string client = CpuTunerGuard.Check();
            Require(client != CpuTunerGuard.Unknown, "Could not check other tuning apps.");
            Require(client == CpuTunerGuard.Clear, "Close " + client + " before changing CPU settings.");
            Require(!requireAc || SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online,
                "AC power required.");
        }

        private static string Error(Exception e)
        {
            if (e is InvalidOperationException) return e.Message;
            return "XTU operation failed: " + e.GetBaseException().GetType().Name;
        }

        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--check-clients")
            {
                Console.WriteLine("CLIENT " + CpuTunerGuard.Check());
                return;
            }
            int exitCode = 1;
            try
            {
                IntelController.CheckArguments(args);
                using (var mutex = new Mutex(false, @"Local\Performix.IntelXtu.Tuning"))
                {
                    try { Require(mutex.WaitOne(0), "Another tuning operation is active."); }
                    catch (AbandonedMutexException) { mutex.ReleaseMutex(); throw; }
                    try
                    {
                        var bridge = Connect();
                        string snapshot = bridge.Run(args);
                        Console.WriteLine("OK " + snapshot);
                        exitCode = 0;
                    }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch (Exception e) { Console.WriteLine("ERROR " + Error(e)); }
            Environment.Exit(exitCode);
        }
    }
}
