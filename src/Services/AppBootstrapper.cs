using System;
using System.IO;

namespace YtmLyrics.Services
{
    internal static class AppBootstrapper
    {
        /// <summary>
        /// Resolves asset and user-data directories cleanly without dropping binary DLLs at runtime.
        /// - In dev repo (src\ + web\): uses repo\web and repo\data.
        /// - In portable folder (web\ next to Lyrica.exe): uses exeDir for assets and %LocalAppData%\Lyrica for user data.
        /// </summary>
        public static void Initialize(out string assetRoot, out string dataRoot)
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            string repoRoot = FindRepoRoot(exeDir);
            if (repoRoot != null)
            {
                assetRoot = repoRoot;
                dataRoot = repoRoot;
                return;
            }

            string localAppRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Lyrica");

            if (File.Exists(Path.Combine(exeDir, "web", "index.html")))
            {
                assetRoot = exeDir;
                dataRoot = localAppRoot;
                return;
            }

            assetRoot = exeDir;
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
    }
}
