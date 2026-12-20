using System;
using System.Collections.Generic;

namespace ClickDrop.Core.Files;

public enum FileCategory
{
    Image,
    Video,
    Audio,
    Document,
    Archive,
    Program,
    Other,
}

/// <summary>What the receiving PC does with a file once its bytes are verified.</summary>
public sealed record FileVerdict(FileCategory Category, bool Hold, string? HoldReason);

/// <summary>
/// Type rules. The extension says what a file claims to be; the first bytes say what it is.
/// Programs, scripts, archives and files whose contents don't match their name are held for review.
/// </summary>
public static class FileTypes
{
    public const int SniffLength = 64;

    private static readonly HashSet<string> Images = Set(".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".avif", ".bmp", ".tif", ".tiff", ".dng", ".raw", ".cr2", ".nef", ".arw");
    private static readonly HashSet<string> Videos = Set(".mp4", ".m4v", ".mov", ".3gp", ".mkv", ".webm", ".avi", ".wmv", ".mpg", ".mpeg", ".ts", ".m2ts");
    private static readonly HashSet<string> Audio = Set(".mp3", ".m4a", ".aac", ".wav", ".flac", ".ogg", ".opus", ".wma", ".amr");
    private static readonly HashSet<string> Documents = Set(".pdf", ".txt", ".md", ".csv", ".rtf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".epub", ".json", ".xml", ".log");
    private static readonly HashSet<string> Archives = Set(".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".cab", ".iso", ".img", ".vhd", ".vhdx", ".wim");

    /// <summary>Formats Windows can run, or that run code when opened.</summary>
    private static readonly HashSet<string> WindowsPrograms = Set(
        ".exe", ".com", ".scr", ".pif", ".msi", ".msp", ".mst", ".msix", ".msixbundle", ".appx", ".appxbundle",
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".wsc", ".ws",
        ".hta", ".cpl", ".msc", ".jar", ".lnk", ".url", ".scf", ".reg", ".inf", ".dll", ".sys", ".drv", ".ocx", ".chm",
        ".application", ".appref-ms", ".gadget", ".settingcontent-ms", ".library-ms", ".search-ms", ".xll", ".iqy", ".slk",
        ".diagcab", ".vsto", ".theme", ".msh", ".msh1", ".sct", ".xbap", ".ade", ".adp", ".one", ".onepkg",
        ".docm", ".dotm", ".xlsm", ".xltm", ".xlam", ".pptm", ".potm", ".ppam",
        ".html", ".htm", ".mht", ".mhtml", ".xht", ".xhtml", ".svg", ".py", ".pyw", ".sh", ".apk", ".apks", ".xapk", ".apkm");

    /// <summary>Formats that install apps on Android. Never accepted by the phone.</summary>
    private static readonly HashSet<string> AndroidInstallers = Set(".apk", ".apks", ".apkm", ".xapk", ".aab", ".dex");

    public static FileCategory CategoryOf(string name)
    {
        string ext = FileNames.Extension(name);
        if (Images.Contains(ext)) return FileCategory.Image;
        if (Videos.Contains(ext)) return FileCategory.Video;
        if (Audio.Contains(ext)) return FileCategory.Audio;
        if (Documents.Contains(ext)) return FileCategory.Document;
        if (Archives.Contains(ext)) return FileCategory.Archive;
        if (WindowsPrograms.Contains(ext) || AndroidInstallers.Contains(ext)) return FileCategory.Program;
        return FileCategory.Other;
    }

    public static bool IsAndroidInstaller(string name) => AndroidInstallers.Contains(FileNames.Extension(name));

    /// <summary>Decides where a verified file goes on Windows. <paramref name="header"/> is its first bytes.</summary>
    public static FileVerdict ClassifyForWindows(string name, ReadOnlySpan<byte> header)
    {
        string ext = FileNames.Extension(name);
        FileCategory category = CategoryOf(name);
        string sniffed = Sniff(header);

        if (sniffed is "pe" or "elf" or "dex")
            return new FileVerdict(FileCategory.Program, true, "This file is a program. Programs are held for review.");
        if (WindowsPrograms.Contains(ext) || AndroidInstallers.Contains(ext))
            return new FileVerdict(FileCategory.Program, true, "Programs and scripts are held for review.");
        if (sniffed == "zip-encrypted")
            return new FileVerdict(FileCategory.Archive, true, "Encrypted archive. It can't be checked, so it is held.");
        if (Archives.Contains(ext) || sniffed is "rar" or "7z")
            return new FileVerdict(FileCategory.Archive, true, "Archives are held until you release them.");
        if (sniffed == "script")
            return new FileVerdict(FileCategory.Program, true, "This file is a script. Scripts are held for review.");
        if (IsMismatch(ext, sniffed, header.Length))
            return new FileVerdict(category, true, $"Its contents don't match the {ext} name.");
        return new FileVerdict(category, false, null);
    }

    /// <summary>True when an extension promises a format whose signature is missing.</summary>
    public static bool IsMismatch(string ext, string sniffed, int headerLength)
    {
        if (headerLength < 12) return false;
        string? expected = ext switch
        {
            ".jpg" or ".jpeg" => "jpeg",
            ".png" => "png",
            ".gif" => "gif",
            ".webp" => "webp",
            ".bmp" => "bmp",
            ".tif" or ".tiff" => "tiff",
            ".heic" or ".heif" or ".avif" or ".mp4" or ".m4v" or ".mov" or ".3gp" or ".m4a" => "ftyp",
            ".mkv" or ".webm" => "ebml",
            ".pdf" => "pdf",
            ".zip" or ".docx" or ".xlsx" or ".pptx" or ".odt" or ".ods" or ".odp" or ".epub" => "zip",
            _ => null,
        };
        if (expected is null) return false;
        if (expected == "zip") return sniffed is not ("zip" or "zip-encrypted");
        if (expected == "pdf") return sniffed != "pdf" && sniffed != "pdf-late";
        return sniffed != expected;
    }

    /// <summary>Identifies a format from its first bytes. Returns "" when unknown.</summary>
    public static string Sniff(ReadOnlySpan<byte> h)
    {
        if (h.Length >= 2 && h[0] == 'M' && h[1] == 'Z') return "pe";
        if (h.Length >= 4 && h[0] == 0x7F && h[1] == 'E' && h[2] == 'L' && h[3] == 'F') return "elf";
        if (h.Length >= 4 && h[0] == 'd' && h[1] == 'e' && h[2] == 'x' && h[3] == '\n') return "dex";
        if (h.Length >= 4 && h[0] == 'P' && h[1] == 'K' && (h[2] == 3 || h[2] == 5 || h[2] == 7))
        {
            // Local file header general-purpose flag bit 0 = encrypted entry.
            bool encrypted = h[2] == 3 && h.Length >= 8 && (h[6] & 1) == 1;
            return encrypted ? "zip-encrypted" : "zip";
        }
        if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return "jpeg";
        if (h.Length >= 8 && h[0] == 0x89 && h[1] == 'P' && h[2] == 'N' && h[3] == 'G') return "png";
        if (h.Length >= 4 && h[0] == 'G' && h[1] == 'I' && h[2] == 'F' && h[3] == '8') return "gif";
        if (h.Length >= 12 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F')
        {
            if (h[8] == 'W' && h[9] == 'E' && h[10] == 'B' && h[11] == 'P') return "webp";
            if (h[8] == 'A' && h[9] == 'V' && h[10] == 'I') return "avi";
            if (h[8] == 'W' && h[9] == 'A' && h[10] == 'V' && h[11] == 'E') return "wav";
            return "riff";
        }
        if (h.Length >= 12 && h[4] == 'f' && h[5] == 't' && h[6] == 'y' && h[7] == 'p') return "ftyp";
        if (h.Length >= 4 && h[0] == 0x1A && h[1] == 0x45 && h[2] == 0xDF && h[3] == 0xA3) return "ebml";
        if (h.Length >= 4 && h[0] == '%' && h[1] == 'P' && h[2] == 'D' && h[3] == 'F') return "pdf";
        if (h.Length >= 2 && h[0] == 'B' && h[1] == 'M') return "bmp";
        if (h.Length >= 4 && ((h[0] == 'I' && h[1] == 'I' && h[2] == 42 && h[3] == 0) || (h[0] == 'M' && h[1] == 'M' && h[2] == 0 && h[3] == 42))) return "tiff";
        if (h.Length >= 4 && h[0] == 'R' && h[1] == 'a' && h[2] == 'r' && h[3] == '!') return "rar";
        if (h.Length >= 6 && h[0] == '7' && h[1] == 'z' && h[2] == 0xBC && h[3] == 0xAF && h[4] == 0x27 && h[5] == 0x1C) return "7z";
        if (h.Length >= 2 && h[0] == 0x1F && h[1] == 0x8B) return "gzip";
        if (h.Length >= 2 && h[0] == '#' && h[1] == '!') return "script";
        if (h.Length >= 4 && h[0] == 0xD0 && h[1] == 0xCF && h[2] == 0x11 && h[3] == 0xE0) return "ole";
        if (h.Length >= 3 && h[0] == 'I' && h[1] == 'D' && h[2] == '3') return "mp3";
        if (h.Length >= 4 && h[0] == 'O' && h[1] == 'g' && h[2] == 'g' && h[3] == 'S') return "ogg";
        if (h.Length >= 4 && h[0] == 'f' && h[1] == 'L' && h[2] == 'a' && h[3] == 'C') return "flac";
        // Some PDF writers put bytes before the signature; it must appear in the first 1 KB.
        if (h.IndexOf("%PDF"u8) > 0) return "pdf-late";
        return "";
    }

    private static HashSet<string> Set(params string[] items) => new(items, StringComparer.OrdinalIgnoreCase);
}
