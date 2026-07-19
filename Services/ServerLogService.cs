#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace TocflQuiz.Services
{
    public static class ServerLogService
    {
        public static readonly List<string> Logs = new();
        public static event Action<string>? OnLogAdded;

        public static readonly string LogFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "TocflQuiz",
            "server_sync.log");

        public static void Log(string message)
        {
            var formatted = $"[{DateTime.Now:HH:mm:ss}] {message}";
            lock (Logs)
            {
                Logs.Add(formatted);
                if (Logs.Count > 1000)
                {
                    Logs.RemoveAt(0);
                }
            }

            try
            {
                var dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.AppendAllText(LogFilePath, formatted + Environment.NewLine);
            }
            catch { }

            OnLogAdded?.Invoke(formatted);
            Debug.WriteLine(formatted);
        }

        public static void Clear()
        {
            lock (Logs)
            {
                Logs.Clear();
            }

            try
            {
                if (File.Exists(LogFilePath))
                {
                    File.Delete(LogFilePath);
                }
            }
            catch { }

            OnLogAdded?.Invoke("CLEAR");
        }
    }
}
