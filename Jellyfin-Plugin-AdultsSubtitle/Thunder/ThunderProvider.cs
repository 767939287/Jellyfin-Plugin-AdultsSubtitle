#if __EMBY__
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Providers;
#else
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;
#endif
using System.Text;
using System.Text.Json;

namespace Jellyfin_Plugin_AdultsSubtitle.Thunder
{
    /// <summary>
    /// 迅雷看看字幕源（api-shoulei-ssl.xunlei.com）。
    /// 移植自 91270/MeiamSubtitles 的 Jellyfin.MeiamSub.Thunder。
    /// <para>能力边界：仅中文（简体为主）、仅 srt/ass/ssa、支持电影与剧集。</para>
    /// </summary>
#if __EMBY__
    public class ThunderSubtitleProvider : ISubtitleProvider
    {
        private readonly ILogger _logger;

        public ThunderSubtitleProvider(ILogger logger)
        {
            _logger = logger;
        }
#else
    public class ThunderSubtitleProvider : ISubtitleProvider
    {
        private readonly ILogger<ThunderSubtitleProvider> _logger;

        private readonly IHttpClientFactory _httpClientFactory;

        public ThunderSubtitleProvider(ILogger<ThunderSubtitleProvider> logger, IHttpClientFactory httpClientFactory)
        {
            _logger = logger;
            _httpClientFactory = httpClientFactory;
        }
#endif
        /// <summary>Provider 显示名称。</summary>
        public const string ProviderName = "Thunder Subtitle";

        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        };

        /// <inheritdoc />
        public string Name => ProviderName;

        /// <summary>迅雷字幕库同时覆盖电影与剧集。</summary>
        public IEnumerable<VideoContentType> SupportedMediaTypes => [VideoContentType.Movie, VideoContentType.Episode];

        /// <inheritdoc />
        public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
        {
            var info = DeserializeDownloadInfo(id);
            if (info is null || string.IsNullOrWhiteSpace(info.Url))
            {
                throw new InvalidDataException($"{Name}: 无法解析字幕标识，可能为旧数据。");
            }

            LogInfo($"{Name} Download | Url -> {info.Url} | Format -> {info.Format}");

            using var client = CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, info.Url);
            request.Headers.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");

            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
            {
                throw new InvalidDataException($"{Name}: 字幕下载失败，HTTP {(int)response.StatusCode}。");
            }

            var data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var utf8 = ThunderApi.NormalizeToUtf8(data);

            if (!ThunderApi.IsValidSubtitle(utf8, info.Format))
            {
                throw new InvalidDataException($"{Name}: 下载内容不是有效字幕（可能是 404/HTML 页面）。");
            }

            return new SubtitleResponse
            {
                Format = info.Format,
                Language = BuildSaveLanguage(info.Language),
                IsForced = false,
                Stream = new MemoryStream(utf8, writable: false),
            };
        }

        /// <inheritdoc />
        public async Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
        {
            if (request is null)
            {
                return [];
            }

            // 迅雷字幕库只有中文，其他语言直接返回空，避免张冠李戴。
            // 注意：Jellyfin 12 的 SubtitleSearchRequest 已移除 TwoLetterISOLanguageName，只认 Language。
            if (!string.IsNullOrWhiteSpace(request.Language)
                && !ThunderApi.IsChineseLanguage(request.Language))
            {
                LogInfo($"{Name} Search | 语言({request.Language})不在支持范围（仅中文），跳过。");
                return [];
            }

            var candidates = BuildSearchNames(request);
            if (candidates.Count == 0)
            {
                LogInfo($"{Name} Search | 无可用搜索词，跳过。");
                return [];
            }

            var cid = await ThunderApi.GetCidByFileAsync(request.MediaPath, cancellationToken);
            LogInfo($"{Name} Search | 搜索词 -> {string.Join(" / ", candidates)} | CID -> {(string.IsNullOrEmpty(cid) ? "无" : cid)}");

            var language = Api.NormalizeLanguage(request.Language);

            using var client = CreateClient();

            foreach (var candidate in candidates)
            {
                var root = await ThunderApi.SearchAsync(client, candidate, cancellationToken);
                var items = ThunderApi.PickSubtitles(root, cid);
                if (items.Count == 0)
                {
                    continue;
                }

                LogInfo($"{Name} Search | \"{candidate}\" 命中 {items.Count} 条字幕。");

                var results = new List<RemoteSubtitleInfo>(items.Count);
                foreach (var item in items)
                {
                    var format = ThunderApi.NormalizeFormat(item.Ext);
                    if (format is null)
                    {
                        continue;
                    }

                    results.Add(new RemoteSubtitleInfo
                    {
                        Id = SerializeDownloadInfo(new ThunderDownloadSubInfo
                        {
                            Url = item.Url!,
                            Format = format,
                            Language = language,
                            Name = item.Name,
                            Cid = item.Cid,
                        }),
                        Name = $"[迅雷] {item.Name} | {(string.IsNullOrWhiteSpace(item.Langs) ? "未知" : item.Langs)}",
                        Author = "Meiam",
                        ProviderName = Name,
                        Format = format,
                        Comment = $"来源: 迅雷看看 | 格式: {format}",
                        IsHashMatch = !string.IsNullOrEmpty(cid)
                            && string.Equals(cid, item.Cid, StringComparison.OrdinalIgnoreCase),
                    });
                }

                return results;
            }

            LogInfo($"{Name} Search | 未命中任何字幕。");
            return [];
        }

        /// <summary>
        /// Jellyfin 保存字幕时用 <c>SubtitleResponse.Language</c> 直接拼文件名：
        /// <c>媒体名.语言[.forced][.sdh].格式</c>。
        /// 这里追加 <c>.xunlei</c>，落盘即为 <c>影片.zho.xunlei.srt</c>，
        /// 便于和其他字幕源下载的文件区分。
        /// </summary>
        private static string BuildSaveLanguage(string language)
        {
            var value = string.IsNullOrWhiteSpace(language) ? "zho" : language;
            return value.Contains(".xunlei", StringComparison.OrdinalIgnoreCase) ? value : value + ".xunlei";
        }

        /// <summary>
        /// 依次尝试：文件名 → 元数据片名 → "系列名 SxxExx"。
        /// 每个候选词发起一次请求，命中即停，避免无谓的网络开销。
        /// </summary>
        private static List<string> BuildSearchNames(SubtitleSearchRequest request)
        {
            var names = new List<string>(3);

            if (!string.IsNullOrWhiteSpace(request.MediaPath))
            {
                var fileName = Path.GetFileNameWithoutExtension(request.MediaPath);
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    names.Add(fileName);
                }
            }

            if (!string.IsNullOrWhiteSpace(request.Name) && !names.Contains(request.Name))
            {
                names.Add(request.Name);
            }

            if (request.ContentType == VideoContentType.Episode
                && !string.IsNullOrWhiteSpace(request.SeriesName)
                && request.ParentIndexNumber is int season
                && request.IndexNumber is int episode)
            {
                var episodeName = $"{request.SeriesName} S{season}E{episode}";
                if (!names.Contains(episodeName))
                {
                    names.Add(episodeName);
                }
            }

            return names;
        }

        private static string SerializeDownloadInfo(ThunderDownloadSubInfo info)
        {
            var json = JsonSerializer.Serialize(info, SerializerOptions);
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        }

        private static ThunderDownloadSubInfo? DeserializeDownloadInfo(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }

            try
            {
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(id));
                return JsonSerializer.Deserialize<ThunderDownloadSubInfo>(json, SerializerOptions);
            }
            catch (Exception ex) when (ex is FormatException or JsonException)
            {
                return null;
            }
        }

        private HttpClient CreateClient()
        {
#if __EMBY__
            return new HttpClient();
#else
            return _httpClientFactory.CreateClient();
#endif
        }

        private void LogInfo(string message)
        {
#if __EMBY__
            _logger.Info(message);
#else
            _logger.LogInformation(message);
#endif
        }
    }
}
