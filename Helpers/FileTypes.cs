using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LiveDrive.Models;

namespace LiveDrive.Helpers
{
    public enum FileKind
    {
        Folder,
        Image,
        Video,
        Audio,
        Pdf,
        Text,
        Document,
        Spreadsheet,
        Presentation,
        Archive,
        Other
    }

    public static class FileTypes
    {
        private static readonly HashSet<string> ViewerImageExtensions = Set(
            ".jpg", ".jpeg", ".jpe", ".png", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".jxr", ".wdp");
        private static readonly HashSet<string> OtherImageExtensions = Set(
            ".heic", ".heif", ".webp", ".dng", ".cr2", ".nef", ".arw", ".raw", ".svg", ".psd");
        private static readonly HashSet<string> VideoExtensions = Set(
            ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".3gp", ".3g2", ".mkv", ".asf", ".mts", ".m2ts");
        private static readonly HashSet<string> AudioExtensions = Set(
            ".mp3", ".m4a", ".wma", ".wav", ".aac", ".flac", ".amr", ".ac3");
        private static readonly HashSet<string> TextExtensions = Set(
            ".txt", ".log", ".json", ".xml", ".csv", ".tsv", ".md", ".markdown", ".ini", ".cfg", ".conf",
            ".config", ".yml", ".yaml", ".css", ".js", ".ps1", ".bat", ".cmd", ".sh", ".reg", ".srt", ".vtt",
            ".cs", ".py", ".sql", ".nfo");
        private static readonly HashSet<string> DocumentExtensions = Set(".doc", ".docx", ".docm", ".odt", ".rtf");
        private static readonly HashSet<string> SpreadsheetExtensions = Set(".xls", ".xlsx", ".xlsm", ".ods");
        private static readonly HashSet<string> PresentationExtensions = Set(".ppt", ".pptx", ".pptm", ".odp");
        private static readonly HashSet<string> ArchiveExtensions = Set(".zip", ".7z", ".rar", ".cab", ".gz", ".tar");

        public static FileKind GetKind(DriveItem item)
        {
            if (item == null)
            {
                return FileKind.Other;
            }
            if (item.IsFolder)
            {
                return FileKind.Folder;
            }

            var extension = GetExtension(item.Name);
            var mimeType = item.MimeType ?? string.Empty;
            if (ViewerImageExtensions.Contains(extension) || OtherImageExtensions.Contains(extension))
            {
                return FileKind.Image;
            }
            if (VideoExtensions.Contains(extension))
            {
                return FileKind.Video;
            }
            if (AudioExtensions.Contains(extension))
            {
                return FileKind.Audio;
            }
            if (extension == ".pdf")
            {
                return FileKind.Pdf;
            }
            if (TextExtensions.Contains(extension))
            {
                return FileKind.Text;
            }
            if (DocumentExtensions.Contains(extension))
            {
                return FileKind.Document;
            }
            if (SpreadsheetExtensions.Contains(extension))
            {
                return FileKind.Spreadsheet;
            }
            if (PresentationExtensions.Contains(extension))
            {
                return FileKind.Presentation;
            }
            if (ArchiveExtensions.Contains(extension))
            {
                return FileKind.Archive;
            }
            if (mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return FileKind.Image;
            }
            if (mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            {
                return FileKind.Video;
            }
            if (mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
            {
                return FileKind.Audio;
            }
            if (mimeType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) &&
                !mimeType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            {
                return FileKind.Text;
            }
            return FileKind.Other;
        }

        // Images that the in-app photo viewer can decode on Windows 10 Mobile.
        public static bool IsViewerImage(DriveItem item)
        {
            return item != null && !item.IsFolder && ViewerImageExtensions.Contains(GetExtension(item.Name));
        }

        public static bool IsOfficeFile(DriveItem item)
        {
            var kind = GetKind(item);
            return kind == FileKind.Document || kind == FileKind.Spreadsheet || kind == FileKind.Presentation;
        }

        public static string GetGlyph(DriveItem item)
        {
            switch (GetKind(item))
            {
                case FileKind.Folder:
                    return "\uE8B7";
                case FileKind.Image:
                    return "\uEB9F";
                case FileKind.Video:
                    return "\uE714";
                case FileKind.Audio:
                    return "\uE8D6";
                case FileKind.Pdf:
                case FileKind.Document:
                    return "\uE8A5";
                case FileKind.Text:
                    return "\uE70B";
                case FileKind.Spreadsheet:
                    return "\uE80A";
                case FileKind.Presentation:
                    return "\uE8A1";
                case FileKind.Archive:
                    return "\uE7B8";
                default:
                    return "\uE7C3";
            }
        }

        public static string GetKindLabel(DriveItem item)
        {
            switch (GetKind(item))
            {
                case FileKind.Folder:
                    return "Folder";
                case FileKind.Image:
                    return "Picture";
                case FileKind.Video:
                    return "Video";
                case FileKind.Audio:
                    return "Audio";
                case FileKind.Pdf:
                    return "PDF document";
                case FileKind.Text:
                    return "Text file";
                case FileKind.Document:
                    return "Word document";
                case FileKind.Spreadsheet:
                    return "Excel workbook";
                case FileKind.Presentation:
                    return "PowerPoint presentation";
                case FileKind.Archive:
                    return "Compressed folder";
                default:
                    var extension = GetExtension(item == null ? null : item.Name);
                    return extension.Length > 1 ? extension.Substring(1).ToUpperInvariant() + " file" : "File";
            }
        }

        public static string GetExtension(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return string.Empty;
            }

            var index = name.LastIndexOf('.');
            return index > 0 && index < name.Length - 1 ? name.Substring(index).ToLowerInvariant() : string.Empty;
        }

        // Keeps the original OneDrive name so the app that opens the file shows it, while
        // removing characters the local file system rejects.
        public static string GetSafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder();
            foreach (var character in name ?? string.Empty)
            {
                builder.Append(Array.IndexOf(invalid, character) >= 0 ? '_' : character);
            }

            var safeName = builder.ToString().Trim().TrimEnd('.');
            if (safeName.Length == 0)
            {
                safeName = "OneDrive file";
            }

            const int maximumLength = 120;
            if (safeName.Length > maximumLength)
            {
                var extension = GetExtension(safeName);
                if (extension.Length > 16)
                {
                    extension = string.Empty;
                }
                safeName = safeName.Substring(0, maximumLength - extension.Length).TrimEnd() + extension;
            }
            return safeName;
        }

        private static HashSet<string> Set(params string[] values)
        {
            return new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
        }
    }
}
