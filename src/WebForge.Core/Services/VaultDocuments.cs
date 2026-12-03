using HtmlAgilityPack;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WebForge.Core.Models;

namespace WebForge.Core.Services;

public sealed record VaultDocument(string Html, string Version, long SizeBytes, DateTime LastModified);

public sealed class DocumentChangedException(string message) : IOException(message);

public partial class VaultService
{
    private readonly object _documentLock = new();
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    [GeneratedRegex("""(<meta\b[^>]*?(?<![\w:-])charset\s*=\s*["']?)([a-zA-Z0-9._-]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlCharsetRegex();

    public VaultDocument ReadVersionedDocument(string relativePath)
    {
        var fullPath = GetFullPath(relativePath);
        var bytes = File.ReadAllBytes(fullPath);
        return new(DecodeHtml(bytes), Convert.ToHexString(SHA256.HashData(bytes)), bytes.LongLength,
            File.GetLastWriteTimeUtc(fullPath));
    }

    public VaultDocument SaveVersionedDocument(string relativePath, string html, HtmlDocumentMeta? meta, string? expectedVersion)
    {
        lock (_documentLock)
        {
            var currentVersion = CheckDocumentVersion(relativePath, expectedVersion);
            SaveHtml(relativePath, html, meta, currentVersion);
            return ReadVersionedDocument(relativePath);
        }
    }

    public VaultDocument PatchDocumentMetadata(string relativePath, HtmlDocumentMeta? meta, string? expectedVersion)
    {
        lock (_documentLock)
        {
            var current = RequireDocumentVersion(relativePath, expectedVersion);
            var existing = MetaExtractor.Extract(current.Html)
                ?? HtmlDocumentMeta.CreateDefault(Path.GetFileNameWithoutExtension(relativePath));
            if (meta == null)
                existing.Pinned = !existing.Pinned;
            else
            {
                existing.Title = string.IsNullOrWhiteSpace(meta.Title)
                    ? Path.GetFileNameWithoutExtension(relativePath) : meta.Title.Trim();
                existing.SourceUrl = meta.SourceUrl?.Trim();
                existing.Tags = meta.Tags ?? [];
                existing.Pinned = meta.Pinned;
                existing.Description = meta.Description?.Trim();
            }
            SaveHtml(relativePath, current.Html, existing, current.Version);
            return ReadVersionedDocument(relativePath);
        }
    }

    private VaultDocument RequireDocumentVersion(string relativePath, string? expectedVersion)
    {
        try
        {
            var document = ReadVersionedDocument(relativePath);
            if (expectedVersion != null && !string.Equals(document.Version, expectedVersion, StringComparison.Ordinal))
                throw new DocumentChangedException("磁盘上的文件已更新。请比较版本后再保存。");
            return document;
        }
        catch (FileNotFoundException)
        {
            throw new DocumentChangedException("原文件已被删除或移动。请将草稿另存为新文件。");
        }
        catch (DirectoryNotFoundException)
        {
            throw new DocumentChangedException("原文件已被删除或移动。请将草稿另存为新文件。");
        }
    }

    private string CheckDocumentVersion(string relativePath, string? expectedVersion)
    {
        try
        {
            using var stream = new FileStream(GetFullPath(relativePath), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var version = Convert.ToHexString(SHA256.HashData(stream));
            if (expectedVersion != null && !string.Equals(version, expectedVersion, StringComparison.Ordinal))
                throw new DocumentChangedException("磁盘上的文件已更新。请比较版本后再保存。");
            return version;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new DocumentChangedException("原文件已被删除或移动。请将草稿另存为新文件。");
        }
    }

    private static string NormalizeHtmlCharset(string html)
    {
        if (!HtmlCharsetRegex().Matches(html).Any(match =>
            !match.Groups[2].Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase))) return html;

        var document = new HtmlDocument();
        document.LoadHtml(html);
        var declarations = document.DocumentNode.Descendants("meta")
            .Where(node => node.Attributes["charset"] != null ||
                node.GetAttributeValue("http-equiv", "").Equals("content-type", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(node => node.StreamPosition);
        foreach (var declaration in declarations)
        {
            var original = html.Substring(declaration.StreamPosition, declaration.OuterLength);
            var updated = HtmlCharsetRegex().Replace(original, "${1}utf-8");
            if (original != updated)
                html = html.Remove(declaration.StreamPosition, original.Length).Insert(declaration.StreamPosition, updated);
        }
        return html;
    }

    private static string DecodeHtml(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()))
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.AsSpan().StartsWith(Encoding.Unicode.GetPreamble()) ||
            bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.GetPreamble()) ||
            bytes.AsSpan().StartsWith(Encoding.UTF32.GetPreamble()) ||
            bytes.AsSpan().StartsWith(new byte[] { 0, 0, 254, 255 }))
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException)
        {
            var header = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 32_768));
            var declared = HtmlCharsetRegex().Match(header).Groups[2].Value;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            try { return Encoding.GetEncoding(declared.Length == 0 ? "GB18030" : declared).GetString(bytes); }
            catch (ArgumentException) { return Encoding.UTF8.GetString(bytes); }
        }
    }
}
