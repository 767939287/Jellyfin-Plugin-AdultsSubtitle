namespace Jellyfin_Plugin_AdultsSubtitle.Thunder
{
    /// <summary>
    /// 迅雷看看字幕接口（api-shoulei-ssl.xunlei.com/oracle/subtitle）返回的根对象。
    /// 移植自 91270/MeiamSubtitles 的 Jellyfin.MeiamSub.Thunder。
    /// </summary>
    public sealed class ThunderSubtitleResponseRoot
    {
        /// <summary>响应状态码，0 或 200 表示成功。</summary>
        public int Code { get; set; }

        /// <summary>错误信息。</summary>
        public string? Message { get; set; }

        /// <summary>字幕列表。</summary>
        public List<ThunderSubtitleItem>? Data { get; set; }
    }

    /// <summary>
    /// 迅雷字幕列表中的单条记录。
    /// </summary>
    public sealed class ThunderSubtitleItem
    {
        /// <summary>字幕直链。</summary>
        public string? Url { get; set; }

        /// <summary>字幕扩展名（srt / ass / ssa）。</summary>
        public string? Ext { get; set; }

        /// <summary>字幕名称。</summary>
        public string? Name { get; set; }

        /// <summary>迅雷内容 ID，用于与本地文件哈希做精确匹配。</summary>
        public string? Cid { get; set; }

        /// <summary>语言标记，例如“简体”。</summary>
        public string? Langs { get; set; }

        /// <summary>文件大小（字节）。</summary>
        public long Filesize { get; set; }

        /// <summary>影片时长（秒）。</summary>
        public long Duration { get; set; }
    }

    /// <summary>
    /// 写进 <c>RemoteSubtitleInfo.Id</c> 的 Base64(JSON) 载荷，
    /// 下载阶段据此还原直链与格式（不使用跨请求的静态字典，避免并发串号）。
    /// </summary>
    public sealed class ThunderDownloadSubInfo
    {
        /// <summary>字幕直链。</summary>
        public string Url { get; set; } = string.Empty;

        /// <summary>规范化后的字幕格式。</summary>
        public string Format { get; set; } = ThunderApi.Srt;

        /// <summary>Jellyfin 使用的语言代码。</summary>
        public string Language { get; set; } = "zho";

        /// <summary>字幕名称。</summary>
        public string? Name { get; set; }

        /// <summary>迅雷内容 ID。</summary>
        public string? Cid { get; set; }
    }
}
