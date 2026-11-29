using System.Security.Cryptography;
using System.Text;

namespace Swoovr.Client;

/// <summary>
/// D474 (#663): the canonical text of the notice a member acknowledges. Section ids, titles and paragraphs, in order,
/// one per line. <see cref="Swoovr.Contracts.PrivacyNoticeVersion.ContentSha256"/> must equal <see cref="Hash"/>.
/// </summary>
public static class PrivacyNoticeText
{
    public static string Canonical() => string.Join("\n", PrivacyNotice.Sections.SelectMany(s => new[] { s.Id, s.Title }.Concat(s.Paragraphs)));
    public static string Hash() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical())));
}
