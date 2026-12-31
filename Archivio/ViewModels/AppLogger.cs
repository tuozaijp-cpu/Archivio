using System;
using System.IO;

namespace Archivio.ViewModels
{
    /// <summary>診断用のローカルログ。例外と対象パスのみを記録し、動画内容やメタデータ値は記録しない。</summary>
    public static class AppLogger
    {
        private const long MaxLogBytes = 5 * 1024 * 1024;
        private const int MaxLogGenerations = 3;
        private static readonly object SyncRoot = new();
        private static readonly string LogFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Archivio",
            "Archivio.log");

        public static void Error(string operation, Exception exception, string? targetPath = null)
        {
            try
            {
                var targetLabel = LanguageManager.GetString("Log_Target");
                var target = string.IsNullOrWhiteSpace(targetPath) ? string.Empty : $"{Environment.NewLine}{targetLabel}{targetPath}";
                var entry = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {operation}{target}{Environment.NewLine}{exception}{Environment.NewLine}";
                lock (SyncRoot)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
                    RotateIfNeeded();
                    File.AppendAllText(LogFile, entry);
                }
            }
            catch
            {
                // ログ失敗が本来の操作を妨げないようにする。
            }
        }

        public static void Info(string message, string? targetPath = null)
        {
            try
            {
                var target = string.IsNullOrWhiteSpace(targetPath) ? string.Empty : $"{Environment.NewLine}対象: {targetPath}";
                var entry = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {message}{target}{Environment.NewLine}";
                lock (SyncRoot)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
                    RotateIfNeeded();
                    File.AppendAllText(LogFile, entry);
                }
            }
            catch
            {
                // ログ失敗が本来の操作を妨げないようにする。
            }
        }

        private static void RotateIfNeeded()
        {
            if (!File.Exists(LogFile) || new FileInfo(LogFile).Length < MaxLogBytes)
            {
                return;
            }

            var oldest = $"{LogFile}.{MaxLogGenerations}";
            if (File.Exists(oldest))
            {
                File.Delete(oldest);
            }

            for (var generation = MaxLogGenerations - 1; generation >= 1; generation--)
            {
                var current = $"{LogFile}.{generation}";
                var next = $"{LogFile}.{generation + 1}";
                if (File.Exists(current))
                {
                    File.Move(current, next, overwrite: true);
                }
            }

            File.Move(LogFile, $"{LogFile}.1", overwrite: true);
        }
    }
}
