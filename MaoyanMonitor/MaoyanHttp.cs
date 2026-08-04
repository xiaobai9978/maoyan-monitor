using System;
using System.Net;
using System.Net.Http;

namespace MaoyanMonitor
{
    /// <summary>
    /// 简单 HTTP 抓取器：带反爬请求头，用于"解析影院"功能抓取页面 HTML。
    /// 与监控引擎使用相同的请求头，避免被 openresty WAF 拦截（403）。
    /// </summary>
    public static class MaoyanHttp
    {
        /// <summary>抓取指定 URL 的页面 HTML（同步，内部带 15 秒超时）</summary>
        public static string Fetch(string url)
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            using (var client = new HttpClient(handler))
            {
                client.Timeout = TimeSpan.FromSeconds(15);
                client.DefaultRequestHeaders.Add("User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
                client.DefaultRequestHeaders.Add("Accept",
                    "text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8");
                client.DefaultRequestHeaders.Add("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
                client.DefaultRequestHeaders.Add("Referer", "https://www.maoyan.com/");

                HttpResponseMessage resp = client.GetAsync(url).GetAwaiter().GetResult();
                int code = (int)resp.StatusCode;
                if (code == 403)
                    throw new Exception("403 Forbidden，可能被反爬拦截，请稍后重试");
                if (code != 200)
                    throw new Exception("异常状态码: " + code);
                return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
        }
    }
}
