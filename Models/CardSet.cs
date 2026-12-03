using System;
using System.Collections.Generic;

namespace TocflQuiz.Models
{
    public sealed class CardSet
    {
        public string Id { get; set; } = $"set_{DateTime.Now:yyyyMMdd_HHmmss}";
        public string? ServerId { get; set; }
        public string Title { get; set; } = "Untitled";
        public string? Description { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public string? Language { get; set; }
        public string? LanguageCode { get; set; }
        public string? FolderName { get; set; }
        public string? BaseFolder { get; set; }
        public string? VocabsFilePath { get; set; }
        public string? NotYetFilePath { get; set; }
        public string? ConfigFilePath { get; set; }
        public string? CoverImagePath { get; set; }
        public int VocabCount { get; set; }
        public string? TopicId { get; set; }
        public string SyncOrigin { get; set; } = "local";
        public bool HasLocalNameConflict { get; set; }
        public long Revision { get; set; }
        public string? LastDeviceId { get; set; }
        public string? LastMutationId { get; set; }
        public string LastSyncedHash { get; set; } = "";
        public bool IsFavorite { get; set; }
        public bool IsArchived { get; set; }

        public List<CardItem> Items { get; set; } = new();
    }

    public sealed class CardItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Term { get; set; } = "";
        public string Definition { get; set; } = "";
        public string? Pinyin { get; set; } // optional: lấy từ (...) cuối dòng nếu có
        public bool IsStarred { get; set; }
        public bool IsHidden { get; set; }
        public string? RawText { get; set; }
        public string? InputFormat { get; set; }
        public string? ExtraMeaning { get; set; }
        public string? Note { get; set; }
        public string? ImagePath { get; set; }
        public string? AudioPath { get; set; }
        public int Position { get; set; } = -1;
        public int SrsLevel { get; set; }
        public string? SrsDueDate { get; set; }
        public string? SrsLastReviewedAt { get; set; }
        public int SrsReviewCount { get; set; }
        public int SrsLapseCount { get; set; }
        public double SrsEaseFactor { get; set; } = 2.5;
        public int SrsIntervalDays { get; set; }
        public int SrsCorrectCount { get; set; }
        public long Revision { get; set; }
        public string? LastDeviceId { get; set; }
        public string? LastMutationId { get; set; }
        public string LastSyncedHash { get; set; } = "";
        public long SrsRevision { get; set; }
        public string? SrsLastDeviceId { get; set; }
        public string? SrsLastMutationId { get; set; }
    }
}
