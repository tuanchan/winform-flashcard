using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TocflQuiz.Models
{
    public sealed class GeminiAppSettings
    {
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "gemini-2.0-flash-lite";
    }

    public sealed class PixabayAppSettings
    {
        public string ApiKey { get; set; } = "";
    }

    public sealed class AuthAppSettings
    {
        public string AccessToken { get; set; } = "";
        public string RefreshToken { get; set; } = "";
        public string UserEmail { get; set; } = "";
        public string UserDisplayName { get; set; } = "";
        public string UserAvatarUrl { get; set; } = "";
        public string UserId { get; set; } = "";
        public string LastSyncAt { get; set; } = "";
    }

    public sealed class AppSettings
    {
        public int LearnSettingsVersion { get; set; }
        public string DatasetRoot { get; set; } = "";
        public Dictionary<string, QuizPreference> QuizPreferences { get; set; } = new();
        public GeminiAppSettings Gemini { get; set; } = new();
        public PixabayAppSettings Pixabay { get; set; } = new();
        public AuthAppSettings Auth { get; set; } = new();
    }
}
