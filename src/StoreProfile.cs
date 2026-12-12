using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace StudyDesk
{
    internal static class StoreProfile
    {
        private const int ErrorNoPackage = 15700;
        private const int ErrorInsufficientBuffer = 122;
        private const uint NoPackageRedirection = 0x00010000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetCurrentPackageFamilyName(ref uint length, [Out] StringBuilder name);

        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);

        internal static string GetDataDirectory()
        {
            uint length = 0;
            int status;
            try { status = GetCurrentPackageFamilyName(ref length, null); }
            catch (EntryPointNotFoundException) { status = ErrorNoPackage; }
            if (status == ErrorNoPackage)
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SundayStack");
            if (status != ErrorInsufficientBuffer) throw new Win32Exception(status);

            var packageFamily = new StringBuilder(checked((int)length));
            status = GetCurrentPackageFamilyName(ref length, packageFamily);
            if (status != 0) throw new Win32Exception(status);

            string localAppData = GetOriginalLocalAppData();
            string legacy = Path.Combine(localAppData, "SundayStack");
            string destination = Path.Combine(localAppData, "Packages", packageFamily.ToString(), "LocalState", "SundayStack");
            MigratePortableProfile(legacy, destination);
            return destination;
        }

        private static string GetOriginalLocalAppData()
        {
            var folder = new Guid("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
            IntPtr path;
            int status = SHGetKnownFolderPath(ref folder, NoPackageRedirection, IntPtr.Zero, out path);
            try
            {
                Marshal.ThrowExceptionForHR(status);
                return Marshal.PtrToStringUni(path);
            }
            finally
            {
                Marshal.FreeCoTaskMem(path);
            }
        }

        private static void MigratePortableProfile(string legacy, string destination)
        {
            if (Directory.Exists(destination) || !IsSourceDirectory(legacy)) return;

            string localState = Path.GetDirectoryName(destination);
            Directory.CreateDirectory(localState);
            string staging = Path.Combine(localState, "SundayStack-migration-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                CopyFile(legacy, staging, "study-data.json");
                CopyFile(legacy, staging, "sync-folder.txt");
                CopyFolder(legacy, staging, "Coding", ".json");
                CopyFolder(legacy, staging, "sync", ".json");
                CopyFolder(legacy, staging, "Dot", ".md");

                try { Directory.Move(staging, destination); }
                catch (IOException)
                {
                    if (!Directory.Exists(destination)) throw;
                }
            }
            finally
            {
                // These directories contain only files we copied. Never clean up the source profile.
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void CopyFolder(string legacy, string staging, string name, string extension)
        {
            string source = Path.Combine(legacy, name);
            if (!IsSourceDirectory(source)) return;
            string destination = Path.Combine(staging, name);
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.EnumerateFiles(source))
            {
                if (String.Equals(Path.GetExtension(file), extension, StringComparison.OrdinalIgnoreCase))
                    CopyFile(source, destination, Path.GetFileName(file));
            }
        }

        private static void CopyFile(string sourceDirectory, string destinationDirectory, string name)
        {
            string source = Path.Combine(sourceDirectory, name);
            FileAttributes? attributes = ReadAttributes(source);
            if (!attributes.HasValue) return;
            if ((attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("The portable profile contains a redirected or invalid study file: " + name);
            File.Copy(source, Path.Combine(destinationDirectory, name));
        }

        private static bool IsSourceDirectory(string path)
        {
            FileAttributes? attributes = ReadAttributes(path);
            if (!attributes.HasValue) return false;
            if ((attributes.Value & FileAttributes.Directory) == 0 || (attributes.Value & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The portable profile contains a redirected or invalid study folder: " + Path.GetFileName(path));
            return true;
        }

        private static FileAttributes? ReadAttributes(string path)
        {
            try { return File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
    }
}
