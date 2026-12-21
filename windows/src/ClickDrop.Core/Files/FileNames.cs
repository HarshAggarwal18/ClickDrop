using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ClickDrop.Core.Files;

public static class FileNames
{
    private const int MaxLength = 180;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>
    /// Turns a name chosen by the other device into a safe file name: no folders, no hidden
    /// direction-changing characters, no characters Windows forbids, no reserved device names, no streams.
    /// </summary>
    public static string Sanitize(string? name)
    {
        name ??= "";
        // Keep only the last path segment, whichever separator the sender used.
        int cut = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (cut >= 0) name = name[(cut + 1)..];

        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Normalize(NormalizationForm.FormC))
        {
            if (char.IsControl(c) || IsInvisibleFormatting(c)) continue;
            sb.Append(c switch
            {
                '<' or '>' or ':' or '"' or '|' or '?' or '*' => '_',
                _ => c,
            });
        }
        string cleaned = sb.ToString().Trim().TrimEnd('.', ' ');
        while (cleaned.StartsWith('.')) cleaned = "_" + cleaned[1..];
        if (cleaned.Length == 0) cleaned = "file";

        string stem = cleaned;
        int dot = cleaned.IndexOf('.');
        if (dot > 0) stem = cleaned[..dot];
        if (Reserved.Contains(stem.TrimEnd(' '))) cleaned = "_" + cleaned;

        if (cleaned.Length > MaxLength)
        {
            string ext = Path.GetExtension(cleaned);
            if (ext.Length > 20) ext = "";
            cleaned = cleaned[..(MaxLength - ext.Length)].TrimEnd('.', ' ') + ext;
        }
        return cleaned;
    }

    /// <summary>
    /// Turns a folder path chosen by the other device into safe relative segments ("Trip/Day 1"): every segment
    /// cleaned like a file name, "." and ".." dropped, no drive or root, at most 12 levels. Null when nothing is left.
    /// </summary>
    public static string? SafeFolder(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        var parts = new List<string>();
        foreach (string raw in dir.Split('/', '\\'))
        {
            string t = raw.Trim();
            if (t.Length == 0 || t == "." || t == "..") continue;
            string clean = Sanitize(t);
            if (clean.Length > 80) clean = clean[..80].TrimEnd('.', ' ');
            parts.Add(clean);
            if (parts.Count == 12) break;
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }

    /// <summary>Lower-case extension including the dot, or "" when there is none.</summary>
    public static string Extension(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot <= 0 || dot == name.Length - 1 ? "" : name[dot..].ToLowerInvariant();
    }

    /// <summary>"photo.jpg" → "photo (1).jpg", "photo (2).jpg", …</summary>
    public static string Numbered(string name, int n)
    {
        string ext = Extension(name);
        string stem = ext.Length > 0 ? name[..^ext.Length] : name;
        return $"{stem} ({n}){(ext.Length > 0 ? name[^ext.Length..] : "")}";
    }

    private static bool IsInvisibleFormatting(char c) =>
        c is '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\u2028' or '\u2029' or '\uFEFF' or '\u061C'
        || (c >= '\u202A' && c <= '\u202E')
        || (c >= '\u2066' && c <= '\u2069');
}
