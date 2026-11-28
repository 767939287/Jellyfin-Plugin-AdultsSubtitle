using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jellyfin_Plugin_AdultsSubtitle.Thunder
{
    /// <summary>
    /// 迅雷看看字幕接口的调用封装：搜索、CID 计算、编码归一化与内容校验。
    /// 移植自 91270/MeiamSubtitles 的 Jellyfin.MeiamSub.Thunder。
    /// </summary>
    public static class ThunderApi
    {
        public const string Srt = "srt";
        public const string Ass = "ass";
        public const string Ssa = "ssa";

        /// <summary>单次搜索最多返回的字幕条数。</summary>
        public const int MaxResults = 20;

        private const string SearchEndpoint = "https://api-shoulei-ssl.xunlei.com/oracle/subtitle?name=";

        private const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

        private const string Referer = "https://www.xunlei.com/";

        private static readonly JsonSerializerOptions DeserializeOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        };

        private static readonly string[] HtmlMarkers =
        [
            "<html",
            "<head",
            "<body",
            "<title",
            "<!doctype",
            "404 not found",
            "nginx/",
            "</html",
        ];

        /// <summary>
        /// 迅雷字幕库只有中文（以简体为主），其他语言直接跳过，
        /// 避免把中文字幕当成英文返回。
        /// </summary>
        public static bool IsChineseLanguage(string? language)
        {
            if (string.IsNullOrWhiteSpace(language))
            {
                return false;
            }

            return language.Trim().ToLowerInvariant() switch
            {
                "zh" or "zho" or "chi" or "zh-cn" or "zh-hans" or "zh-sg"
                    or "zh-tw" or "zh-hk" or "zh-hant" or "zh-mo" => true,
                _ => false,
            };
        }

        /// <summary>
        /// 规范化字幕格式，非 srt/ass/ssa 返回 <c>null</c>。
        /// </summary>
        public static string? NormalizeFormat(string? format)
        {
            var value = format?.Trim().TrimStart('.').ToLowerInvariant();
            return value is Srt or Ass or Ssa ? value : null;
        }

        /// <summary>
        /// 调用迅雷字幕接口搜索。
        /// </summary>
        public static async Task<ThunderSubtitleResponseRoot?> SearchAsync(
            HttpClient client,
            string name,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                SearchEndpoint + Uri.EscapeDataString(name));
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Referer", Referer);

            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<ThunderSubtitleResponseRoot>(json, DeserializeOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// 从接口结果中筛出可用字幕：必须有名称、直链、受支持的格式；
        /// 按 URL 去重，CID 命中的排最前，其次简体中文，最多 <see cref="MaxResults"/> 条。
        /// </summary>
        public static List<ThunderSubtitleItem> PickSubtitles(ThunderSubtitleResponseRoot? root, string cid)
        {
            if (root?.Data is null || root.Data.Count == 0)
            {
                return [];
            }

            return root.Data
                .Where(item => !string.IsNullOrWhiteSpace(item.Name)
                    && !string.IsNullOrWhiteSpace(item.Url)
                    && NormalizeFormat(item.Ext) is not null)
                .GroupBy(item => item.Url!, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderByDescending(item => !string.IsNullOrEmpty(cid)
                    && string.Equals(cid, item.Cid, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(item => (item.Langs ?? string.Empty).Contains('简'))
                .Take(MaxResults)
                .ToList();
        }

        /// <summary>
        /// 计算迅雷专用文件 CID：取文件首 0x5000、1/3 处 0x5000、末尾 0x5000 共 0xf000 字节做 SHA1。
        /// 网络路径（含 "://" 的 SMB/HTTP 等）直接返回空串，退化为按名称匹配。
        /// </summary>
        public static async Task<string> GetCidByFileAsync(string? filePath, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(filePath)
                || filePath.Contains("://", StringComparison.Ordinal)
                || !File.Exists(filePath))
            {
                return string.Empty;
            }

            try
            {
                await using var stream = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    4096,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                var fileSize = stream.Length;
                var buffer = new byte[0xf000];
                int hashLength;

                if (fileSize < 0xf000)
                {
                    hashLength = (int)fileSize;
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, hashLength), cancellationToken);
                }
                else
                {
                    hashLength = 0xf000;
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, 0x5000), cancellationToken);

                    stream.Seek(fileSize / 3, SeekOrigin.Begin);
                    await stream.ReadExactlyAsync(buffer.AsMemory(0x5000, 0x5000), cancellationToken);

                    stream.Seek(fileSize - 0x5000, SeekOrigin.Begin);
                    await stream.ReadExactlyAsync(buffer.AsMemory(0xa000, 0x5000), cancellationToken);
                }

                var hash = SHA1.HashData(buffer.AsSpan(0, hashLength));
                var builder = new StringBuilder(hash.Length * 2);
                foreach (var b in hash)
                {
                    builder.Append(b.ToString("X2"));
                }

                return builder.ToString();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// 把下载到的字幕字节归一化为 UTF-8：去 BOM、UTF-16 转码、非 UTF-8 时尝试 GBK 回退。
        /// </summary>
        public static byte[] NormalizeToUtf8(byte[] data)
        {
            if (data.Length == 0)
            {
                return data;
            }

            // UTF-8 BOM
            if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            {
                return data[3..];
            }

            // UTF-16 LE / BE BOM
            if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            {
                return Encoding.UTF8.GetBytes(Encoding.Unicode.GetString(data, 2, data.Length - 2));
            }

            if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            {
                return Encoding.UTF8.GetBytes(Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2));
            }

            // 严格校验是否为合法 UTF-8
            try
            {
                _ = new UTF8Encoding(false, true).GetString(data);
                return data;
            }
            catch (DecoderFallbackException)
            {
                // 非法 UTF-8，尝试按 GBK 解码（依赖宿主注册了 CodePages 提供程序）
                try
                {
                    var text = Encoding.GetEncoding(936).GetString(data);
                    return Encoding.UTF8.GetBytes(text);
                }
                catch (ArgumentException)
                {
                    return data;
                }
            }
        }

        /// <summary>
        /// 校验下载内容确实是字幕，而不是 404 页面 / HTML / 空文件。
        /// SRT 要求包含时间轴标记 "--&gt;"，ASS/SSA 要求包含脚本段特征。
        /// </summary>
        public static bool IsValidSubtitle(byte[] data, string format)
        {
            if (data.Length == 0)
            {
                return false;
            }

            var text = Encoding.UTF8.GetString(data);
            var lower = text.ToLowerInvariant();

            foreach (var marker in HtmlMarkers)
            {
                if (lower.Contains(marker))
                {
                    return false;
                }
            }

            return format switch
            {
                Srt => text.Contains("-->"),
                Ass or Ssa => lower.Contains("[script info]") || lower.Contains("dialogue:"),
                _ => false,
            };
        }
    }
}
