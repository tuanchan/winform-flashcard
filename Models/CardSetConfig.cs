using System;
using TocflQuiz.Services;

namespace TocflQuiz.Models
{
    public sealed class CardSetConfig
    {
        public string? ServerId { get; set; }
        public string Title { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string Language { get; set; } = "";
        public string LanguageCode { get; set; } = "";
        public int VocabCount { get; set; }
        public string FolderName { get; set; } = "";
        public string CoverImagePath { get; set; } = "";
        public string? TopicId { get; set; }
        public string SyncOrigin { get; set; } = "local";
        public bool HasLocalNameConflict { get; set; }
        public long Revision { get; set; }
        public string? LastDeviceId { get; set; }
        public string? LastMutationId { get; set; }
        public string LastSyncedHash { get; set; } = "";
        public bool IsFavorite { get; set; }
        public bool IsArchived { get; set; }
        public string RelativeVocabPath { get; set; } = $"{CardSetStorage.VocabsFolderNameValue}/{CardSetStorage.VocabsFileNameValue}";
        public string RelativeNotYetPath { get; set; } = $"{CardSetStorage.VocabsFolderNameValue}/{CardSetStorage.NotYetFileNameValue}";
        public string RelativeAudioDir { get; set; } = $"{CardSetStorage.VocabsFolderNameValue}/{CardSetStorage.AudioFolderNameValue}";
    }
}
