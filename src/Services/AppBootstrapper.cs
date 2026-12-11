using System;
using System.IO;
using System.Reflection;
using YtmLyrics.Interop;

namespace YtmLyrics.Services
{
    internal static class AppBootstrapper
    {
        private const string ResourcePrefix = "res:";
        private const string AppVersionFolder = "1.0.0";

        /// <summary>
        /// Resolves asset/data directories and extracts embedded WebView2 DLLs and web/icon
        /// assets when running as a standalone single-file Lyrica.exe outside the repo.
        /// Must run before any type referencing Microsoft.Web.WebView2 is JIT-compiled.
        /// </summary>
        public static void Initialize(out string assetRoot, out string dataRoot)
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string repoRoot = FindRepoRoot(exeDir);
            if (repoRoot != null)
            {
                assetRoot = repoRoot;
                dataRoot = repoRoot;
                string repoBinDir = File.Exists(Path.Combine(exeDir, "Microsoft.Web.WebView2.Core.dll"))
                    ? exeDir
                    : Path.Combine(repoRoot, "bin");
                if (!File.Exists(Path.Combine(repoBinDir, "Microsoft.Web.WebView2.Core.dll")))
                {
                    string fallbackRuntime = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Lyrica", "runtime", AppVersionFolder);
                    Directory.CreateDirectory(fallbackRuntime);
                    ExtractEmbeddedResources(fallbackRuntime);
                    repoBinDir = Path.Combine(fallbackRuntime, "bin");
                }
                HookRuntimeResolution(repoBinDir);
                return;
            }

            string localAppRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Lyrica");

            string runtimeDir = Path.Combine(localAppRoot, "runtime", AppVersionFolder);
            Directory.CreateDirectory(runtimeDir);
            ExtractEmbeddedResources(runtimeDir);

            // If DLLs sit beside the EXE (e.g. bin\Lyrica.exe), prefer those; otherwise use extracted bin\
            string exeCoreDll = Path.Combine(exeDir, "Microsoft.Web.WebView2.Core.dll");
            string binDir = File.Exists(exeCoreDll)
                ? exeDir
                : Path.Combine(runtimeDir, "bin");

            HookRuntimeResolution(binDir);

            assetRoot = runtimeDir;
            dataRoot = localAppRoot;
        }

        private static string FindRepoRoot(string exeDir)
        {
            DirectoryInfo dir = new DirectoryInfo(exeDir);
            if (IsRepoRoot(dir)) return dir.FullName;
            if (dir.Parent != null && IsRepoRoot(dir.Parent)) return dir.Parent.FullName;
            return null;
        }

        private static bool IsRepoRoot(DirectoryInfo dir)
        {
            return Directory.Exists(Path.Combine(dir.FullName, "src")) &&
                   File.Exists(Path.Combine(dir.FullName, "web", "index.html"));
        }

        private static void ExtractEmbeddedResources(string runtimeDir)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string basePrefix = Path.GetFullPath(runtimeDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            foreach (string resName in asm.GetManifestResourceNames())
            {
                if (!resName.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
                string rel = resName.Substring(ResourcePrefix.Length).Replace('/', Path.DirectorySeparatorChar);
                if (string.IsNullOrEmpty(rel) || rel.Contains("..")) continue;

                string dest = Path.GetFullPath(Path.Combine(runtimeDir, rel));
                if (!dest.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    using (Stream src = asm.GetManifestResourceStream(resName))
                    {
                        if (src == null) continue;
                        string parent = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                        if (File.Exists(dest) && new FileInfo(dest).Length == src.Length)
                        {
                            continue;
                        }

                        using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.Read))
                        {
                            src.CopyTo(fs);
                        }
                    }
                }
                catch
                {
                    // Ignore locked runtime files if another instance already holds them cleanly
                }
            }
        }

        private static void HookRuntimeResolution(string dllDir)
        {
            if (string.IsNullOrEmpty(dllDir) || !Directory.Exists(dllDir)) return;

            try { Win32Api.SetDllDirectory(dllDir); } catch { }

            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                try
                {
                    string simpleName = new AssemblyName(args.Name).Name;
                    if (string.Equals(simpleName, "Microsoft.Web.WebView2.Core", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(simpleName, "Microsoft.Web.WebView2.Wpf", StringComparison.OrdinalIgnoreCase))
                    {
                        string dllPath = Path.Combine(dllDir, simpleName + ".dll");
                        if (File.Exists(dllPath))
                        {
                            return Assembly.LoadFrom(dllPath);
                        }
                    }
                }
                catch { }
                return null;
            };
        }
    }
}
